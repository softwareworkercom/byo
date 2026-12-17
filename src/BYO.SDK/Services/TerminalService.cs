using Microsoft.Mxc.Sdk.V1;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Model.Enums;
using SoftwareWorker.BYO.SDK.Secrets;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Process = System.Diagnostics.Process;

namespace SoftwareWorker.BYO.SDK.Services
{
    public static class TerminalService
    {
        public static int? Run(
            string command,
            string? directory = null,
            bool isMultipleExecution = false,
            ShellTypeEnum? shell = null,
            bool runAsync = false)
        {
            try
            {
                //Resolve Tokens
                command = TokenService.ResolveTokens(command);
                directory = directory != null ? TokenService.ResolveTokens(directory) : null;

                DisplayCommandInformation(command, directory);

                if (shell == ShellTypeEnum.Mxc)
                {
                    return RunWithMxc(command, directory, runAsync);
                }

                //Configure Prompt based on shell parameter (default to PowerShell)
                var (filename, arguments) = DetermineShell(command, shell);

                //Configure ProcessStartInfo    
                var processStartInfo = ConfigureProcessStartInfo(directory, filename, arguments, isMultipleExecution, runAsync);

                using (var process = new Process { StartInfo = processStartInfo })
                {
                    string output = string.Empty;
                    string error = string.Empty;
                    Task<string>? outputTask = null;
                    Task<string>? errorTask = null;

                    process.Start();

                    if (processStartInfo.RedirectStandardOutput)
                    {
                        outputTask = process.StandardOutput.ReadToEndAsync();
                        errorTask = process.StandardError.ReadToEndAsync();
                    }

                    if (runAsync)
                    {
                        UserInterfaceService.ShowGrey($"Started asynchronously (PID {process.Id}).");
                        return process.Id;
                    }

                    process.WaitForExit();

                    if (processStartInfo.RedirectStandardOutput)
                    {
                        output = outputTask?.GetAwaiter().GetResult() ?? string.Empty;
                        error = errorTask?.GetAwaiter().GetResult() ?? string.Empty;

                        using (var outputReader = new StringReader(output))
                        {
                            string? line;
                            while ((line = outputReader.ReadLine()) != null)
                            {
                                UserInterfaceService.WriteLine(line);
                            }
                        }

                        using (var errorReader = new StringReader(error))
                        {
                            string? line;
                            while ((line = errorReader.ReadLine()) != null)
                            {
                                UserInterfaceService.ShowError(line);
                            }
                        }
                    }

                    AppendToLogFile(command, output, error);

                    return process.ExitCode;
                }
            }
            catch (Win32Exception) when (shell == ShellTypeEnum.CrossPlatformPowerShell)
            {
                UserInterfaceService.ShowError($"PowerShell 7 or later ({CrossPlatformPowerShellExecutable}) was not found on PATH. Install it from https://aka.ms/powershell, or use the WindowsPowerShell shell on Windows.");
                return null;
            }
            catch (Exception ex)
            {
                UserInterfaceService.ShowError($"{ex.Message}");
                return null;
            }
        }

