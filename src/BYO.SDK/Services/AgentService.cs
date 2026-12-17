using SoftwareWorker.BYO.SDK.Abstractions;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Helpers;
using SoftwareWorker.BYO.SDK.Model;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Installs, reads, and composes AI agents. Definitions are stored in <c>~/byo/agents.json</c>, and Hub-and-Spoke
    /// packages in <c>~/byo/agents/&lt;name&gt;</c>. Installed agents run with <c>byo run agent --name &lt;name&gt;</c>.
    /// </summary>
    public static partial class AgentService
    {
        private const int MaximumDescriptionLength = 1024;
        private const string HubExtension = ".md";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            RespectNullableAnnotations = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private static readonly AgentTool[] Tools =
        [
            new("claude", "Claude Code", "claude-agent-acp", []),
            new("codex", "OpenAI Codex", "codex-acp", []),
            // Copilot reports no cost over ACP, only in its /usage command, and asks before operations outside Autopilot.
            new("copilot", "GitHub Copilot", "copilot", ["--acp"]) { AutonomousMode = "autopilot", CostCommand = "usage" },
            new("gemini", "Gemini CLI", "gemini", ["--acp"]),
            new("qwen", "Qwen Code", "qwen", ["--acp"]),
            new("opencode", "OpenCode", "opencode", ["acp"]),
            new("cline", "Cline", "cline", ["--acp"]),
            new("augment", "Augment", "auggie", ["--acp"]),
            new("amp", "Amp", "amp-acp", []),
            new("cursor", "Cursor", "cursor-agent", ["acp"]),
            new("devin", "Devin for Terminal", "devin", ["acp"]),
            new("droid", "Factory Droid", "droid", ["exec", "--output-format", "acp-daemon"]),
            new("goose", "Goose", "goose", ["acp"]),
            new("junie", "Junie", "junie", ["--acp=true"]),
            new("kilo", "Kilo Code", "kilo", ["acp"]),
            new("kimi", "Kimi Code CLI", "kimi", ["acp"]),
            new("kiro", "Kiro CLI", "kiro-cli", ["acp"]),
            new("mistral-vibe", "Mistral Vibe", "vibe-acp", []),
            // BYO's own ACP agent, which runs local models inside this process on the Foundry Local runtime.
            new(LocalAgent.ToolId, "Foundry Local", "byo", []) { IsBuiltIn = true }
        ];

        public static string AgentsFilePath { get; set; } = SystemConstants.STORAGE_AGENTS_FILE;

        /// <summary>The library folder that holds installed Hub-and-Spoke packages, one folder per agent.</summary>
        public static string AgentsDirectoryPath { get; set; } = SystemConstants.STORAGE_AGENTS_DIRECTORY;

        /// <summary>The AI tools an <see cref="AgentRuntime.Tool"/> can name, with the ACP launcher BYO starts for each.</summary>
        public static IReadOnlyList<AgentTool> GetTools() => Tools;

        /// <summary>
        /// Gets every agent, ordered by name: those installed in agents.json and those plugins register, with
        /// <see cref="Agent.Plugin"/> set. An installed agent hides a plugin agent with the same name.
        /// </summary>
        public static List<Agent> GetList()
        {
            return LoadAll().Values.OrderBy(agent => agent.Name, StringComparer.Ordinal).ToList();
        }

        /// <summary>Gets an agent by name (case-insensitive), installed or registered by a plugin, or null when none has that name.</summary>
        public static Agent? GetByName(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return LoadAll().GetValueOrDefault(name);
        }

        private static IReadOnlyList<(string Plugin, IAgentProvider Provider)> _providers = [];
        private static Dictionary<string, Agent>? _registered;

        /// <summary>
        /// Replaces the plugin agent providers. The CLI calls this each time it scans plugins; their agents are read when
        /// first needed and then kept for the process.
        /// </summary>
        internal static void SetProviders(IEnumerable<(string Plugin, IAgentProvider Provider)> providers)
        {
            _providers = providers.ToArray();
            _registered = null;
        }

        /// <summary>
        /// The agents plugins register, validated like installed ones. A provider that throws, an invalid agent, or a name
        /// another plugin already registered is skipped with a warning, so one plugin cannot break the others.
        /// </summary>
        private static Dictionary<string, Agent> LoadRegistered()
        {
            if (_registered != null)
            {
                return _registered;
            }

            var registered = new Dictionary<string, Agent>(StringComparer.OrdinalIgnoreCase);
            foreach (var (plugin, provider) in _providers)
            {
                Agent[] agents;
                try
                {
                    agents = provider.GetAgents()?.Where(agent => agent != null).ToArray() ?? [];
                }
                catch (Exception exception)
                {
                    UserInterfaceService.ShowWarning($"Plugin '{plugin}' could not register its agents: {exception.Message}");
                    continue;
                }

                foreach (var agent in agents)
                {
                    var stored = Copy(agent);
                    stored.IsPackage = false;
                    stored.Plugin = plugin;
                    stored.DirectoryPath = agent.DirectoryPath == null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(agent.DirectoryPath));
                    try
                    {
                        Validate(stored);
                        if (stored.Runtime?.Tool is { } tool && !Tools.Any(item => item.Id.Equals(tool, StringComparison.OrdinalIgnoreCase)))
                        {
                            throw new ArgumentException($"Agent '{stored.Name}' uses unknown AI tool '{tool}'.");
                        }
                    }
                    catch (ArgumentException exception)
                    {
                        UserInterfaceService.ShowWarning($"Plugin '{plugin}' registered an invalid agent, which was skipped: {exception.Message}");
                        continue;
                    }

                    if (!registered.TryAdd(stored.Name, stored))
                    {
                        UserInterfaceService.ShowWarning($"Plugin '{plugin}' registered agent '{stored.Name}', which plugin '{registered[stored.Name].Plugin}' already registered; the first registration is used.");
                    }
                }
            }

            return _registered = registered;
        }

        /// <summary>Installed agents, then plugin agents whose names are not installed; every entry is a fresh copy.</summary>
        private static Dictionary<string, Agent> LoadAll()
        {
            var agents = Load();
            foreach (var (name, agent) in LoadRegistered())
            {
                if (!agents.ContainsKey(name))
                {
                    var copy = Copy(agent);
                    copy.Plugin = agent.Plugin;
                    copy.DirectoryPath = agent.DirectoryPath;
                    agents.Add(name, copy);
                }
            }

            return agents;
        }

        /// <summary>
        /// Reads a Hub-and-Spoke agent package without installing it. <paramref name="path"/> is the package folder, whose
        /// hub is <c>&lt;folder name&gt;.md</c>, or the hub file itself. The hub's frontmatter supplies the name and
        /// description and its body the instructions; Claude Code-only fields such as <c>tools</c> and <c>model</c> are
        /// ignored. Set the BYO parts (runtime, bookmark, base agent, MCP servers) on the result, then <see cref="Install"/> it.
        /// </summary>
        /// <exception cref="FileNotFoundException">No hub was found.</exception>
        /// <exception cref="InvalidDataException">The hub's frontmatter is missing, unterminated, or has no name or description.</exception>
        public static Agent ReadPackage(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var hubPath = File.Exists(path) ? path : Path.Combine(path, Path.GetFileName(path) + HubExtension);
            if (!File.Exists(hubPath) || !Path.GetExtension(hubPath).Equals(HubExtension, StringComparison.OrdinalIgnoreCase))
            {
                throw new FileNotFoundException($"No Hub-and-Spoke agent hub was found at '{path}'. Supply the package folder, whose hub is named after it (<name>/<name>.md), or the hub file.", hubPath);
            }

            var (name, description, instructions) = ReadHub(hubPath);
            if (!name.Equals(Path.GetFileNameWithoutExtension(hubPath), StringComparison.Ordinal))
            {
                throw new InvalidDataException($"The hub '{hubPath}' must be named after its agent: '{name}{HubExtension}'.");
            }

            return new Agent
            {
                Name = name,
                Description = description,
                Instructions = instructions,
                DirectoryPath = Path.GetDirectoryName(hubPath)!
            };
        }

        /// <summary>
        /// Installs an agent definition, replacing an existing one only when <paramref name="overwrite"/> is true.
        /// When <see cref="Agent.DirectoryPath"/> is set, the Hub-and-Spoke package is copied into the BYO library and its
        /// hub supplies the description and instructions; when it is not, any package previously installed under the
        /// name is removed. A base agent named by <see cref="Agent.Extends"/> must already be installed. MCP server
        /// references are checked by <see cref="Compose"/> instead, so servers can be added before or after the agent.
        /// </summary>
        /// <exception cref="ArgumentException">The definition is invalid, names an unknown AI tool, differs from its hub, or creates an extends cycle.</exception>
        /// <exception cref="InvalidOperationException">The agent is already installed and <paramref name="overwrite"/> is false.</exception>
        /// <exception cref="KeyNotFoundException">The base agent is not installed.</exception>
        public static Agent Install(Agent agent, bool overwrite = false)
        {
            ArgumentNullException.ThrowIfNull(agent);
            var stored = Copy(agent);
            string? packageSource = null;
            if (agent.DirectoryPath != null)
            {
                packageSource = Path.TrimEndingDirectorySeparator(Path.GetFullPath(agent.DirectoryPath));
                var hub = ReadPackage(Path.Combine(packageSource, agent.Name + HubExtension));
                if ((agent.Description.Length > 0 && agent.Description != hub.Description)
                    || (agent.Instructions?.Length > 0 && agent.Instructions != hub.Instructions))
                {
                    throw new ArgumentException($"Agent '{agent.Name}' takes its description and instructions from its hub '{hub.Name}{HubExtension}'. Edit the hub instead.", nameof(agent));
                }

                stored.Description = hub.Description;
                stored.Instructions = hub.Instructions;
                stored.IsPackage = true;
            }
            else
            {
                stored.IsPackage = false;
            }

            Validate(stored);
            if (stored.Runtime?.Tool is { } tool && !Tools.Any(item => item.Id.Equals(tool, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"Agent '{stored.Name}' uses unknown AI tool '{tool}'. Supported IDs: {string.Join(", ", Tools.Select(item => item.Id))}.");
            }

            if (stored.Runtime is { Tool: not null } runtime)
            {
                // Rejects launcher arguments for a tool that is built into BYO and so has no launcher.
                ResolveTool(runtime.Tool, runtime.Command, runtime.Args?.ToArray());
            }

            var agents = Load();
            if (!overwrite && agents.ContainsKey(stored.Name))
            {
                throw new InvalidOperationException($"Agent '{stored.Name}' is already installed. Install it with overwrite enabled to replace it.");
            }

            if (stored.Extends != null)
            {
                // A base agent can be installed or registered by a plugin.
                var all = LoadAll();
                if (!all.ContainsKey(stored.Extends))
                {
                    throw new KeyNotFoundException($"Agent '{stored.Name}' extends '{stored.Extends}', which is not installed. Install the base agent first.");
                }

                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var current = stored.Extends; current != null && visited.Add(current); current = all.GetValueOrDefault(current)?.Extends)
                {
                    if (current.Equals(stored.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException($"Agent '{stored.Name}' cannot extend '{stored.Extends}', because '{stored.Extends}' already extends '{stored.Name}', directly or through other agents.");
                    }
                }
            }

            var libraryDirectory = GetLibraryDirectory(stored.Name);
            if (packageSource != null && !PathComparer.Equals(packageSource, libraryDirectory))
            {
                CopyPackage(packageSource, libraryDirectory);
            }

            agents[stored.Name] = stored;
            Save(agents);
            if (packageSource == null && Directory.Exists(libraryDirectory))
            {
                Directory.Delete(libraryDirectory, recursive: true);
            }

            return Load()[stored.Name];
        }

        /// <summary>
        /// Deletes an installed agent and its Hub-and-Spoke package. Agents that extend it must be deleted or changed first,
        /// unless a plugin registers an agent with the same name, which takes its place. Plugin agents cannot be deleted.
        /// </summary>
        /// <exception cref="KeyNotFoundException">The agent is not installed.</exception>
        /// <exception cref="InvalidOperationException">Other agents extend it, or a plugin registers it.</exception>
        public static void Delete(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            var agents = Load();
            if (!agents.Remove(name, out var agent))
            {
                throw LoadRegistered().TryGetValue(name, out var registered)
                    ? new InvalidOperationException($"Agent '{registered.Name}' is registered by plugin '{registered.Plugin}'. Uninstall the plugin to remove it.")
                    : new KeyNotFoundException($"Agent '{name}' was not found.");
            }

            var dependents = LoadRegistered().ContainsKey(agent.Name) ? [] : LoadAll().Values
                .Where(item => !item.Name.Equals(agent.Name, StringComparison.OrdinalIgnoreCase)
                    && agent.Name.Equals(item.Extends, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Name)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (dependents.Length > 0)
            {
                throw new InvalidOperationException($"Agent '{agent.Name}' is extended by {string.Join(", ", dependents.Select(dependent => $"'{dependent}'"))}. Delete those agents or change what they extend first.");
            }

            Save(agents);
            var libraryDirectory = GetLibraryDirectory(agent.Name);
            if (Directory.Exists(libraryDirectory))
            {
                Directory.Delete(libraryDirectory, recursive: true);
            }
        }

        /// <summary>
        /// Flattens an installed agent's extends chain and resolves its MCP server references against the current
        /// configuration. The nearest runtime wins; instructions and MCP servers are combined from the root base agent to
        /// the agent itself, without duplicates. <see cref="Agent.All"/> expands to every configured server.
        /// </summary>
        /// <exception cref="KeyNotFoundException">The agent, a base agent, a package hub, or an MCP server is missing.</exception>
        /// <exception cref="InvalidDataException">The extends chain is circular.</exception>
        public static ComposedAgent Compose(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            var agents = LoadAll();
            var agent = agents.GetValueOrDefault(name) ?? throw new KeyNotFoundException($"Agent '{name}' was not found.");
            var lineage = new List<Agent> { agent };
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { agent.Name };
            while (lineage[0].Extends is { } baseName)
            {
                if (!visited.Add(baseName))
                {
                    throw new InvalidDataException($"Agent '{agent.Name}' has a circular extends chain: {string.Join(" -> ", lineage.Select(item => item.Name).Reverse())} -> {baseName}.");
                }

                lineage.Insert(0, agents.GetValueOrDefault(baseName)
                    ?? throw new KeyNotFoundException($"Agent '{lineage[0].Name}' extends '{baseName}', which is not installed."));
            }

            var broken = lineage.FirstOrDefault(layer => layer.DirectoryPath != null && !File.Exists(Path.Combine(layer.DirectoryPath, layer.Name + HubExtension)));
            if (broken != null)
            {
                var fix = broken.Plugin == null ? "Install the package again." : $"Reinstall plugin '{broken.Plugin}'.";
                throw new KeyNotFoundException($"Agent '{broken.Name}' is a Hub-and-Spoke package, but its hub is missing from '{broken.DirectoryPath}'. {fix}");
            }

            return new ComposedAgent
            {
                Name = agent.Name,
                Description = agent.Description,
                Lineage = lineage,
                Runtime = lineage.LastOrDefault(item => item.Runtime != null)?.Runtime,
                McpServers = ComposeMcpServers(lineage)
            };
        }

        private static Dictionary<string, McpServerConfiguration> ComposeMcpServers(IReadOnlyList<Agent> lineage)
        {
            var servers = new Dictionary<string, McpServerConfiguration>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, McpServerConfiguration>? configured = null;
            foreach (var agent in lineage)
            {
                foreach (var reference in agent.McpServers)
                {
                    configured ??= McpService.GetList();
                    if (reference == Agent.All)
                    {
                        foreach (var (name, server) in configured)
                        {
                            servers.TryAdd(name, server);
                        }
                    }
                    else if (!servers.ContainsKey(reference))
                    {
                        var name = configured.Keys.FirstOrDefault(key => key.Equals(reference, StringComparison.OrdinalIgnoreCase))
                            ?? throw new KeyNotFoundException($"Agent '{agent.Name}' uses MCP server '{reference}', which is not configured. Add it with 'byo agents mcp add' or remove it from the agent.");
                        servers.Add(name, configured[name]);
                    }
                }
            }

            return servers;
        }

        private static Dictionary<string, Agent> Load()
        {
            var agents = new Dictionary<string, Agent>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(AgentsFilePath))
            {
                return agents;
            }

            var configuration = JsonSerializer.Deserialize<AgentsConfiguration>(FileHelper.ReadFile(AgentsFilePath), JsonOptions)
                ?? throw new JsonException("Agent configuration must be a JSON object.");
            foreach (var (name, agent) in configuration.Agents)
            {
                if (agent == null)
                {
                    throw new InvalidDataException($"Agent '{name}' in '{AgentsFilePath}' must be a JSON object.");
                }

                agent.Name = name;
                if (agent.IsPackage)
                {
                    // The hub is the single source of a package's description and instructions. A missing hub is
                    // reported by Compose, so the other agents stay usable.
                    agent.DirectoryPath = GetLibraryDirectory(name);
                    var hubPath = GetHubPath(name);
                    if (File.Exists(hubPath))
                    {
                        (_, agent.Description, agent.Instructions) = ReadHub(hubPath);
                    }
                }

                try
                {
                    Validate(agent);
                }
                catch (ArgumentException exception)
                {
                    throw new InvalidDataException($"Agent '{name}' in '{AgentsFilePath}' is invalid: {exception.Message}", exception);
                }

                if (!agents.TryAdd(name, agent))
                {
                    throw new InvalidDataException($"Agent '{name}' is defined more than once in '{AgentsFilePath}'.");
                }
            }

            return agents;
        }

        private static void Save(Dictionary<string, Agent> agents)
        {
            var ordered = agents.Values
                .OrderBy(agent => agent.Name, StringComparer.Ordinal)
                .ToDictionary(agent => agent.Name, agent =>
                {
                    var stored = Copy(agent);
                    if (stored.IsPackage)
                    {
                        stored.Instructions = string.Empty;
                    }

                    return (Agent?)stored;
                });
            FileHelper.SaveFile(AgentsFilePath, JsonSerializer.Serialize(new AgentsConfiguration { Agents = ordered }, JsonOptions));
        }

        private static Agent Copy(Agent agent) => new()
        {
            Name = agent.Name,
            Description = agent.Description,
            Bookmark = agent.Bookmark,
            Extends = agent.Extends,
            Runtime = agent.Runtime == null ? null : new AgentRuntime
            {
                Tool = agent.Runtime.Tool,
                Command = agent.Runtime.Command,
                Args = agent.Runtime.Args?.ToList(),
                Model = agent.Runtime.Model
            },
            McpServers = agent.McpServers?.ToList()!,
            Instructions = agent.Instructions,
            IsPackage = agent.IsPackage
        };

        /// <summary>Checks a definition's own shape. References to other agents and servers are not looked up.</summary>
        private static void Validate(Agent agent)
        {
            if (!AgentNameHelper.IsValid(agent.Name))
            {
                throw new ArgumentException($"Agent names must be {AgentNameHelper.Rule}.", nameof(agent));
            }

            if (string.IsNullOrWhiteSpace(agent.Description) || agent.Description.Length > MaximumDescriptionLength)
            {
                throw new ArgumentException($"Agent '{agent.Name}' requires a description of at most {MaximumDescriptionLength} characters.", nameof(agent));
            }

            if (agent.Instructions == null)
            {
                throw new ArgumentException($"Agent '{agent.Name}' instructions cannot be null; use an empty string for none.", nameof(agent));
            }

            if (agent.Extends != null && (!AgentNameHelper.IsValid(agent.Extends) || agent.Extends.Equals(agent.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"Agent '{agent.Name}' must extend another agent named with {AgentNameHelper.Rule}.", nameof(agent));
            }

            if (agent.Runtime is { } runtime)
            {
                if ((runtime.Tool == null && runtime.Command == null)
                    || (runtime.Tool != null && string.IsNullOrWhiteSpace(runtime.Tool))
                    || (runtime.Command != null && string.IsNullOrWhiteSpace(runtime.Command)))
                {
                    throw new ArgumentException($"Agent '{agent.Name}' runtime requires an AI tool ID, an ACP command, or both.", nameof(agent));
                }

                if (runtime.Args?.Any(argument => argument == null) == true)
                {
                    throw new ArgumentException($"Agent '{agent.Name}' runtime has a null argument.", nameof(agent));
                }

                if (runtime.Model != null && string.IsNullOrWhiteSpace(runtime.Model))
                {
                    throw new ArgumentException($"Agent '{agent.Name}' runtime model cannot be blank; omit it to use the tool's default.", nameof(agent));
                }
            }

            if (agent.McpServers == null)
            {
                throw new ArgumentException($"Agent '{agent.Name}' MCP server list cannot be null.", nameof(agent));
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var reference in agent.McpServers)
            {
                if (string.IsNullOrWhiteSpace(reference))
                {
                    throw new ArgumentException($"Agent '{agent.Name}' has an empty MCP server reference.", nameof(agent));
                }

                if (!seen.Add(reference))
                {
                    throw new ArgumentException($"Agent '{agent.Name}' references MCP server '{reference}' more than once.", nameof(agent));
                }
            }
        }

        private static string GetLibraryDirectory(string name) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(AgentsDirectoryPath, name)));

        private static string GetHubPath(string name) => Path.Combine(GetLibraryDirectory(name), name + HubExtension);

        /// <summary>
        /// Reads a hub's frontmatter name and description and its Markdown body. Top-level scalars are plain, quoted, or
        /// block (<c>|</c> or <c>&gt;</c>); lists, maps and every other key are skipped.
        /// </summary>
        private static (string Name, string Description, string Instructions) ReadHub(string hubPath)
        {
            var lines = File.ReadAllText(hubPath, Encoding.UTF8).Replace("\r\n", "\n").Split('\n');
            if (lines.Length < 2 || lines[0].TrimEnd() != "---")
            {
                throw new InvalidDataException($"The hub '{hubPath}' must start with YAML frontmatter ('---').");
            }

            var end = Array.FindIndex(lines, 1, line => line.TrimEnd() == "---");
            if (end < 0)
            {
                throw new InvalidDataException($"The hub '{hubPath}' has unterminated YAML frontmatter.");
            }

            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var index = 1; index < end; index++)
            {
                var line = lines[index];
                var separator = line.IndexOf(':');
                if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line[0] is '#' or '-' || separator <= 0)
                {
                    continue;
                }

                var key = line[..separator].Trim();
                var value = line[(separator + 1)..].Trim();
                if (value.Length > 0 && value[0] is '|' or '>')
                {
                    var block = new List<string>();
                    while (index + 1 < end && (lines[index + 1].Length == 0 || char.IsWhiteSpace(lines[index + 1][0])))
                    {
                        block.Add(lines[++index].Trim());
                    }

                    value = value[0] == '|' ? string.Join('\n', block).TrimEnd() : string.Join(' ', block.Where(text => text.Length > 0));
                }
                else if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                {
                    try
                    {
                        value = JsonSerializer.Deserialize<string>(value) ?? string.Empty;
                    }
                    catch (JsonException exception)
                    {
                        throw new InvalidDataException($"The hub '{hubPath}' has an invalid quoted '{key}'.", exception);
                    }
                }
                else if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
                {
                    value = value[1..^1].Replace("''", "'", StringComparison.Ordinal);
                }

                fields.TryAdd(key, value);
            }

            if (!fields.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)
                || !fields.TryGetValue("description", out var description) || string.IsNullOrWhiteSpace(description))
            {
                throw new InvalidDataException($"The hub '{hubPath}' frontmatter needs a name and a description.");
            }

            return (name, description, string.Join('\n', lines.Skip(end + 1)).TrimStart('\n'));
        }

        /// <summary>
        /// Copies a package folder into the library through a staging folder, so a failed copy leaves any installed
        /// version in place. Symbolic links and junctions are refused rather than followed.
        /// </summary>
        private static void CopyPackage(string source, string destination)
        {
            if (PathsOverlap(source, destination))
            {
                throw new ArgumentException($"The package folder '{source}' overlaps its library folder '{destination}'.");
            }

            var parent = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(parent);
            var staging = Path.Combine(parent, $".byo-install-{Guid.NewGuid():N}");
            var backup = Path.Combine(parent, $".byo-backup-{Guid.NewGuid():N}");
            try
            {
                CopyDirectory(source, staging);
                var replacing = Directory.Exists(destination);
                if (replacing)
                {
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

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException($"Agent packages cannot contain symbolic links or junctions: '{entry.FullName}'.");
                }

                var target = Path.Combine(destination, entry.Name);
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    CopyDirectory(entry.FullName, target);
                }
                else
                {
                    File.Copy(entry.FullName, target);
                }
            }
        }

        private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        private static bool PathsOverlap(string first, string second)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return PathComparer.Equals(first, second)
                || first.StartsWith(second + Path.DirectorySeparatorChar, comparison)
                || second.StartsWith(first + Path.DirectorySeparatorChar, comparison);
        }

        private sealed class AgentsConfiguration
        {
            [JsonRequired]
            public Dictionary<string, Agent?> Agents { get; set; } = [];
        }
    }
}
