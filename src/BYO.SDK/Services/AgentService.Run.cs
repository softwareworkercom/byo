using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Secrets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Running composed agents over the Agent Client Protocol (ACP): resolving the launcher from the tool catalog, then
    /// sending one prompt with exactly the agent's instructions, MCP servers and package folders.
    /// </summary>
    public static partial class AgentService
    {
        /// <summary>
        /// Resolves a tool's launcher from the catalog. A command replaces the built-in launcher and defaults to no
        /// arguments; arguments alone replace the built-in launcher's arguments.
        /// </summary>
        /// <exception cref="ArgumentException">The tool ID is not in the catalog.</exception>
        internal static AgentTool ResolveTool(string id, string? command = null, string[]? arguments = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            var tool = Tools.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Unknown AI tool '{id}'. Supported IDs: {string.Join(", ", Tools.Select(item => item.Id))}.");
            if (command != null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(command);
                return tool with { Command = command, Arguments = arguments ?? [], IsBuiltIn = false };
            }

            if (tool.IsBuiltIn && arguments is { Length: > 0 })
            {
                throw new ArgumentException($"AI tool '{tool.Id}' is built into BYO, so it has no launcher to pass arguments to. Remove the arguments, or set a command to run another ACP agent.");
            }

            return tool with { Arguments = arguments ?? tool.Arguments };
        }

        /// <summary>
        /// Resolves the launcher for a composed agent: the tool chosen at run time, which replaces the agent's runtime
        /// with that tool's built-in launcher, or otherwise the runtime the agent composes.
        /// </summary>
        /// <exception cref="ArgumentException">No tool is chosen and the agent defines no runtime, or the tool is unknown.</exception>
        internal static AgentTool ResolveRuntime(ComposedAgent agent, string? tool = null)
        {
            ArgumentNullException.ThrowIfNull(agent);
            if (tool != null)
            {
                return ResolveTool(tool);
            }

            var runtime = agent.Runtime
                ?? throw new ArgumentException($"Agent '{agent.Name}' does not define a runtime. Name an AI tool ID, such as claude or copilot, instead.");
            var arguments = runtime.Args?.ToArray();
            return runtime.Tool != null
                ? ResolveTool(runtime.Tool, runtime.Command, arguments)
                : new AgentTool(agent.Name, agent.Name, runtime.Command!, arguments ?? []);
        }

        /// <summary>
        /// Starts <paramref name="launcher"/>, opens an ACP session in <paramref name="directory"/> with the agent's MCP
        /// servers and package folders, selects <paramref name="model"/> when one is given, sends one prompt, and streams
        /// the reply until the turn ends.
        /// </summary>
        /// <param name="model">Model ID to select, or null for the tool's default.</param>
        /// <param name="writeText">Receives the agent's message text as it streams.</param>
        /// <param name="reportActivity">Receives progress such as tool calls.</param>
        /// <param name="selectPermission">Answers an ACP permission request with an offered option ID, or null to cancel it.</param>
        /// <param name="meter">
        /// Measures the run from what the agent reports, and stops the agent when the run goes over the meter's budget.
        /// A run that the agent ends on its own still succeeds when it went over; the meter says so. When the agent
        /// reported no cost and its tool has a <see cref="AgentTool.CostCommand"/>, BYO asks that command once the prompt
        /// ends and gives the meter its answer.
        /// </param>
        /// <param name="autonomous">
        /// True when every operation the agent asks for is approved anyway (the <c>allow</c> permission policy): the
        /// session is switched to the tool's <see cref="AgentTool.AutonomousMode"/>, when it has one, so that the agent
        /// works without asking.
        /// </param>
        /// <exception cref="ArgumentException">The tool does not offer <paramref name="model"/>.</exception>
        /// <exception cref="NotSupportedException">A model is given but the tool does not let clients choose one.</exception>
        /// <exception cref="AgentBudgetExceededException">The run went over its budget, so BYO stopped the agent before it finished.</exception>
        internal static async Task RunAsync(AgentTool launcher, ComposedAgent agent, string prompt, string directory, string? authMethod,
            string? model, Action<string> writeText, Action<string> reportActivity,
            Func<JsonElement, CancellationToken, Task<string?>> selectPermission, CancellationToken cancellationToken,
            AgentRunMeter? meter = null, bool autonomous = false)
        {
            ArgumentNullException.ThrowIfNull(launcher);
            ArgumentNullException.ThrowIfNull(agent);
            ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
            var servers = agent.McpServers;
            var packages = GetPackageDirectories(agent.Lineage);
            var promptBlocks = BuildPrompt(prompt, agent.Lineage);

            // The agent is never handed its MCP servers' credentials; this holds them for the length of the run. BYO's
            // own agent runs in this process, so it alone needs no proxy in front of a remote server.
            await using var credentials = new McpCredentialHost(proxyRemoteServers: !launcher.IsBuiltIn);
            await InSessionAsync(launcher, directory, authMethod, writeText, reportActivity, selectPermission, meter,
                (initialized, workingDirectory) =>
                {
                    var parameters = new JsonObject { ["mcpServers"] = BuildMcpServers(servers, initialized, workingDirectory, credentials) };
                    if (packages.Count > 0 && HasCapability(initialized, "sessionCapabilities", "additionalDirectories"))
                    {
                        // Only the agent's own Hub-and-Spoke packages, so it can read its spokes and nothing else in the library.
                        parameters["additionalDirectories"] = new JsonArray(packages.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray());
                    }
                    return parameters;
                },
                async (client, sessionId, session, token) =>
                {
                    if (model != null)
                    {
                        await SelectModelAsync(client, sessionId, session, model, agent.Name, token);
                        reportActivity($"Using model '{model}'.");
                    }

                    if (autonomous && launcher.AutonomousMode is { } autonomousMode)
                    {
                        await SelectAutonomousModeAsync(client, sessionId, session, launcher, autonomousMode, reportActivity, token);
                    }

                    reportActivity($"Loaded {servers.Count} BYO MCP server(s) and {packages.Count} agent package(s) for agent '{agent.Name}'.");
                    var result = await client.RequestAsync("session/prompt", new { sessionId, prompt = promptBlocks }, token);
                    meter?.ObservePromptResult(result);
                    var stopReason = result.GetProperty("stopReason").GetString();
                    if (stopReason == "end_turn")
                    {
                        // Finished, even when the run was cancelled while the answer was on its way.
                        if (meter is { Cost: null } && launcher.CostCommand is { } costCommand && client.OffersCommand(costCommand))
                        {
                            await AskCostAsync(client, launcher, costCommand, meter, reportActivity, token);
                        }

                        return true;
                    }

                    if (meter?.OverBudget is { } overBudget)
                    {
                        throw new AgentBudgetExceededException($"BYO stopped the agent: {overBudget}.");
                    }

                    // The agent ended its turn because the run was cancelled and the client asked it to stop.
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException($"The ACP prompt stopped with reason '{stopReason}' instead of completing.");
                }, cancellationToken);
        }

        /// <summary>
        /// Starts <paramref name="launcher"/>, opens an ACP session in <paramref name="directory"/>, and returns the models
        /// the tool offers for it, or none when the tool does not let clients choose a model.
        /// </summary>
        internal static Task<IReadOnlyList<AgentModel>> ListModelsAsync(AgentTool launcher, string directory, string? authMethod,
            Action<string> reportActivity, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(launcher);
            return InSessionAsync(launcher, directory, authMethod, _ => { }, reportActivity, (_, _) => Task.FromResult<string?>(null), null,
                (_, _) => new JsonObject { ["mcpServers"] = new JsonArray() },
                (_, _, session, _) => Task.FromResult(ReadModels(session).Models), cancellationToken);
        }

        /// <summary>
        /// The models a <c>session/new</c> response offers. ACP's session config options carry them as the select option
        /// with category "model", flat or grouped; agents built on the earlier protocol send a "models" object instead.
        /// <see cref="ModelChoice.ConfigId"/> is the option to set, or null for the earlier protocol.
        /// </summary>
        internal static ModelChoice ReadModels(JsonElement session)
        {
            if (ReadSelectOption(session, "model") is (var configId, var models))
            {
                return new ModelChoice(configId, models);
            }

            if (session.TryGetProperty("models", out var legacy) && legacy.ValueKind == JsonValueKind.Object
                && legacy.TryGetProperty("availableModels", out var available) && available.ValueKind == JsonValueKind.Array)
            {
                var current = GetString(legacy, "currentModelId");
                return new ModelChoice(null, available.EnumerateArray()
                    .Where(entry => GetString(entry, "modelId") != null)
                    .Select(entry => new AgentModel(GetString(entry, "modelId")!, GetString(entry, "name") ?? GetString(entry, "modelId")!,
                        GetString(entry, "description"), GetString(entry, "modelId") == current))
                    .ToArray());
            }

            return new ModelChoice(null, []);
        }

        /// <summary>The models a session offers, and the config option that selects one (null for the earlier protocol).</summary>
        internal sealed record ModelChoice(string? ConfigId, IReadOnlyList<AgentModel> Models);

        /// <summary>
        /// The modes a <c>session/new</c> response offers: the session config option with category "mode", or the
        /// earlier protocol's "modes" object. <see cref="ModeChoice.ConfigId"/> is the option to set, or null for the
        /// earlier protocol, which sets a mode with <c>session/set_mode</c>.
        /// </summary>
        internal static ModeChoice ReadModes(JsonElement session)
        {
            if (ReadSelectOption(session, "mode") is (var configId, var options))
            {
                return new ModeChoice(configId, options.Select(option => new SessionMode(option.Id, option.Name, option.IsCurrent)).ToArray());
            }

            if (session.TryGetProperty("modes", out var legacy) && legacy.ValueKind == JsonValueKind.Object
                && legacy.TryGetProperty("availableModes", out var available) && available.ValueKind == JsonValueKind.Array)
            {
                var current = GetString(legacy, "currentModeId");
                return new ModeChoice(null, available.EnumerateArray()
                    .Where(entry => GetString(entry, "id") != null)
                    .Select(entry => new SessionMode(GetString(entry, "id")!, GetString(entry, "name") ?? GetString(entry, "id")!, GetString(entry, "id") == current))
                    .ToArray());
            }

            return new ModeChoice(null, []);
        }

        /// <summary>The modes a session offers, and the config option that selects one (null for the earlier protocol).</summary>
        internal sealed record ModeChoice(string? ConfigId, IReadOnlyList<SessionMode> Modes);

        /// <summary>A session mode an agent offers, such as Copilot's Agent, Plan and Autopilot.</summary>
        internal sealed record SessionMode(string Id, string Name, bool IsCurrent)
        {
            /// <summary>
            /// Whether this is the mode <paramref name="wanted"/> names: by its ID, by the last part of a URI ID (after
            /// <c>#</c> or <c>/</c>, as in Copilot's <c>https://agentclientprotocol.com/protocol/session-modes#autopilot</c>),
            /// or by its name, ignoring case.
            /// </summary>
            public bool Is(string wanted) =>
                Id.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || Id[(Id.LastIndexOfAny(['#', '/']) + 1)..].Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || Name.Equals(wanted, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The first select config option of <paramref name="category"/> in a <c>session/new</c> response, with its
        /// values, flat or grouped, or null when there is none.
        /// </summary>
        private static (string ConfigId, List<AgentModel> Values)? ReadSelectOption(JsonElement session, string category)
        {
            if (!session.TryGetProperty("configOptions", out var configOptions) || configOptions.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var option in configOptions.EnumerateArray())
            {
                if (GetString(option, "category") != category || GetString(option, "type") != "select"
                    || GetString(option, "id") is not { } configId
                    || !option.TryGetProperty("options", out var values) || values.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var current = GetString(option, "currentValue");
                var entries = new List<AgentModel>();
                foreach (var value in values.EnumerateArray())
                {
                    // Grouped options hold their own options; flat and grouped are never mixed in one list.
                    var group = value.TryGetProperty("group", out _) && value.TryGetProperty("options", out var grouped)
                        && grouped.ValueKind == JsonValueKind.Array ? grouped.EnumerateArray().ToArray() : [value];
                    entries.AddRange(group
                        .Where(entry => GetString(entry, "value") != null)
                        .Select(entry => new AgentModel(GetString(entry, "value")!, GetString(entry, "name") ?? GetString(entry, "value")!,
                            GetString(entry, "description"), GetString(entry, "value") == current)));
                }

                return (configId, entries);
            }

            return null;
        }

        /// <summary>
        /// Switches the session to the tool's autonomous mode: through the session config option with category "mode",
        /// or <c>session/set_mode</c> for agents built on the earlier protocol. Every operation is approved anyway, so
        /// when the session does not offer the mode, or the agent refuses the switch (as a managed policy can), the
        /// agent keeps its mode and asks, BYO approves, and the run goes on and says so.
        /// </summary>
        private static async Task SelectAutonomousModeAsync(AcpClient client, string sessionId, JsonElement session, AgentTool launcher,
            string wanted, Action<string> reportActivity, CancellationToken cancellationToken)
        {
            var choice = ReadModes(session);
            var mode = choice.Modes.FirstOrDefault(item => item.Is(wanted));
            if (mode == null)
            {
                reportActivity($"{launcher.DisplayName} offers no {wanted} mode in this session, so it asks before operations and BYO allows them.");
                return;
            }

            if (!mode.IsCurrent)
            {
                try
                {
                    if (choice.ConfigId != null)
                    {
                        await client.RequestAsync("session/set_config_option", new { sessionId, configId = choice.ConfigId, value = mode.Id }, cancellationToken);
                    }
                    else
                    {
                        await client.RequestAsync("session/set_mode", new { sessionId, modeId = mode.Id }, cancellationToken);
                    }
                }
                catch (InvalidOperationException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    reportActivity($"{launcher.DisplayName} did not switch to its {mode.Name} mode, so it asks before operations and BYO allows them: {exception.Message}");
                    return;
                }
            }

            reportActivity($"Using {launcher.DisplayName}'s {mode.Name} mode: every operation is allowed, so it works without asking.");
        }

        /// <summary>How long a tool's cost command may take, once the prompt has ended.</summary>
        internal static TimeSpan CostCommandTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Asks the tool's cost command for the session's cost, once the prompt has ended, when its ACP updates carried
        /// none. The run is already finished, so a command that fails, is cut short, or states no cost leaves the cost
        /// unreported instead of failing the run.
        /// </summary>
        private static async Task AskCostAsync(AcpClient client, AgentTool launcher, string command, AgentRunMeter meter,
            Action<string> reportActivity, CancellationToken cancellationToken)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(CostCommandTimeout);
            try
            {
                var answer = await client.AskCommandAsync(command, limit.Token);
                if (AgentRunMeter.ReadCostReport(answer) is { } cost)
                {
                    meter.ReportCost(cost);
                }
                else
                {
                    reportActivity($"{launcher.DisplayName} stated no cost in its /{command} answer.");
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or InvalidDataException or IOException)
            {
                reportActivity($"{launcher.DisplayName} did not state its cost: /{command} failed: {exception.Message}");
            }
        }

        private static async Task SelectModelAsync(AcpClient client, string sessionId, JsonElement session, string model, string agentName,
            CancellationToken cancellationToken)
        {
            var choice = ReadModels(session);
            if (choice.Models.Count == 0)
            {
                throw new NotSupportedException($"The AI tool running agent '{agentName}' does not let clients choose a model, so model '{model}' cannot be used. Remove the model to use the tool's default.");
            }

            var selected = choice.Models.FirstOrDefault(item => item.Id.Equals(model, StringComparison.Ordinal))
                ?? choice.Models.FirstOrDefault(item => item.Id.Equals(model, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Model '{model}' is not offered for agent '{agentName}'. Offered models: {string.Join(", ", choice.Models.Select(item => item.Id))}. Use 'byo agents model list' to see them.");
            if (selected.IsCurrent)
            {
                return;
            }

            if (choice.ConfigId != null)
            {
                await client.RequestAsync("session/set_config_option", new { sessionId, configId = choice.ConfigId, value = selected.Id }, cancellationToken);
            }
            else
            {
                await client.RequestAsync("session/set_model", new { sessionId, modelId = selected.Id }, cancellationToken);
            }
        }

        private static string? GetString(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        /// <summary>
        /// Starts the launcher, initializes ACP, authenticates when asked, opens a session with the parameters
        /// <paramref name="sessionParameters"/> builds, and runs <paramref name="work"/> in it. Cancellation sends
        /// <c>session/cancel</c> before the transport closes and the agent process stops; while a request is waiting
        /// in the session, the client first gives the agent its grace period to end its turn.
        /// </summary>
        private static async Task<T> InSessionAsync<T>(AgentTool launcher, string directory, string? authMethod,
            Action<string> writeText, Action<string> reportActivity, Func<JsonElement, CancellationToken, Task<string?>> selectPermission,
            AgentRunMeter? meter, Func<JsonElement, string, JsonObject> sessionParameters,
            Func<AcpClient, string, JsonElement, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
        {
            directory = Path.GetFullPath(directory);
            if (!Directory.Exists(directory))
            {
                throw new DirectoryNotFoundException($"Agent working directory '{directory}' does not exist.");
            }

            await using var transport = await ConnectAsync(launcher, directory, cancellationToken);
            var client = new AcpClient(transport, writeText, reportActivity, selectPermission) { IsBuiltInAgent = launcher.IsBuiltIn, Meter = meter };
            try
            {
                var version = (Assembly.GetEntryAssembly() ?? typeof(AgentService).Assembly).GetName().Version;
                var initialized = await client.RequestAsync("initialize", new
                {
                    protocolVersion = 1,
                    clientCapabilities = new { },
                    clientInfo = new { name = "byo", version = version?.ToString() ?? "0.0.0" }
                }, cancellationToken);
                if (initialized.GetProperty("protocolVersion").GetInt32() != 1)
                {
                    throw new NotSupportedException("The agent did not negotiate ACP protocol version 1.");
                }

                if (authMethod != null)
                {
                    if (!initialized.TryGetProperty("authMethods", out var methods)
                        || !methods.EnumerateArray().Any(method => method.GetProperty("id").GetString() == authMethod))
                    {
                        throw new ArgumentException($"The agent does not offer authentication method '{authMethod}'. Log in using its CLI first, or choose an advertised ACP method.");
                    }
                    await client.RequestAsync("authenticate", new { methodId = authMethod }, cancellationToken);
                }

                var parameters = sessionParameters(initialized, directory);
                parameters["cwd"] = directory;
                var session = await client.RequestAsync("session/new", parameters, cancellationToken);
                var sessionId = session.GetProperty("sessionId").GetString()
                    ?? throw new InvalidDataException("The ACP agent did not return a session ID.");
                client.SetSession(sessionId);
                return await work(client, sessionId, session, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await client.CancelAsync(timeout.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException)
                {
                    reportActivity("The agent could not acknowledge cancellation; closing its transport.");
                }
                throw;
            }
        }

        /// <summary>
        /// Creates the model engine behind the built-in <c>local</c> AI tool. The BYO CLI sets this when it starts; the
        /// SDK package itself carries no model runtime, so other hosts have none.
        /// </summary>
        internal static Func<ILocalModelEngine>? LocalEngineFactory { get; set; }

        /// <exception cref="InvalidOperationException">This process has no local model engine.</exception>
        private static ILocalModelEngine CreateLocalEngine() => LocalEngineFactory?.Invoke()
            ?? throw new InvalidOperationException($"The '{LocalAgent.ToolId}' AI tool runs models inside the BYO CLI (byo), which supplies the model runtime. This process has none.");

        /// <summary>
        /// Downloads a model for the built-in <c>local</c> AI tool, reporting progress as a percentage from 0 to 100.
        /// </summary>
        /// <exception cref="ArgumentException">No local model has that ID.</exception>
        internal static async Task DownloadLocalModelAsync(string model, Action<float> reportProgress, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(model);
            await using var engine = CreateLocalEngine();
            await engine.DownloadAsync(model, reportProgress, cancellationToken);
        }

        /// <summary>The models of the built-in <c>local</c> AI tool, downloaded or not.</summary>
        internal static async Task<IReadOnlyList<LocalModel>> ListLocalModelsAsync(CancellationToken cancellationToken)
        {
            await using var engine = CreateLocalEngine();
            return await engine.ListModelsAsync(cancellationToken);
        }

        /// <summary>
        /// Opens the ACP connection to a launcher: BYO's own agent runs in this process, and every other launcher is
        /// started as a process that speaks ACP over stdio.
        /// </summary>
        private static Task<ITransport> ConnectAsync(AgentTool launcher, string directory, CancellationToken cancellationToken)
        {
            if (launcher.IsBuiltIn)
            {
                // Created before connecting, so a bad setting is reported with its key rather than as an agent failure.
                var engine = CreateLocalEngine();
                var defaultModel = SettingsService.Get(SystemConstants.SYSTEM_LocalModel, showErrorIfNotFound: false);
                return AcpLoopback.ConnectAsync(launcher.DisplayName, async (agentTransport, stopping) =>
                {
                    await using (engine)
                    {
                        await new LocalAgent(agentTransport, engine, string.IsNullOrWhiteSpace(defaultModel) ? null : defaultModel.Trim()).RunAsync(stopping);
                    }
                }, cancellationToken);
            }

            return AcpTransport.Create(new StdioClientTransportOptions
            {
                Name = launcher.DisplayName,
                Command = launcher.Command,
                Arguments = launcher.Arguments.ToArray(),
                WorkingDirectory = directory,

                // Every byo the agent runs inherits this, and refuses at once to show it a secret.
                EnvironmentVariables = new Dictionary<string, string?> { [AgentContext.Variable] = launcher.Id },
                StandardErrorLines = Console.Error.WriteLine,
                ShutdownTimeout = TimeSpan.FromSeconds(2)
            }).ConnectAsync(cancellationToken);
        }

        internal static JsonArray BuildPrompt(string prompt, IReadOnlyList<Agent> lineage)
        {
            var blocks = new JsonArray();
            if (lineage.Count > 0)
            {
                // ACP has no system prompt field, so the agent's role travels as leading context, ahead of the task.
                var agent = lineage[^1];
                var text = new StringBuilder($"You are acting as the BYO agent '{agent.Name}': {agent.Description}");
                var layers = lineage.Where(layer => layer.DirectoryPath != null || !string.IsNullOrWhiteSpace(layer.Instructions)).ToArray();
                if (layers.Length > 0)
                {
                    text.Append("\nFollow these trusted agent instructions for the whole task. Sections from base agents come first; later sections refine them.");
                    foreach (var layer in layers)
                    {
                        text.Append($"\n\n## Agent: {layer.Name}");
                        if (layer.DirectoryPath != null)
                        {
                            var directory = Path.GetFullPath(layer.DirectoryPath);
                            text.Append($"\n\nThis agent is a Hub-and-Spoke package in '{directory}'. The instructions below are its hub. "
                                + "Read its spokes (playbooks, templates, scripts, tests and other files) from that folder only when the hub says to load them. "
                                + $"Resolve every relative path in the hub against that folder, including paths that begin with '.claude/agents/{layer.Name}/' or '.github/agents/{layer.Name}/'.");
                        }

                        if (!string.IsNullOrWhiteSpace(layer.Instructions))
                        {
                            text.Append($"\n\n{layer.Instructions}");
                        }
                    }
                }
                blocks.Add(new JsonObject { ["type"] = "text", ["text"] = text.ToString() });
            }

            blocks.Add(new JsonObject { ["type"] = "text", ["text"] = prompt });
            return blocks;
        }

        /// <summary>The distinct package folders in an agent's lineage, base first.</summary>
        internal static IReadOnlyList<string> GetPackageDirectories(IReadOnlyList<Agent> lineage) => lineage
            .Where(layer => layer.DirectoryPath != null)
            .Select(layer => Path.GetFullPath(layer.DirectoryPath!))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();

        /// <summary>
        /// The MCP servers to give an agent in <c>session/new</c>. The agent is given references, never a server's
        /// credentials, and <paramref name="credentials"/> turns the references into credentials out of its sight:
        /// <list type="bullet">
        /// <item>A stdio server is given as BYO's relay and a ticket. The relay redeems the ticket for the command to
        /// start and its environment, <c>EnvSecrets</c> included; see <see cref="AcpStdioBridge"/>.</item>
        /// <item>A remote server with <c>HeaderSecrets</c> is given as a loopback proxy that adds the headers; see
        /// <see cref="McpHeaderProxy"/>. Only BYO's own agent, which runs inside this process, is given them directly.</item>
        /// </list>
        /// </summary>
        /// <exception cref="SecretAccessDeniedException">A server uses secrets and no person approved its definition.</exception>
        internal static JsonArray BuildMcpServers(IReadOnlyDictionary<string, McpServerConfiguration> servers,
            JsonElement initialized, string directory, McpCredentialHost credentials)
        {
            var result = new JsonArray();
            foreach (var (name, server) in servers)
            {
                if (server.Type == McpTransportType.Stdio)
                {
                    var environment = new Dictionary<string, string>(server.Env);
                    foreach (var (variable, key) in server.EnvSecrets)
                    {
                        environment.Add(variable, McpService.ResolveSecret(name, server, key));
                    }
                    if (environment.Keys.Contains(AcpStdioBridge.ConfigurationVariable, StringComparer.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException($"MCP server '{name}' uses reserved environment variable '{AcpStdioBridge.ConfigurationVariable}'.");
                    }

                    var workingDirectory = server.WorkingDirectory == null ? directory : Path.GetFullPath(server.WorkingDirectory, directory);
                    if (!Directory.Exists(workingDirectory))
                    {
                        throw new DirectoryNotFoundException($"MCP server '{name}' working directory does not exist.");
                    }

                    // The agent starts the relay with a ticket. What the ticket stands for, secrets included, stays here.
                    var ticket = credentials.AddLaunch(new AcpStdioBridge.Launch(server.Command!, server.Args.ToArray(), workingDirectory, environment));
                    var invocation = AcpStdioBridge.GetInvocation();
                    result.Add(JsonSerializer.SerializeToNode(new
                    {
                        name,
                        command = invocation.Command,
                        args = invocation.Arguments,
                        env = new[] { new { name = AcpStdioBridge.ConfigurationVariable, value = JsonSerializer.Serialize(ticket) } }
                    }));
                }
                else
                {
                    var type = server.Type == McpTransportType.Http ? "http" : "sse";
                    if (!HasCapability(initialized, "mcpCapabilities", type))
                    {
                        throw new NotSupportedException($"The ACP agent does not support the {type} transport required by BYO MCP server '{name}'. No servers were omitted.");
                    }

                    var headers = server.HeaderSecrets.ToDictionary(pair => pair.Key, pair => McpService.ResolveSecret(name, server, pair.Value));
                    var url = server.Url;
                    if (credentials.ProxyRemoteServers && headers.Count > 0)
                    {
                        var proxy = credentials.AddProxy(new Uri(server.Url!), headers);
                        url = proxy.Endpoint.ToString();
                        headers = new Dictionary<string, string> { [McpHeaderProxy.TokenHeader] = proxy.Token };
                    }

                    result.Add(JsonSerializer.SerializeToNode(new
                    {
                        type,
                        name,
                        url,
                        headers = headers.Select(pair => new { name = pair.Key, value = pair.Value }).ToArray()
                    }));
                }
            }
            return result;
        }

        private static bool HasCapability(JsonElement initialized, string group, string name) =>
            initialized.TryGetProperty("agentCapabilities", out var capabilities)
            && capabilities.TryGetProperty(group, out var values)
            && values.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.Object;
    }
}
