using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;
using System.Text.Json;

namespace SoftwareWorker.BYO.CLI.Handlers.Agents
{
    [TrunkCommand("agents", "AI agent management (run agents with 'byo run --target agent')")]
    [BranchCommand("set", "Create a new AI agent, or install a Hub-and-Spoke agent package with --path")]
    [Parameter("bookmark", "Bookmark hierarchy path (e.g. DevOps/Deploy)", false, null)]
    [Parameter("name", "Agent name (lowercase letters, digits, and single hyphens); taken from the hub with --path", false, null)]
    [Parameter("description", "What the agent does (maximum 1024 characters); taken from the hub with --path", false, null)]
    [Parameter("path", "Hub-and-Spoke agent package folder, or its hub <name>.md, to install with its playbooks, templates, scripts and tests", false, null)]
    [Parameter("instructions", "Markdown agent instructions (optional; use this or --file; not with --path)", false, null)]
    [Parameter("file", "UTF-8 file containing Markdown agent instructions (not with --path)", false, null)]
    [Parameter("extends", "Agent whose runtime, instructions, and MCP servers are inherited", false, null)]
    [Parameter("tool", "AI tool ID that runs the agent, such as claude or copilot", false, null)]
    [Parameter("command", "ACP executable or adapter that runs the agent (never a shell command string)", false, null)]
    [Parameter("args", "ACP launcher arguments as a JSON string array; replaces default arguments", false, null)]
    [Parameter("model", "Model ID for the runtime (requires --tool or --command; see 'agents model list')", false, null)]
    [Parameter("mcpservers", "Comma-separated MCP server names from 'agents mcp add', or * for every server", false, null)]
    internal sealed class AgentSetHandler : BaseCommandHandler
    {
        public string? Bookmark { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Path { get; set; }
        public string? Instructions { get; set; }
        public string? File { get; set; }
        public string? Extends { get; set; }
        public string? Tool { get; set; }
        public string? Command { get; set; }
        public string? Args { get; set; }
        public string? Model { get; set; }
        public string? McpServers { get; set; }

        public override async Task ExecuteAsync()
        {
            var arguments = ParseArguments(Args);
            if ((arguments != null || Model != null) && Tool == null && Command == null)
            {
                throw new ArgumentException("--args and --model require --tool or --command, because they belong to the agent's runtime.");
            }

            Agent agent;
            if (Path != null)
            {
                // A Hub-and-Spoke package is described by its hub, the single source of its name, description and instructions.
                if (Description != null || Instructions != null || File != null)
                {
                    throw new ArgumentException("--description, --instructions and --file come from the hub with --path. Edit the hub instead.");
                }

                agent = AgentService.ReadPackage(Path);
                if (Name != null && !Name.Equals(agent.Name, StringComparison.Ordinal))
                {
                    throw new ArgumentException($"The package at '{Path}' is the agent '{agent.Name}', not '{Name}'.");
                }
            }
            else
            {
                if (UserInterfaceService.IsInteractive)
                {
                    Name ??= UserInterfaceService.AskInput("Agent name");
                    Description ??= UserInterfaceService.AskInput("What does the agent do");
                }

                if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Description))
                {
                    throw new ArgumentException("Supply --name and --description, or --path for a Hub-and-Spoke agent package.");
                }

                if (Instructions != null && File != null)
                {
                    throw new ArgumentException("Supply at most one of --instructions or --file.");
                }

                agent = new Agent
                {
                    Name = Name,
                    Description = Description,
                    Instructions = Instructions ?? (File == null ? string.Empty : await System.IO.File.ReadAllTextAsync(File))
                };
            }

            agent.Bookmark = string.IsNullOrWhiteSpace(Bookmark) ? null : Bookmark;
            agent.Extends = Extends;
            agent.Runtime = Tool == null && Command == null ? null : new AgentRuntime { Tool = Tool, Command = Command, Args = arguments?.ToList(), Model = string.IsNullOrWhiteSpace(Model) ? null : Model };
            agent.McpServers = SplitNames(McpServers);

            var existing = AgentService.GetByName(agent.Name);
            var exists = existing != null;
            if (existing != null)
            {
                // Installing over a plugin's agent overrides it; deleting the override brings the plugin's agent back.
                var plugin = existing.Plugin;
                if (!UserInterfaceService.IsInteractive)
                {
                    throw new InvalidOperationException(plugin == null
                        ? $"Agent '{agent.Name}' already exists. Run 'byo agents set' interactively to update it, or delete it first."
                        : $"Agent '{agent.Name}' is registered by plugin '{plugin}'. Run 'byo agents set' interactively to override it with your own definition.");
                }

                var question = plugin == null
                    ? $"An agent named '{Markup.Escape(agent.Name)}' already exists. Do you want to update all other properties?"
                    : $"Agent '{Markup.Escape(agent.Name)}' is registered by plugin '{Markup.Escape(plugin)}'. Do you want to override it with your own definition?";
                if (!UserInterfaceService.Confirm(question))
                {
                    UserInterfaceService.ShowWarning("Agent update cancelled.");
                    return;
                }
            }

            var installed = AgentService.Install(agent, overwrite: exists);
            UserInterfaceService.ShowGreen(exists ? "Agent updated successfully!" : "Agent added successfully!");
            if (installed.DirectoryPath != null)
            {
                UserInterfaceService.ShowGrey($"Hub-and-Spoke package installed at '{installed.DirectoryPath}'.");
            }

            // MCP servers can be added after the agent, so missing references are reported rather than rejected.
            try
            {
                if (AgentService.Compose(installed.Name).Runtime == null)
                {
                    UserInterfaceService.ShowGrey($"No runtime is defined in this agent or its base agents, so set 'System:Agents:{installed.Name}:Tool' before running it.");
                }
            }
            catch (Exception exception) when (exception is KeyNotFoundException or InvalidDataException or JsonException)
            {
                UserInterfaceService.ShowWarning($"The agent cannot run until this is fixed: {exception.Message}");
            }

            var bookmark = installed.Bookmark == null ? string.Empty : $" --bookmark '{installed.Bookmark}'";
            UserInterfaceService.ShowGrey($"Run it with: byo run --target agent{bookmark} --name {installed.Name} (set its prompt in 'System:Agents:{installed.Name}:Prompt', or enter it when asked)");
        }

        /// <summary>Parses an --args value: a JSON array of non-null strings, or null when the option was not supplied.</summary>
        private static string[]? ParseArguments(string? json)
        {
            if (json == null)
            {
                return null;
            }

            var arguments = JsonSerializer.Deserialize<string[]>(json)
                ?? throw new ArgumentException("--args must be a JSON string array.");
            return arguments.Any(argument => argument == null)
                ? throw new ArgumentException("--args cannot contain null values.")
                : arguments;
        }

        /// <summary>Splits a comma-separated option into trimmed, non-empty names. An absent option means none.</summary>
        private static List<string> SplitNames(string? value) => value == null
            ? []
            : value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}
