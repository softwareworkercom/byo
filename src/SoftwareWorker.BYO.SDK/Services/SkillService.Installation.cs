using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Model.Enums;

namespace SoftwareWorker.BYO.SDK.Services
{
    public static partial class SkillService
    {
        private static readonly StringComparer InstallationPathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        /// <summary>Gets known installation targets without creating directories or detecting installed applications.</summary>
        public static IReadOnlyList<SkillInstallTarget> GetInstallTargets(
            string? projectDirectoryPath = null,
            string? userProfileDirectoryPath = null)
        {
            var home = GetAbsoluteInstallationPath(userProfileDirectoryPath
                ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var project = projectDirectoryPath == null ? null : GetAbsoluteInstallationPath(projectDirectoryPath);
            var configHome = userProfileDirectoryPath == null
                ? GetEnvironmentDirectory("XDG_CONFIG_HOME", Path.Combine(home, ".config"))
                : Path.Combine(home, ".config");
            var claudeHome = userProfileDirectoryPath == null
                ? GetEnvironmentDirectory("CLAUDE_CONFIG_DIR", Path.Combine(home, ".claude"))
                : Path.Combine(home, ".claude");
            var vibeHome = userProfileDirectoryPath == null
                ? GetEnvironmentDirectory("VIBE_HOME", Path.Combine(home, ".vibe"))
                : Path.Combine(home, ".vibe");

            SkillInstallTarget Target(string id, string displayName, string projectFolder, string userFolder) => new(
                id,
                displayName,
                Path.Combine(home, userFolder, "skills"),
                project == null ? null : Path.Combine(project, projectFolder, "skills"));

            return Array.AsReadOnly(new[]
            {
                Target("universal", "Agent Skills (shared)", ".agents", ".agents"),
                Target("claude", "Claude Code", ".claude", claudeHome),
                Target("codex", "OpenAI Codex", ".agents", ".agents"),
                Target("copilot", "GitHub Copilot", ".github", ".copilot"),
                Target("antigravity", "Google Antigravity", ".agents", Path.Combine(".gemini", "config")),
                Target("gemini", "Gemini CLI", ".gemini", ".gemini"),
                Target("cursor", "Cursor", ".cursor", ".cursor"),
                Target("windsurf", "Windsurf", ".windsurf", Path.Combine(".codeium", "windsurf")),
                Target("cline", "Cline", ".agents", ".agents"),
                Target("roo", "Roo Code", ".roo", ".roo"),
                Target("kilo", "Kilo Code", ".agents", ".kilo"),
                Target("continue", "Continue", ".continue", ".continue"),
                Target("opencode", "OpenCode", ".opencode", Path.Combine(configHome, "opencode")),
                Target("amp", "Amp", ".agents", Path.Combine(configHome, "agents")),
                Target("goose", "Goose", ".goose", Path.Combine(configHome, "goose")),
                Target("droid", "Factory Droid", ".agents", ".factory"),
                Target("kiro", "Kiro CLI", ".kiro", ".kiro"),
                Target("qwen", "Qwen Code", ".qwen", ".qwen"),
                Target("trae", "Trae", ".trae", ".trae"),
                Target("augment", "Augment", ".augment", ".augment"),
                Target("junie", "Junie", ".junie", ".junie"),
                Target("devin", "Devin for Terminal", ".devin", Path.Combine(configHome, "devin")),
                Target("openhands", "OpenHands", ".openhands", ".openhands"),
                Target("pi", "Pi", ".agents", ".agents"),
                Target("mistral-vibe", "Mistral Vibe", ".vibe", vibeHome),
                Target("openclaw", "OpenClaw", string.Empty, ".openclaw"),
                Target("warp", "Warp", ".agents", ".agents"),
                Target("zed", "Zed", ".agents", ".agents"),
                Target("codebuddy", "CodeBuddy", ".codebuddy", ".codebuddy"),
                Target("command-code", "Command Code", ".commandcode", ".commandcode"),
                Target("crush", "Crush", ".crush", Path.Combine(configHome, "crush")),
                Target("forgecode", "ForgeCode", ".forge", ".forge"),
                Target("iflow", "iFlow CLI", ".iflow", ".iflow"),
                Target("kimi", "Kimi Code CLI", ".agents", ".agents"),
                Target("qoder", "Qoder", ".qoder", ".qoder"),
                Target("rovo-dev", "Rovo Dev", ".rovodev", ".rovodev"),
                Target("mcpjam", "MCPJam", ".mcpjam", ".mcpjam"),
                Target("zencoder", "Zencoder", ".zencoder", ".zencoder"),
                Target("tabnine", "Tabnine CLI", Path.Combine(".tabnine", "agent"), Path.Combine(".tabnine", "agent"))
            });
        }

        /// <summary>Installs a BYO skill and all supporting files for one AI tool.</summary>
        public static AiSkill Install(string name, SkillInstallTarget target,
            SkillInstallScopeEnum scope = SkillInstallScopeEnum.User, bool overwrite = false)
        {
            ArgumentNullException.ThrowIfNull(target);
            return Install(name, new[] { target }, scope, overwrite)[0];
        }

        /// <summary>Installs for selected tools, or every known tool when passed GetInstallTargets(). Shared paths are copied once.</summary>
        public static IReadOnlyList<AiSkill> Install(string name, IEnumerable<SkillInstallTarget> targets,
            SkillInstallScopeEnum scope = SkillInstallScopeEnum.User, bool overwrite = false)
        {
            ArgumentNullException.ThrowIfNull(targets);
            if (!Enum.IsDefined(scope))
            {
                throw new ArgumentOutOfRangeException(nameof(scope));
            }

            var source = GetByName(name) ?? throw new KeyNotFoundException($"AI skill '{name}' was not found.");
            var sourcePath = Path.GetFullPath(source.DirectoryPath);
            var entries = GetInstallationEntries(sourcePath);
            var destinations = new HashSet<string>(InstallationPathComparer);
            foreach (var target in targets)
            {
                ArgumentNullException.ThrowIfNull(target);
                var root = scope == SkillInstallScopeEnum.User
                    ? target.UserSkillsDirectoryPath
                    : target.ProjectSkillsDirectoryPath;
                if (root == null)
                {
                    throw new ArgumentException($"AI tool '{target.Id}' does not have a {scope} skills directory. Supply a project directory for project installations.", nameof(targets));
                }

                var destination = Path.Combine(GetAbsoluteInstallationPath(root), name);
                if (PathsOverlap(sourcePath, destination))
                {
                    throw new InvalidOperationException("The installation destination must not overlap the source skill directory.");
                }

                EnsureNoInstallationLinks(destination);
                if (File.Exists(destination) || (Directory.Exists(destination) && !overwrite))
                {
                    throw new IOException($"AI skill '{name}' already exists at '{destination}'. Enable overwrite to replace an existing skill directory.");
                }

                if (Directory.Exists(destination))
                {
                    GetInstallationEntries(destination);
                }

                destinations.Add(destination);
            }

            if (destinations.Count == 0)
            {
                throw new ArgumentException("At least one AI tool installation target is required.", nameof(targets));
            }

            var paths = destinations.ToArray();
            for (var index = 0; index < paths.Length; index++)
            {
                if (paths.Skip(index + 1).Any(other => PathsOverlap(paths[index], other)))
                {
                    throw new ArgumentException("Skill installation destinations must not overlap each other.", nameof(targets));
                }
            }

            var installed = new List<AiSkill>();
            foreach (var destination in destinations)
            {
                InstallDirectory(sourcePath, destination, entries, overwrite);
                installed.Add(ReadSkill(destination));
            }

            return installed.AsReadOnly();
        }

        private static void InstallDirectory(string source, string destination, List<(string Path, bool IsDirectory)> entries, bool overwrite)
        {
            var parent = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(parent);
            var staging = Path.Combine(parent, $".byo-install-{Guid.NewGuid():N}");
            var backup = Path.Combine(parent, $".byo-backup-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            try
            {
                foreach (var entry in entries)
                {
                    var sourceEntry = Path.Combine(source, entry.Path);
                    EnsureNoInstallationLinks(sourceEntry);
                    var destinationEntry = Path.Combine(staging, entry.Path);
                    if (entry.IsDirectory)
                    {
                        Directory.CreateDirectory(destinationEntry);
                    }
                    else
                    {
                        File.Copy(sourceEntry, destinationEntry);
                    }
                }

                EnsureNoInstallationLinks(destination);
                var replacing = Directory.Exists(destination);
                if (replacing)
                {
                    if (!overwrite)
                    {
                        throw new IOException($"A skill directory already exists at '{destination}'.");
                    }

                    GetInstallationEntries(destination);
                    Directory.Move(destination, backup);
                }

                try
                {
                    Directory.Move(staging, destination);
                }
                catch
                {
                    if (replacing)
                    {
                        Directory.Move(backup, destination);
                    }

                    throw;
                }

                if (replacing)
                {
                    Directory.Delete(backup, recursive: true);
                }
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
        }

        private static List<(string Path, bool IsDirectory)> GetInstallationEntries(string directoryPath)
        {
            EnsureNoInstallationLinks(directoryPath);
            var entries = new List<(string Path, bool IsDirectory)>();
            void Visit(string directory)
            {
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new IOException($"Skill installation does not follow symbolic links or junctions: '{entry.FullName}'.");
                    }

                    var isDirectory = (entry.Attributes & FileAttributes.Directory) != 0;
                    entries.Add((Path.GetRelativePath(directoryPath, entry.FullName), isDirectory));
                    if (isDirectory)
                    {
                        Visit(entry.FullName);
                    }
                }
            }

            Visit(directoryPath);
            return entries;
        }

        private static void EnsureNoInstallationLinks(string path)
        {
            for (var current = path; current != null; current = Path.GetDirectoryName(current))
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(current);
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException($"Skill installation does not follow symbolic links or junctions: '{current}'.");
                }
            }
        }

        private static bool PathsOverlap(string first, string second)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return InstallationPathComparer.Equals(first, second)
                || first.StartsWith(second + Path.DirectorySeparatorChar, comparison)
                || second.StartsWith(first + Path.DirectorySeparatorChar, comparison);
        }

        private static string GetAbsoluteInstallationPath(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (!Path.IsPathFullyQualified(path))
            {
                throw new ArgumentException("Skill installation paths must be absolute.", nameof(path));
            }

            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }

        private static string GetEnvironmentDirectory(string name, string fallback)
        {
            var value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(value) ? fallback : GetAbsoluteInstallationPath(value);
        }
    }
}