        internal static (string filename, string arguments) DetermineShell(string command, ShellTypeEnum? shell)
        {
            // Default to platform-appropriate shell if not specified
            var shellToUse = shell ?? GetDefaultShell();

            if (shellToUse == ShellTypeEnum.WindowsPowerShell && !OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Windows PowerShell is only available on Windows. Use the CrossPlatformPowerShell shell (pwsh) instead.");
            }

            return shellToUse switch
            {
                ShellTypeEnum.Cmd => ("cmd.exe", $"/c {command}"),
                ShellTypeEnum.Wsl => ("wsl.exe", $"bash -c \"{command.Replace("\"", "\\\"")}\""),
                ShellTypeEnum.WindowsPowerShell => GetPowerShellCommand(WindowsPowerShellExecutable, command),
                ShellTypeEnum.CrossPlatformPowerShell => GetPowerShellCommand(CrossPlatformPowerShellExecutable, command),
                ShellTypeEnum.Bash => ("/bin/bash", $"-c \"{command.Replace("\"", "\\\"")}\""),
                ShellTypeEnum.Zsh => ("/bin/zsh", $"-c \"{command.Replace("\"", "\\\"")}\""),
                ShellTypeEnum.Sh => ("/bin/sh", $"-c \"{command.Replace("\"", "\\\"")}\""),
                _ => GetDefaultShellCommand(command) // Default fallback
            };
        }

        private static int? RunWithMxc(string command, string? directory, bool runAsync)
        {
            var support = MxcPlatform.GetPlatformSupport();
            if (!support.IsSupported)
            {
                UserInterfaceService.ShowError($"MXC is not supported: {support.Reason ?? "unknown reason"}");
                return null;
            }

            if (runAsync)
            {
                UserInterfaceService.ShowGrey("MXC commands run synchronously through the SDK.");
            }

            var requestCommand = ApplyWorkingDirectory(command, directory);
            var request = new ContainerRequest(requestCommand)
            {
                Containment = new Containment.Process()
            };

            var result = MxcContainer.RunAsync(request).GetAwaiter().GetResult();

            WriteCapturedOutput(result.Stdout, result.Stderr);
            AppendToLogFile(command, result.Stdout ?? string.Empty, result.Stderr ?? string.Empty);

            return result.ExitCode;
        }

        private static string ApplyWorkingDirectory(string command, string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return command;
            }

            var escapedDirectory = directory.Replace("\"", "\\\"");

            return OperatingSystem.IsWindows()
                ? $"cd /d \"{escapedDirectory}\" && {command}"
                : $"cd \"{escapedDirectory}\" && {command}";
        }

        private static void WriteCapturedOutput(string? output, string? error)
        {
            if (!string.IsNullOrWhiteSpace(output))
            {
                using (var outputReader = new StringReader(output))
                {
                    string? line;
                    while ((line = outputReader.ReadLine()) != null)
                    {
                        UserInterfaceService.WriteLine(line);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(error))
            {
                using (var errorReader = new StringReader(error))
                {
                    string? line;
                    while ((line = errorReader.ReadLine()) != null)
                    {
                        UserInterfaceService.ShowError(line);
                    }
                }
            }
        }

        private static ShellTypeEnum GetDefaultShell()
        {
            if (OperatingSystem.IsWindows())
            {
                return ShellTypeEnum.WindowsPowerShell;
            }
            else if (OperatingSystem.IsMacOS())
            {
                // macOS uses zsh as default since Catalina
                return ShellTypeEnum.Zsh;
            }
            else
            {
                // Linux typically uses bash
                return ShellTypeEnum.Bash;
            }
        }

        internal const string WindowsPowerShellExecutable = "powershell.exe";

        /// <summary>PowerShell 7+ installs as pwsh.exe on Windows and pwsh elsewhere; either is found on PATH.</summary>
        internal static string CrossPlatformPowerShellExecutable => OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";

        private static (string filename, string arguments) GetPowerShellCommand(string executable, string command)
        {
            // Encoding preserves quotes that PowerShell's native command-line parsing would remove. Windows PowerShell
            // and PowerShell 7+ both accept the same UTF-16 Base64 -EncodedCommand.
            var encodedPowerShellCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            return (executable, $"-noprofile -nologo -encodedCommand {encodedPowerShellCommand}");
        }

        private static (string filename, string arguments) GetDefaultShellCommand(string command)
        {
            if (OperatingSystem.IsWindows())
            {
                return GetPowerShellCommand(WindowsPowerShellExecutable, command);
            }
            else if (OperatingSystem.IsMacOS())
            {
                return ("/bin/zsh", $"-c \"{command.Replace("\"", "\\\"")}\"");
            }
            else
            {
                return ("/bin/bash", $"-c \"{command.Replace("\"", "\\\"")}\"");
            }
        }

        private static ProcessStartInfo ConfigureProcessStartInfo(
            string? directory,
            string filename,
            string arguments,
            bool isMultipleExecution,
            bool runAsync)
        {
            var shouldDetach = isMultipleExecution || runAsync;

            // A command that received a secret may echo it. When an AI agent started this run, the output is captured
            // even in a terminal, so it is shown through BYO and the secret is masked in it.
            var mustMaskOutput = AgentContext.IsAgentRun && SecretRedactionService.HasSecrets;
            var shouldRedirectOutput = !shouldDetach && (!UserInterfaceService.IsInteractive || mustMaskOutput);

            var processStartInfo = new ProcessStartInfo
            {
                FileName = filename,
                Arguments = arguments,
                RedirectStandardOutput = shouldRedirectOutput,
                RedirectStandardError = shouldRedirectOutput,
                UseShellExecute = shouldDetach
            };

            if (!string.IsNullOrEmpty(directory))
            {
                processStartInfo.WorkingDirectory = directory;
            }

            if (shouldDetach)
            {
                processStartInfo.CreateNoWindow = false;
            }

            return processStartInfo;
        }

        private static void AppendToLogFile(string command, string output, string error)
        {
            var logEntry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Command: {SecretRedactionService.Redact(command)}{Environment.NewLine}";

            if (!string.IsNullOrWhiteSpace(output))
            {
                logEntry += $"Output:{Environment.NewLine}{SecretRedactionService.Redact(output)}{Environment.NewLine}";
            }

            if (!string.IsNullOrWhiteSpace(error))
            {
                logEntry += $"Error:{Environment.NewLine}{SecretRedactionService.Redact(error)}{Environment.NewLine}";
            }

            logEntry += new string('-', 80) + Environment.NewLine;

            var logFilePath = Path.Combine(SystemConstants.USER_PROFILE_FOLDER, "logs.txt");
            Directory.CreateDirectory(SystemConstants.USER_PROFILE_FOLDER);
            File.AppendAllText(logFilePath, logEntry);
        }

        private static void DisplayCommandInformation(string command, string? directory)
        {
            UserInterfaceService.ShowBlue($"Command: {SecretRedactionService.Redact(command)}");
            if (!string.IsNullOrEmpty(directory))
            {
                UserInterfaceService.ShowBlue($"Directory: {SecretRedactionService.Redact(directory)}");
            }
            else
            {
                UserInterfaceService.ShowBlue($"Directory: {Environment.CurrentDirectory}");
            }
        }
    }
}


