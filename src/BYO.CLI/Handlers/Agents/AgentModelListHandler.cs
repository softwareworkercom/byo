using SoftwareWorker.BYO.CLI.Handlers.Run;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Agents
{
    [Command("agents", "AI agent management (run agents with 'byo run agent')")]
    [Command("model", "Models that agent harnesses offer", Level = 2)]
    [Command("list", "List the models a harness offers, by asking it over ACP", Level = 3)]
    [Parameter("harness", "Harness ID to ask, such as claude or copilot", false, null)]
    [Parameter("name", "Agent whose saved runtime to ask, using its Directory and Auth run settings", false, null)]
    internal sealed class AgentModelListHandler : BaseCommandHandler
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

        public string? Harness { get; set; }
        public string? Name { get; set; }

        public override async Task ExecuteAsync()
        {
            if (Harness != null && Name != null)
            {
                throw new ArgumentException("Supply --harness or --name, not both.");
            }

            AgentTool launcher;
            string? directory;
            string? auth;
            if (Name != null)
            {
                // The launcher a run on the agent's own harness would use, with the same settings.
                var agent = AgentService.Compose(AgentService.GetByName(Name)?.Name
                    ?? throw new KeyNotFoundException($"Agent '{Name}' was not found. Use 'byo agents list' to see your agents."));
                var settings = new RunAgentHandler.AgentRunSettings(agent.Name);
                launcher = AgentService.ResolveRuntime(agent);
                directory = settings.Get("Directory");
                auth = settings.Get("Auth");
            }
            else
            {
                var harness = Harness ?? (UserInterfaceService.IsInteractive
                    ? UserInterfaceService.SelectSingleItem("Harness", AgentService.GetTools(), item => Markup.Escape($"{item.Id} ({item.DisplayName})")).Id
                    : throw new ArgumentException("Supply --harness with a harness ID, or --name with an agent."));
                launcher = AgentService.ResolveTool(harness);
                directory = SettingsService.Get(RunAgentHandler.AgentRunSettings.DefaultKey("Directory"), showErrorIfNotFound: false);
                auth = SettingsService.Get(RunAgentHandler.AgentRunSettings.DefaultKey("Auth"), showErrorIfNotFound: false);
            }

            UserInterfaceService.ShowGrey($"Asking {launcher.DisplayName} ({launcher.Command}) for its models...");
            using var cancellation = new CancellationTokenSource(Timeout);
            ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };
            Console.CancelKeyPress += cancelHandler;
            IReadOnlyList<AgentModel> models;
            try
            {
                models = await AgentService.ListModelsAsync(launcher, string.IsNullOrWhiteSpace(directory) ? Environment.CurrentDirectory : directory,
                    string.IsNullOrWhiteSpace(auth) ? null : auth, UserInterfaceService.ShowGrey, cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                throw new OperationCanceledException($"Listing models was cancelled or took longer than {Timeout.TotalSeconds:0} seconds. The connection to {launcher.DisplayName} has been closed.");
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }

            if (models.Count == 0)
            {
                UserInterfaceService.ShowWarning($"{launcher.DisplayName} does not let clients choose a model over ACP, so run agents on it with '--model {RunAgentHandler.ToolDefaultModel}'.");
                return;
            }

            var table = new Table().Border(TableBorder.Rounded).Title($"Models offered by {Markup.Escape(launcher.DisplayName)}")
                .AddColumn("Model").AddColumn("Name").AddColumn("Description").AddColumn("Default");
            foreach (var model in models)
            {
                table.AddRow(
                    Markup.Escape(model.Id),
                    Markup.Escape(model.Name),
                    Markup.Escape(model.Description ?? "-"),
                    model.IsCurrent ? "[green]yes[/]" : string.Empty);
            }

            UserInterfaceService.ShowTable(table);
            var harnessId = AgentService.GetTools().Any(item => item.Id == launcher.Id) ? launcher.Id : "<harness>";
            UserInterfaceService.ShowGrey($"Run an agent on one with 'byo run agent --name <agent> --harness {harnessId} --model <model>'.");
        }
    }
}
