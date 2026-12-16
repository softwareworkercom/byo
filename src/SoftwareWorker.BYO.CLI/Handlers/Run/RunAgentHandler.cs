using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using System.Globalization;
using System.Text.Json;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Run
{
    /// <summary>
    /// <c>byo run agent</c>: finds an agent by <c>--name</c> (names are unique) and runs one prompt with it over ACP on
    /// the harness (the AI tool that runs it, such as claude or copilot) and model that the required <c>--harness</c> and
    /// <c>--model</c> options name. Everything else about the run comes from the <c>System:Agents:</c> settings. Any
    /// other <c>--key value</c> pair is a token value for those settings (the <c>--task</c> text itself is sent as written).
    /// </summary>
    [AllowDynamicParameters]
    [Command("run", "Run a saved command, pipeline, or AI agent")]
    [Command("agent", "Ask an AI agent to do a task", Level = 2)]
    [Parameter("name", "Name of the agent to run", false, null)]
    [Parameter("task", "What to ask the agent to do in this run (defaults to its Prompt or PromptFile setting)", false, null)]
    [Parameter("harness", "Harness ID that runs the agent, such as claude or copilot", true, null)]
    [Parameter("model", "Model ID the harness selects for the run (see 'byo agents model list --harness <harness>'), or 'default' for the harness's own", true, null)]
    internal sealed class RunAgentHandler : BaseCommandHandler
    {
        /// <summary>The --model value that keeps the harness's own default model, for harnesses that do not let clients choose one.</summary>
        internal const string ToolDefaultModel = "default";

        /// <summary>Run settings that chose the harness and model before --harness and --model were required.</summary>
        private static readonly string[] RetiredSettings = ["Tool", "Model"];

        /// <summary>
        /// One hour: agents do real work, such as building, testing and raising a pull request, which takes far longer
        /// than a single model reply. Budgets (MaxTurns, MaxCostUsd) are the way to keep a run small.
        /// </summary>
        internal const int DefaultTimeoutSeconds = 3600;

        public string? Name { get; set; }

        /// <summary>The request for the run. Named after the option, so it hides System.Threading.Tasks.Task here.</summary>
        public string? Task { get; set; }

        public string? Harness { get; set; }
        public string? Model { get; set; }

        public override async Task ExecuteAsync()
        {
            var agents = AgentService.GetList();
            if (agents.Count == 0)
            {
                UserInterfaceService.ShowWarning("No agents found. Use 'byo agents set' to create an agent.");
                return;
            }

            await RunAgentAsync(agents, Name, Task, Harness, Model);
        }

        /// <summary>
        /// Finds the agent by <paramref name="name"/> (the --name option), or lets the user browse to it, then asks it to
        /// do <paramref name="task"/> (the --task option) on <paramref name="harnessOption"/> with <paramref name="modelOption"/>
        /// (the --harness and --model options), with the options in its System:Agents settings. An interactive run asks
        /// for a missing harness or model; BYO stops a script that leaves either out before the handler runs.
        /// </summary>
        private static async Task RunAgentAsync(List<Agent> agents, string? name, string? task, string? harnessOption, string? modelOption)
        {
            if (harnessOption != null && string.IsNullOrWhiteSpace(harnessOption))
            {
                throw new ArgumentException("--harness cannot be blank. Name a harness ID, such as claude or copilot.");
            }

            if (modelOption != null && string.IsNullOrWhiteSpace(modelOption))
            {
                throw new ArgumentException("--model cannot be blank. Name a model ID; 'byo agents model list --harness <harness>' lists them.");
            }

            var selected = FindAgent(agents, name);
            if (selected == null)
            {
                return;
            }

            var harness = harnessOption?.Trim() ?? (UserInterfaceService.IsInteractive
                ? UserInterfaceService.SelectSingleItem("Harness", AgentService.GetTools(), item => Markup.Escape($"{item.Id} ({item.DisplayName})")).Id
                : throw new ArgumentException("Supply --harness with the harness ID that runs the agent, such as claude or copilot."));
            var model = modelOption?.Trim() ?? (UserInterfaceService.IsInteractive
                ? UserInterfaceService.Ask<string>($"Which model should {harness} use? 'byo agents model list --harness {harness}' lists them.").Trim()
                : throw new ArgumentException($"Supply --model with the model ID that {harness} selects for the run. 'byo agents model list --harness {harness}' lists them."));
            ArgumentException.ThrowIfNullOrWhiteSpace(model);

            var settings = new AgentRunSettings(selected.Name);
            foreach (var retired in RetiredSettings)
            {
                if (settings.Get(retired) != null)
                {
                    UserInterfaceService.ShowWarning($"Setting '{settings.KeyOf(retired)}' is no longer used: every run names its harness and model with --harness and --model. Remove the setting.");
                }
            }

            var permissions = settings.Get("Permissions")?.ToLowerInvariant() ?? (UserInterfaceService.IsInteractive ? "prompt" : "deny");
            if (permissions is not ("prompt" or "deny" or "allow"))
            {
                throw new ArgumentException($"Setting '{settings.KeyOf("Permissions")}' must be prompt, deny, or allow.");
            }

            if (permissions == "prompt" && !UserInterfaceService.IsInteractive)
            {
                throw new ArgumentException($"Setting '{settings.KeyOf("Permissions")}' is prompt, which needs an interactive terminal. Set it to deny, or explicitly opt in with allow.");
            }

            var seconds = DefaultTimeoutSeconds;
            if (settings.Get("Timeout") is { } timeout && (!int.TryParse(timeout, NumberStyles.None, CultureInfo.InvariantCulture, out seconds)
                || seconds <= 0 || seconds > 4_294_967))
            {
                throw new ArgumentException($"Setting '{settings.KeyOf("Timeout")}' must be a positive integer number of seconds, at most 4294967.");
            }

            var budget = ReadBudget(settings);
            var agent = AgentService.Compose(selected.Name);
            var launcher = ResolveLauncher(agent, harness);
            var prompt = await ReadPromptAsync(settings, task);

            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            var interrupted = false;
            ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                interrupted = true;
                cancellation.Cancel();
            };
            Console.CancelKeyPress += cancelHandler;
            var meter = new AgentRunMeter(budget);
            var atLineStart = true;
            var completed = false;

            // Progress lines and permission prompts start on their own line, even when the agent's text did not end one.
            void EndLine()
            {
                if (!atLineStart)
                {
                    UserInterfaceService.WriteLine();
                    atLineStart = true;
                }
            }

            try
            {
                await AgentService.RunAsync(launcher, agent, prompt, settings.Get("Directory") ?? Environment.CurrentDirectory, settings.Get("Auth"),
                    model.Equals(ToolDefaultModel, StringComparison.OrdinalIgnoreCase) ? null : model, text =>
                    {
                        AnsiConsole.Write(new Text(text));
                        if (text.Length > 0)
                        {
                            atLineStart = text[^1] == '\n';
                        }
                    }, line =>
                    {
                        EndLine();
                        UserInterfaceService.ShowGrey(line);
                    },
                    (request, token) =>
                    {
                        EndLine();
                        return SelectPermissionAsync(request, permissions, token);
                    }, cancellation.Token, meter,
                    // BYO approves every operation under allow, so a harness with a mode that works without asking uses it.
                    autonomous: permissions == "allow");
                completed = true;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                if (interrupted)
                {
                    throw new OperationCanceledException("The agent run was cancelled. BYO asked the agent to stop and closed its connection.");
                }

                throw new TimeoutException($"The agent did not finish within {seconds} seconds, so BYO asked it to stop and closed its connection. For longer tasks, raise the '{settings.KeyOf("Timeout")}' setting (in seconds).");
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
                meter.Stop();
                EndLine();
                ShowMeter(meter, completed);
            }
        }

        /// <summary>
        /// The run's MaxTurns and MaxCostUsd settings, naming the keys they came from so messages about them say which
        /// key to change.
        /// </summary>
        internal static AgentRunBudget ReadBudget(AgentRunSettings settings)
        {
            int? maxTurns = null;
            if (settings.Get("MaxTurns") is { } turns)
            {
                maxTurns = int.TryParse(turns.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
                    ? value
                    : throw new ArgumentException($"Setting '{settings.KeyOf("MaxTurns")}' must be a positive whole number of turns, such as 20.");
            }

            decimal? maxCost = null;
            if (settings.Get("MaxCostUsd") is { } cost)
            {
                maxCost = decimal.TryParse(cost.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value > 0
                    ? value
                    : throw new ArgumentException($"Setting '{settings.KeyOf("MaxCostUsd")}' must be a positive amount of US dollars, such as 2.50.");
            }

            return new AgentRunBudget(maxTurns, maxCost, settings.KeyOf("MaxTurns"), settings.KeyOf("MaxCostUsd"));
        }

        /// <summary>
        /// Shows what the run used, and warns about a budget the run went over without being stopped, because the
        /// agent finished first, or that could not be checked because the agent does not report what it limits.
        /// </summary>
        private static void ShowMeter(AgentRunMeter meter, bool completed)
        {
            if (!meter.HasReadings && !completed)
            {
                // The run failed before the agent started work, so there is nothing to measure.
                return;
            }

            UserInterfaceService.ShowInformation($"Run: {meter.Summarize()}");
            if (completed && meter.OverBudget is { } overBudget)
            {
                UserInterfaceService.ShowWarning($"The run went over its budget: {overBudget}. The agent finished before BYO could stop it.");
            }

            foreach (var note in meter.GetUncheckedBudgets())
            {
                UserInterfaceService.ShowWarning(note);
            }
        }

        /// <summary>
        /// Finds the agent by name, or by browsing the bookmarks interactively. Agent names are unique, so the name alone
        /// finds an agent in any bookmark.
        /// </summary>
        private static Agent? FindAgent(List<Agent> agents, string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                if (!UserInterfaceService.IsInteractive)
                {
                    throw new ArgumentException("Supply --name to find the agent to run.");
                }

                var chosen = RunSelection.SelectItemInBookmark(agents, null, agent => agent.Bookmark,
                    agent => $"{agent.Name} ({agent.Description})", "agent to run", "agents");
                if (chosen == null)
                {
                    UserInterfaceService.ShowWarning("No agent selected.");
                }

                return chosen;
            }

            return agents.FirstOrDefault(agent => agent.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new KeyNotFoundException($"Agent '{name}' was not found. Use 'byo agents list' to see your agents.");
        }

        /// <summary>
        /// The launcher for the harness a run names: the harness's built-in launcher, or the agent's own launcher (its
        /// saved Command and Args) when its runtime is for that same harness (its Tool). The saved model is never used;
        /// the run names its own.
        /// </summary>
        /// <exception cref="ArgumentException">The harness is not in the catalog.</exception>
        internal static AgentTool ResolveLauncher(ComposedAgent agent, string harness) =>
            agent.Runtime?.Tool is { } saved && saved.Equals(harness, StringComparison.OrdinalIgnoreCase)
                ? AgentService.ResolveRuntime(agent)
                : AgentService.ResolveTool(harness);

        /// <summary>
        /// What the run asks the agent to do: the --task request, else the agent's Prompt or PromptFile setting (the
        /// default for scheduled and repeated runs), else the user is asked. The --task text is sent exactly as written:
        /// token replacement would empty an unknown {{name}}, and requests often quote template syntax.
        /// </summary>
        internal static async Task<string> ReadPromptAsync(AgentRunSettings settings, string? task)
        {
            if (task != null)
            {
                return string.IsNullOrWhiteSpace(task)
                    ? throw new ArgumentException("--task cannot be blank. Describe what the agent should do.")
                    : task;
            }

            var text = settings.Get("Prompt");
            var file = settings.Get("PromptFile");
            if (text != null && file != null)
            {
                throw new ArgumentException($"Set only one of '{settings.KeyOf("Prompt")}' and '{settings.KeyOf("PromptFile")}'.");
            }

            var prompt = text ?? (file != null ? await System.IO.File.ReadAllTextAsync(file)
                : UserInterfaceService.IsInteractive ? UserInterfaceService.Ask<string>("What should the agent do?")
                : throw new ArgumentException($"Supply --task with what the agent should do, or set '{settings.KeyOf("Prompt")}' or '{settings.KeyOf("PromptFile")}'."));
            ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
            return prompt;
        }

        internal static Task<string?> SelectPermissionAsync(JsonElement request, string policy, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var allow = policy == "allow";
            var toolCall = request.GetProperty("toolCall");
            UserInterfaceService.ShowGrey($"ACP permission request: {toolCall.GetRawText()}");
            if (policy == "prompt")
            {
                allow = UserInterfaceService.Confirm("Allow this operation once?", defaultValue: false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var kind = allow ? "allow_once" : "reject_once";
            var option = request.GetProperty("options").EnumerateArray()
                .FirstOrDefault(option => option.GetProperty("kind").GetString() == kind);
            if (!allow || option.ValueKind == JsonValueKind.Undefined)
            {
                UserInterfaceService.ShowWarning("ACP operation denied (or no compatible one-time permission option was offered).");
            }
            return System.Threading.Tasks.Task.FromResult(option.ValueKind == JsonValueKind.Undefined ? null : option.GetProperty("optionId").GetString());
        }

        /// <summary>
        /// Reads an agent run option from "System:Agents:&lt;agent&gt;:&lt;option&gt;", then from the shared default
        /// "System:Agents:&lt;option&gt;". Blank values count as unset.
        /// </summary>
        internal sealed class AgentRunSettings(string agentName)
        {
            private readonly Dictionary<string, string> _sources = new(StringComparer.OrdinalIgnoreCase);

            public static string AgentKey(string agentName, string option) => $"{SystemConstants.SYSTEM_AgentsPrefix}{agentName}:{option}";

            public static string DefaultKey(string option) => $"{SystemConstants.SYSTEM_AgentsPrefix}{option}";

            public string? Get(string option)
            {
                foreach (var key in new[] { AgentKey(agentName, option), DefaultKey(option) })
                {
                    var value = SettingsService.Get(key, showErrorIfNotFound: false);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        _sources[option] = key;
                        return value;
                    }
                }

                return null;
            }

            /// <summary>The key a value came from, for error messages; the agent's own key when the option is unset.</summary>
            public string KeyOf(string option) => _sources.GetValueOrDefault(option) ?? AgentKey(agentName, option);
        }
    }
}
