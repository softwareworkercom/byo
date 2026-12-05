using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;
using System.Text.Json;

namespace SoftwareWorker.BYO.CLI.Handlers.Agents
{
    [TrunkCommand("agents", "AI agent management (run agents with 'byo run --target agent')")]
    [BranchCommand("list", "List all AI agents")]
    internal sealed class AgentListHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            var agents = AgentService.GetList();

            if (agents.Count == 0)
            {
                UserInterfaceService.ShowWarning("No agents found. Use 'byo agents set' to create an agent.");
                return;
            }

            var grouped = agents
                .GroupBy(agent => FolderNavigationService.NormalizePath(agent.Bookmark))
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);

            foreach (var group in grouped)
            {
                var folderHeader = string.IsNullOrEmpty(group.Key) ? "[grey](root)[/]" : $"[cyan]{Markup.Escape(group.Key)}[/]";
                UserInterfaceService.ShowMarkup($"[bold]📁 {folderHeader}[/]");
                UserInterfaceService.WriteLine();

                foreach (var agent in group.OrderBy(agent => agent.Name, StringComparer.Ordinal))
                {
                    var panel = new Panel(BuildAgentContent(agent))
                        .Header($"[cyan bold]{Markup.Escape(agent.Name)}[/]")
                        .Border(BoxBorder.Rounded)
                        .BorderColor(Color.Cyan);

                    UserInterfaceService.ShowPanel(panel);
                    UserInterfaceService.WriteLine();
                }
            }

            UserInterfaceService.ShowGrey($"Total agents: {agents.Count}");

            await Task.CompletedTask;
        }

        private static string BuildAgentContent(Agent agent)
        {
            var lines = new List<string>
            {
                $"[yellow]Name:[/] {Markup.Escape(agent.Name)}",
                $"[yellow]Description:[/] {Markup.Escape(agent.Description)}",
                $"[yellow]Bookmark:[/] {Markup.Escape(agent.Bookmark ?? string.Empty)}",
                $"[yellow]Extends:[/] {Markup.Escape(agent.Extends ?? "-")}",
                $"[yellow]Runtime:[/] {Markup.Escape(DescribeRuntime(agent.Runtime, agent.Extends != null))}",
                $"[yellow]MCP servers:[/] {Markup.Escape(DescribeReferences(agent.McpServers))}"
            };

            if (agent.Plugin != null)
            {
                lines.Add($"[yellow]Plugin:[/] {Markup.Escape(agent.Plugin)}");
            }

            if (agent.DirectoryPath != null)
            {
                lines.Add($"[yellow]Package:[/] Hub-and-Spoke, {Markup.Escape(agent.DirectoryPath)}");
            }

            var instructionLines = agent.Instructions.Split('\n').Length;
            lines.Add(string.IsNullOrWhiteSpace(agent.Instructions)
                ? "[yellow]Instructions:[/] [grey]none[/]"
                : $"[yellow]Instructions:[/] {instructionLines} line(s){(agent.DirectoryPath == null ? string.Empty : " in the hub")}");

            // Report references that stop the agent from running, without failing the whole list.
            try
            {
                AgentService.Compose(agent.Name);
            }
            catch (Exception exception) when (exception is KeyNotFoundException or InvalidDataException or JsonException)
            {
                lines.Add(string.Empty);
                lines.Add($"[red]Cannot run:[/] {Markup.Escape(exception.Message)}");
            }

            return string.Join(Environment.NewLine, lines);
        }

        private static string DescribeRuntime(AgentRuntime? runtime, bool inherits)
        {
            if (runtime == null)
            {
                return inherits ? "inherited" : "none (set System:Agents:<name>:Tool)";
            }

            var arguments = runtime.Args is { Count: > 0 } args ? " " + string.Join(' ', args) : string.Empty;
            var model = runtime.Model == null ? string.Empty : $", model {runtime.Model}";
            if (runtime.Command != null)
            {
                return (runtime.Tool == null ? runtime.Command + arguments : $"{runtime.Tool} via {runtime.Command}{arguments}") + model;
            }

            // Arguments without a command replace the tool's built-in launcher arguments.
            return (runtime.Args == null ? runtime.Tool! : $"{runtime.Tool} with arguments:{(arguments.Length == 0 ? " (none)" : arguments)}") + model;
        }

        private static string DescribeReferences(IEnumerable<string> references)
        {
            var names = references.Select(reference => reference == Agent.All ? "all" : reference).ToArray();
            return names.Length == 0 ? "-" : string.Join(", ", names);
        }
    }
}
