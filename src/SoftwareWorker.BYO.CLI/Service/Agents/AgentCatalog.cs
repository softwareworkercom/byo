using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Service.Agents;

internal sealed record AgentTarget(string Id, string DisplayName, string? Command, string[] Arguments);

/// <summary>A catalog target and where its built-in ACP launcher was found, or null when it was not detected.</summary>
internal sealed record AgentListing(AgentTarget Target, string? InstalledPath)
{
    public bool IsInstalled => InstalledPath != null;
}

internal static class AgentCatalog
{
    /// <summary>Overrides the PATH searched for launchers. Intended for tests; null uses the process PATH.</summary>
    internal static string? SearchPathOverride { get; set; }

    public static IReadOnlyList<AgentTarget> GetList() => SkillService.GetInstallTargets()
        .Select(target =>
        {
            var (command, arguments) = GetLauncher(target.Id);
            return new AgentTarget(target.Id, target.DisplayName, command, arguments);
        }).ToArray();

    /// <summary>
    /// Lists every target, with those whose built-in ACP launcher is on PATH first (catalog order within each group).
    /// Targets without a built-in launcher cannot be detected and are never reported as installed.
    /// </summary>
    public static IReadOnlyList<AgentListing> GetListings(string? searchPath = null)
    {
        searchPath ??= SearchPathOverride ?? Environment.GetEnvironmentVariable("PATH");
        return GetList()
            .Select(target => new AgentListing(target, target.Command == null ? null : FindExecutable(target.Command, searchPath)))
            .OrderByDescending(listing => listing.IsInstalled)
            .ToArray();
    }

    /// <summary>
    /// Finds a bare command name on the given PATH the way the launcher will: on Windows through PATHEXT
    /// (npm installs adapters as .cmd shims), elsewhere requiring an executable file.
    /// </summary>
    internal static string? FindExecutable(string command, string? searchPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var names = GetCandidateFileNames(command);
        foreach (var directory in (searchPath ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim().Trim('"'), name);
                    if (File.Exists(candidate) && IsExecutable(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // Malformed PATH entry.
                }
            }
        }
        return null;
    }

    private static IEnumerable<string> GetCandidateFileNames(string command)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [command];
        }

        var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var names = extensions.Select(extension => command + extension).ToList();
        // An extensionless file next to a shim (e.g. npm's POSIX script) is not launchable by cmd.exe,
        // so the bare name only counts when it already carries an executable extension.
        if (extensions.Contains(Path.GetExtension(command), StringComparer.OrdinalIgnoreCase))
        {
            names.Insert(0, command);
        }
        return names;
    }

    private static bool IsExecutable(string path) => OperatingSystem.IsWindows()
        || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;

    public static AgentTarget Resolve(string id, string? command = null, string[]? arguments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var target = GetList().FirstOrDefault(target => target.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown AI tool '{id}'. Use 'byo agents list' for supported IDs.");
        if (command != null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(command);
            return target with { Command = command, Arguments = arguments ?? [] };
        }

        if (target.Command == null)
        {
            throw new ArgumentException($"AI tool '{id}' has no built-in ACP launcher. Supply --command and optionally --args for an installed ACP adapter. Skill support alone does not imply ACP support.");
        }

        return target with { Arguments = arguments ?? target.Arguments };
    }

    private static (string? Command, string[] Arguments) GetLauncher(string id) => id switch
    {
        "claude" => ("claude-agent-acp", []),
        "codex" => ("codex-acp", []),
        "copilot" => ("copilot", ["--acp"]),
        "gemini" => ("gemini", ["--acp"]),
        "qwen" => ("qwen", ["--acp"]),
        "opencode" => ("opencode", ["acp"]),
        "cline" => ("cline", ["--acp"]),
        "augment" => ("auggie", ["--acp"]),
        "amp" => ("amp-acp", []),
        "cursor" => ("cursor-agent", ["acp"]),
        "devin" => ("devin", ["acp"]),
        "droid" => ("droid", ["exec", "--output-format", "acp-daemon"]),
        "goose" => ("goose", ["acp"]),
        "junie" => ("junie", ["--acp=true"]),
        "kilo" => ("kilo", ["acp"]),
        "kimi" => ("kimi", ["acp"]),
        "kiro" => ("kiro-cli", ["acp"]),
        "mistral-vibe" => ("vibe-acp", []),
        _ => (null, [])
    };
}
