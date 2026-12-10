using Microsoft.Win32;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Services;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace SoftwareWorker.BYO.CLI.Service
{
    public static class AliasService
    {
        private static readonly Regex ValidAlias = new(@"^[A-Za-z][A-Za-z0-9_-]*$", RegexOptions.Compiled);

        private const string AliasPlaceholder = "{alias}";

        private static readonly TimeSpan DeployTimeout = TimeSpan.FromSeconds(30);

        // Used by PowerShell 7+ (Windows, Linux, macOS) and Windows PowerShell 5.1; each writes to its own $PROFILE.
        private const string PowerShellDeployScriptTemplate = """
            if (-not (Test-Path -LiteralPath $PROFILE)) { New-Item -ItemType File -Path $PROFILE -Force | Out-Null }
            Add-Content -LiteralPath $PROFILE -Value "`nSet-Alias {alias} byo"
            """;

        // cmd has no profile: the alias is a doskey macro in this file, which cmd loads through the Command Processor
        // AutoRun value (RegisterCmdMacroFile updates it once the script has written the macro).
        private const string CmdMacroFileName = ".byo_aliases.doskey";

        private const string CmdDeployScriptTemplate = """
            @echo off
            set "MACROS=%USERPROFILE%\.byo_aliases.doskey"
            findstr /b /c:"{alias}=" "%MACROS%" >nul 2>&1 || >>"%MACROS%" echo {alias}=byo $*
            """;

        private const string CmdAutoRunKey = @"Software\Microsoft\Command Processor";
        private const string CmdAutoRunValue = "AutoRun";

        // Git Bash on Windows and bash on Linux read ~/.bashrc. Terminals on macOS start login shells,
        // so use the login file bash already reads instead of creating one that would shadow ~/.profile.
        private const string BashDeployScriptTemplate = """
            rc="$HOME/.bashrc"
            if [ "$(uname -s)" = "Darwin" ]; then
                rc="$HOME/.bash_profile"
                for f in "$HOME/.bash_profile" "$HOME/.bash_login" "$HOME/.profile"; do
                    if [ -f "$f" ]; then rc="$f"; break; fi
                done
            fi
            printf '\nalias {alias}="byo"\n' >> "$rc"
            """;

        private const string ZshDeployScriptTemplate = """
            printf '\nalias {alias}="byo"\n' >> "${ZDOTDIR:-$HOME}/.zshrc"
            """;

        private const string FishDeployScriptTemplate = """
            if set -q XDG_CONFIG_HOME
                set dir $XDG_CONFIG_HOME/fish
            else
                set dir $HOME/.config/fish
            end
            mkdir -p $dir
            printf '\nalias {alias} byo\n' >> $dir/config.fish
            """;

        private sealed record AliasShell(
            string Name,
            Func<string?> Locate,
            string[] Arguments,
            string ScriptExtension,
            string DeployScriptTemplate);

        private static readonly AliasShell[] Shells =
        [
            new("PowerShell", () => FindOnPath("pwsh"), PowerShellArguments(), ".ps1", PowerShellDeployScriptTemplate),
            new("Windows PowerShell", () => OperatingSystem.IsWindows() ? FindOnPath("powershell") : null, PowerShellArguments(), ".ps1", PowerShellDeployScriptTemplate),
            new("cmd", () => OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("ComSpec") ?? FindOnPath("cmd") : null, ["/d", "/c"], ".cmd", CmdDeployScriptTemplate),
            new("bash", () => OperatingSystem.IsWindows() ? FindGitBash() : FindOnPath("bash"), [], ".sh", BashDeployScriptTemplate),
            new("zsh", () => OperatingSystem.IsWindows() ? null : FindOnPath("zsh"), [], ".zsh", ZshDeployScriptTemplate),
            new("fish", () => OperatingSystem.IsWindows() ? null : FindOnPath("fish"), ["--no-config"], ".fish", FishDeployScriptTemplate)
        ];

        /// <summary>
        /// On an interactive run, offers to set a shell alias for byo when none is stored in settings
        /// and the user has not previously declined.
        /// </summary>
        public static void EnsureAliasConfigured()
        {
            if (!UserInterfaceService.IsInteractive)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(SettingsService.Get(SystemConstants.SYSTEM_Alias, showErrorIfNotFound: false)) ||
                SettingsService.GetBoolean(SystemConstants.SYSTEM_SkipAliasPrompt))
            {
                return;
            }

            if (!UserInterfaceService.Confirm("No alias is set for byo. Do you want to set one?"))
            {
                SettingsService.Update(SystemConstants.SYSTEM_SkipAliasPrompt, "true");
                UserInterfaceService.ShowGrey($"You will not be asked again. Set '{SystemConstants.SYSTEM_Alias}' in settings to configure one later.");
                return;
            }

            var alias = AskAlias();

            if (SettingsService.Update(SystemConstants.SYSTEM_Alias, alias) == null)
            {
                return;
            }

            Deploy(alias);
        }

        public static string GetPromptName()
        {
            var alias = SettingsService.Get(SystemConstants.SYSTEM_Alias, showErrorIfNotFound: false);
            return string.IsNullOrWhiteSpace(alias) ? "byo" : alias.Trim();
        }

        public static string AskAliasByUser()
        {
            return AskAlias();
        }

        public static void DeployAlias(string alias)
        {
            Deploy(alias);
        }

        private static string AskAlias()
        {
            while (true)
            {
                var alias = UserInterfaceService.AskInput("Alias").Trim();

                if (ValidAlias.IsMatch(alias))
                {
                    return alias;
                }

                UserInterfaceService.ShowError("Alias must start with a letter and contain only letters, digits, '-' or '_'.");
            }
        }

        private static void Deploy(string alias)
        {
            var deployed = new List<string>();
            var found = false;

            foreach (var shell in Shells)
            {
                var executable = shell.Locate();
                if (executable == null)
                {
                    continue;
                }

                found = true;
                var error = RunDeployScript(shell, executable, alias);

                if (error == null && shell.ScriptExtension == ".cmd" && OperatingSystem.IsWindows())
                {
                    error = RegisterCmdMacroFile();
                }

                if (error == null)
                {
                    deployed.Add(shell.Name);
                }
                else
                {
                    UserInterfaceService.ShowWarning($"Deploying alias '{alias}' to {shell.Name} failed: {error}");
                }
            }

            if (!found)
            {
                UserInterfaceService.ShowWarning($"Alias '{alias}' saved in settings, but no supported shell was found. Add an alias for byo named '{alias}' to your shell profile manually.");
                return;
            }

            if (deployed.Count > 0)
            {
                UserInterfaceService.ShowSuccess($"Alias '{alias}' added for {string.Join(", ", deployed)}. Open a new terminal to use it.");
            }
        }

        /// <summary>
        /// Runs the shell's deploy script for the alias. Returns null on success, otherwise the error.
        /// </summary>
        private static string? RunDeployScript(AliasShell shell, string executable, string alias)
        {
            var newLine = shell.ScriptExtension == ".cmd" ? "\r\n" : "\n";
            var script = shell.DeployScriptTemplate.Replace(AliasPlaceholder, alias).ReplaceLineEndings(newLine) + newLine;
            var scriptPath = Path.Combine(Path.GetTempPath(), $"byo-alias-{Guid.NewGuid():N}{shell.ScriptExtension}");

            try
            {
                File.WriteAllText(scriptPath, script);

                var startInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false
                };
                foreach (var argument in shell.Arguments)
                {
                    startInfo.ArgumentList.Add(argument);
                }
                startInfo.ArgumentList.Add(scriptPath);

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    return $"{executable} could not be started.";
                }

                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(DeployTimeout))
                {
                    process.Kill(entireProcessTree: true);
                    return $"timed out after {DeployTimeout.TotalSeconds} seconds.";
                }

                if (process.ExitCode == 0)
                {
                    return null;
                }

                var message = error.Result.Trim();
                return string.IsNullOrEmpty(message) ? $"exit code {process.ExitCode}. {output.Result.Trim()}".Trim() : message;
            }
            catch (Win32Exception ex)
            {
                return ex.Message;
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
            finally
            {
                try
                {
                    File.Delete(scriptPath);
                }
                catch (IOException)
                {
                    // best effort cleanup of the temp script
                }
            }
        }

        /// <summary>
        /// Makes cmd load the macro file through the Command Processor AutoRun value. Returns null on success, otherwise why
        /// it was left unchanged. AutoRun runs before every cmd command, including the cmd.exe /c that runs npm.cmd and other
        /// .cmd shims, so a loader for a missing file there makes every one of them exit 1.
        /// </summary>
        [SupportedOSPlatform("windows")]
        private static string? RegisterCmdMacroFile()
        {
            // A redirected USERPROFILE (a test, a sandboxed agent session) must not be written into the real registry:
            // the loader would point at a folder that is later deleted.
            var profile = Environment.GetEnvironmentVariable("USERPROFILE");
            var realProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(profile) || !SamePath(profile, realProfile))
            {
                return $"USERPROFILE ({profile}) is not your profile folder ({realProfile}), so cmd's AutoRun was left unchanged.";
            }

            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(CmdAutoRunKey);
                var current = key.GetValue(CmdAutoRunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                var merged = MergeCmdAutoRun(current, Path.Combine(profile, CmdMacroFileName));

                if (!string.Equals(merged, current, StringComparison.Ordinal))
                {
                    var kind = current == null ? RegistryValueKind.String : key.GetValueKind(CmdAutoRunValue);
                    key.SetValue(CmdAutoRunValue, merged, kind);
                }

                return null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                return ex.Message;
            }
        }

        /// <summary>
        /// The AutoRun command that loads <paramref name="macroFile"/>: any earlier byo loader is replaced (it may point at a
        /// profile folder that no longer exists), other commands are kept, and the loader runs only when the file exists.
        /// </summary>
        internal static string MergeCmdAutoRun(string? current, string macroFile)
        {
            var loader = $"if exist \"{macroFile}\" doskey /macrofile=\"{macroFile}\"";

            if (string.IsNullOrWhiteSpace(current))
            {
                return loader;
            }

            // Leave a command byo never touched exactly as the user wrote it.
            if (!current.Contains(CmdMacroFileName, StringComparison.OrdinalIgnoreCase))
            {
                return $"{current.Trim()} & {loader}";
            }

            var kept = current
                .Split(" & ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(command => !command.Contains(CmdMacroFileName, StringComparison.OrdinalIgnoreCase));

            return string.Join(" & ", [.. kept, loader]);
        }

        private static bool SamePath(string left, string right)
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string[] PowerShellArguments()
        {
            return OperatingSystem.IsWindows()
                ? ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File"]
                : ["-NoProfile", "-NonInteractive", "-File"];
        }

        /// <summary>
        /// Finds Git Bash on Windows. The bash.exe in System32 is the WSL launcher, whose home directory
        /// and PATH are separate from Windows, so it is never used.
        /// </summary>
        private static string? FindGitBash()
        {
            var candidates = new List<string>();

            var git = FindOnPath("git");
            if (git != null)
            {
                // git.exe lives in <Git>\cmd or <Git>\bin; bash.exe is in <Git>\bin.
                var gitRoot = Path.GetDirectoryName(Path.GetDirectoryName(git));
                if (gitRoot != null)
                {
                    candidates.Add(Path.Combine(gitRoot, "bin", "bash.exe"));
                }
            }

            foreach (var root in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
            {
                var programFiles = Environment.GetEnvironmentVariable(root);
                if (!string.IsNullOrEmpty(programFiles))
                {
                    candidates.Add(Path.Combine(programFiles, "Git", "bin", "bash.exe"));
                }
            }

            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "bin", "bash.exe"));

            var found = candidates.FirstOrDefault(File.Exists);
            if (found != null)
            {
                return found;
            }

            var bash = FindOnPath("bash");
            return bash != null && !bash.StartsWith(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase) && !bash.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)
                ? bash
                : null;
        }

        private static string? FindOnPath(string name)
        {
            var fileName = OperatingSystem.IsWindows() ? name + ".exe" : name;
            var paths = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

            foreach (var path in paths)
            {
                try
                {
                    var candidate = Path.Combine(path.Trim('"'), fileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // malformed PATH entry
                }
            }

            return null;
        }
    }
}