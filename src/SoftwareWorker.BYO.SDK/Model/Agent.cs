using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.SDK.Model
{
    /// <summary>
    /// A named AI agent installed in BYO and run with <c>byo run agent --name &lt;name&gt;</c>. An agent is
    /// composed from an ACP runtime, Markdown instructions, servers from the MCP configuration, and optionally another
    /// installed agent it extends. It can also be a Hub-and-Spoke package: a folder whose hub <c>&lt;name&gt;.md</c>
    /// supplies the name, description and instructions, and whose spokes (playbooks, templates, scripts, tests) the agent
    /// reads on demand.
    /// </summary>
    public sealed class Agent
    {
        /// <summary>Selects every configured MCP server, resolved at run time.</summary>
        public const string All = "*";

        /// <summary>Unique agent name: lowercase letters, digits, and single hyphens. Stored as the key in agents.json.</summary>
        [JsonIgnore]
        public string Name { get; set; } = string.Empty;

        /// <summary>What the agent does. Shown in listings and given to the model as the agent's role.</summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// Optional bookmark hierarchy path (e.g. "DevOps/Release") that organises the agent like saved commands and
        /// workflows. It only groups agents; names stay unique across bookmarks so <see cref="Extends"/> is unambiguous.
        /// </summary>
        public string? Bookmark { get; set; }

        /// <summary>
        /// Name of an installed base agent. The base's runtime is inherited unless this agent defines one, and its
        /// instructions and MCP servers are combined with this agent's (base first).
        /// </summary>
        public string? Extends { get; set; }

        /// <summary>The ACP agent that runs this agent, or null to inherit it or choose one with <c>--harness</c> at run time.</summary>
        public AgentRuntime? Runtime { get; set; }

        /// <summary>MCP server names from mcp.json, or <see cref="All"/>. Added to any servers inherited from the base agent.</summary>
        public List<string> McpServers { get; set; } = [];

        /// <summary>
        /// Markdown instructions that define the agent's role and behaviour. Can be empty. For a Hub-and-Spoke package
        /// they are the hub's body, read from the hub file rather than stored in agents.json.
        /// </summary>
        public string Instructions { get; set; } = string.Empty;

        /// <summary>
        /// The Hub-and-Spoke package folder, or null for an agent defined only in agents.json. Installed packages live in
        /// the BYO library (<c>~/byo/agents/&lt;name&gt;</c>); before installation it is the folder being installed.
        /// </summary>
        [JsonIgnore]
        public string? DirectoryPath { get; set; }

        /// <summary>
        /// The plugin assembly that registered the agent through an <c>IAgentProvider</c>, or null for an agent installed in
        /// agents.json. Plugin agents cannot be deleted; uninstall the plugin, or install an agent with the same name to
        /// override one.
        /// </summary>
        [JsonIgnore]
        public string? Plugin { get; internal set; }

        /// <summary>Stored marker for a packaged agent, so a missing package folder is reported instead of ignored.</summary>
        [JsonInclude]
        [JsonPropertyName("package")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        internal bool IsPackage { get; set; }
    }

    /// <summary>
    /// The ACP agent process that runs an <see cref="Agent"/>: an AI tool from the catalog, an ACP adapter command,
    /// or a tool with its launcher overridden.
    /// </summary>
    public sealed class AgentRuntime
    {
        /// <summary>AI tool ID, such as <c>claude</c>: one of the IDs from <c>AgentService.GetTools()</c>.</summary>
        public string? Tool { get; set; }

        /// <summary>ACP executable or adapter to launch instead of the tool's built-in launcher. Never a shell command string.</summary>
        public string? Command { get; set; }

        /// <summary>Launcher arguments. They replace the tool's built-in arguments; a custom command defaults to none.</summary>
        public List<string>? Args { get; set; }

        /// <summary>
        /// Model ID to select when the agent runs, or null for the tool's default. IDs are specific to the tool; list
        /// them with <c>byo agents model list</c>.
        /// </summary>
        public string? Model { get; set; }
    }

    /// <summary>A model an AI tool offers over ACP, as listed by <c>byo agents model list</c>.</summary>
    /// <param name="Id">The value to save as <see cref="AgentRuntime.Model"/>.</param>
    /// <param name="IsCurrent">Whether the tool selects this model when none is chosen.</param>
    public sealed record AgentModel(string Id, string Name, string? Description, bool IsCurrent);

    /// <summary>An AI tool that can run agents, and the ACP launcher BYO starts for it.</summary>
    public sealed record AgentTool(string Id, string DisplayName, string Command, IReadOnlyList<string> Arguments)
    {
        /// <summary>
        /// True for an ACP agent that is part of BYO and runs inside the BYO process, such as <c>local</c>: nothing is
        /// installed or started, and <see cref="Command"/> only names BYO. A runtime that sets its own command runs
        /// that command instead.
        /// </summary>
        public bool IsBuiltIn { get; init; }

        /// <summary>
        /// The tool's own session mode that works without asking for permission, such as GitHub Copilot's
        /// <c>autopilot</c>, or null when it has none. A run whose permission policy is <c>allow</c> selects it, because
        /// BYO would approve every operation anyway. It matches an offered mode by ID, by the last part of a URI ID
        /// (after <c>#</c> or <c>/</c>), or by name, ignoring case.
        /// </summary>
        public string? AutonomousMode { get; init; }

        /// <summary>
        /// The slash command, without its <c>/</c>, that the tool answers with the session's cost when its ACP updates
        /// carry none, such as GitHub Copilot's <c>usage</c>; null when it has none. BYO sends it once the prompt ends,
        /// if the tool still advertises it, and shows its answer only in the run meter.
        /// </summary>
        public string? CostCommand { get; init; }
    }

    /// <summary>
    /// An agent with its extends chain flattened and its MCP server references resolved: exactly what a run supplies to
    /// the ACP agent.
    /// </summary>
    public sealed class ComposedAgent
    {
        public required string Name { get; init; }

        public required string Description { get; init; }

        /// <summary>
        /// The installed definitions that make up the agent, from the root base agent to the agent itself. Each carries
        /// its instructions and, for a Hub-and-Spoke package, its <see cref="Agent.DirectoryPath"/>.
        /// </summary>
        public required IReadOnlyList<Agent> Lineage { get; init; }

        /// <summary>The nearest runtime defined in the lineage, or null when none defines one.</summary>
        public AgentRuntime? Runtime { get; init; }

        /// <summary>Distinct MCP server definitions by configured name, in the order the lineage first references them.</summary>
        public required IReadOnlyDictionary<string, McpServerConfiguration> McpServers { get; init; }
    }
}
