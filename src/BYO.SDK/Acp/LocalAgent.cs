using ModelContextProtocol.Protocol;
using SoftwareWorker.BYO.SDK.Constants;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// BYO's own ACP agent, which answers prompts with a model that runs inside the BYO process, on an
    /// <see cref="ILocalModelEngine"/>. It speaks ACP v1 over the transport it is given: it offers the engine's models
    /// as the session's model option, gives the model file tools for the session's folders, a tool that runs BYO
    /// commands (<see cref="LocalByoTool"/>) and the tools of the session's MCP servers, and asks the client for
    /// permission before a tool changes anything or runs a command. Nothing leaves the machine except what MCP servers
    /// and BYO commands send.
    /// </summary>
    internal sealed class LocalAgent
    {
        /// <summary>The AI tool ID that selects this agent in the tool catalog.</summary>
        public const string ToolId = "local";

        /// <summary>How many times one prompt may return to the model with tool results before the turn is stopped.</summary>
        internal const int MaximumRounds = 50;

        /// <summary>The context window, in tokens, tool results are sized for when the engine does not give the model's.</summary>
        private const int AssumedContextLength = 8192;
        private const int MinimumResultCharacters = 4000;

        private const string ModelConfigId = "model";
        private const string AllowOptionId = "allow-once";
        private const string RejectOptionId = "reject-once";

        private readonly ITransport _transport;
        private readonly ILocalModelEngine _engine;
        private readonly string? _defaultModel;
        private readonly HttpClient _mcpHttp = new(new SocketsHttpHandler { UseCookies = false });
        private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<RequestId, TaskCompletionSource<JsonElement>> _pending = new();
        private long _nextRequestId;

        /// <param name="defaultModel">The model to use when the client selects none, or null for the most recently downloaded one.</param>
        public LocalAgent(ITransport transport, ILocalModelEngine engine, string? defaultModel = null)
        {
            _transport = transport;
            _engine = engine;
            _defaultModel = defaultModel;
        }

        /// <summary>
        /// Serves the client until it disconnects or <paramref name="cancellationToken"/> is cancelled, then stops any
        /// running prompt, frees the models the sessions loaded and closes the MCP servers they started.
        /// </summary>
        public async Task RunAsync(CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var message in _transport.MessageReader.ReadAllAsync(cancellationToken))
                {
                    switch (message)
                    {
                        case JsonRpcRequest { Method: "session/prompt" } request:
                            await StartPromptAsync(request, cancellationToken);
                            break;
                        case JsonRpcRequest request:
                            await AnswerAsync(request, () => HandleAsync(request, cancellationToken), cancellationToken);
                            break;
                        case JsonRpcNotification { Method: "session/cancel" } notification:
                            if (GetString(JsonSerializer.SerializeToElement(notification.Params), "sessionId") is { } sessionId
                                && _sessions.TryGetValue(sessionId, out var cancelled))
                            {
                                cancelled.Turn?.Cancel();
                            }
                            break;
                        case JsonRpcResponse response:
                            if (_pending.TryRemove(response.Id, out var answered))
                            {
                                answered.TrySetResult(JsonSerializer.SerializeToElement(response.Result));
                            }
                            break;
                        case JsonRpcError error:
                            if (_pending.TryRemove(error.Id, out var failed))
                            {
                                failed.TrySetException(new InvalidOperationException(error.Error.Message));
                            }
                            break;
                    }
                }
            }
            finally
            {
                foreach (var session in _sessions.Values)
                {
                    session.Turn?.Cancel();
                }

                foreach (var session in _sessions.Values)
                {
                    try
                    {
                        await session.TurnTask;
                    }
                    catch (Exception)
                    {
                        // The turn ended because the connection did, so there is no one left to tell how it ended.
                    }

                    await session.DisposeAsync();
                }

                _mcpHttp.Dispose();
            }
        }

        private Task<JsonNode> HandleAsync(JsonRpcRequest request, CancellationToken cancellationToken)
        {
            var parameters = JsonSerializer.SerializeToElement(request.Params);
            return request.Method switch
            {
                "initialize" => Task.FromResult(Initialize()),
                "session/new" => NewSessionAsync(parameters, cancellationToken),
                "session/set_config_option" => Task.FromResult(SetConfigOption(parameters)),
                _ => throw new NotSupportedException($"Agent method '{request.Method}' is not supported.")
            };
        }

        /// <summary>Sends the handler's result, or the reason it failed as a JSON-RPC error the client can show.</summary>
        private async Task AnswerAsync(JsonRpcRequest request, Func<Task<JsonNode>> handle, CancellationToken cancellationToken)
        {
            JsonRpcMessage reply;
            try
            {
                reply = new JsonRpcResponse { Id = request.Id, Result = await handle() };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var code = exception switch { ArgumentException => -32602, NotSupportedException => -32601, _ => -32603 };
                reply = new JsonRpcError { Id = request.Id, Error = new JsonRpcErrorDetail { Code = code, Message = exception.Message } };
            }

            await _transport.SendMessageAsync(reply, cancellationToken);
        }

        private static JsonNode Initialize() => new JsonObject
        {
            ["protocolVersion"] = 1,
            ["agentCapabilities"] = new JsonObject
            {
                ["loadSession"] = false,
                ["promptCapabilities"] = new JsonObject { ["image"] = false, ["audio"] = false, ["embeddedContext"] = true },
                ["mcpCapabilities"] = new JsonObject { ["http"] = true, ["sse"] = true },
                ["sessionCapabilities"] = new JsonObject { ["additionalDirectories"] = new JsonObject() }
            },
            ["agentInfo"] = new JsonObject
            {
                ["name"] = "byo-local",
                ["title"] = "BYO local agent",
                ["version"] = typeof(LocalAgent).Assembly.GetName().Version?.ToString() ?? "0.0.0"
            },
            ["authMethods"] = new JsonArray()
        };

        private async Task<JsonNode> NewSessionAsync(JsonElement parameters, CancellationToken cancellationToken)
        {
            var cwd = GetString(parameters, "cwd");
            if (cwd == null || !Path.IsPathFullyQualified(cwd) || !Directory.Exists(cwd))
            {
                throw new ArgumentException($"The session working directory '{cwd}' must be an existing absolute path.");
            }

            cwd = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd));
            var additionalDirectories = GetItems(parameters, "additionalDirectories")
                .Select(directory => directory.ValueKind == JsonValueKind.String ? directory.GetString()! : string.Empty)
                .Select(directory => Path.IsPathFullyQualified(directory)
                    ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))
                    : throw new ArgumentException($"The additional directory '{directory}' must be an absolute path."))
                .ToArray();

            var models = await _engine.ListModelsAsync(cancellationToken);
            if (models.Count == 0)
            {
                throw new InvalidOperationException("The local model catalog offers no model that supports tools, which BYO agents need.");
            }

            Session? session = null;
            // Read when a tool runs: the limit follows the model the session ends up using.
            int ResultLimit() => session?.ResultLimit ?? MinimumResultCharacters;
            var tools = new List<LocalAgentTool>(LocalFileTools.Create(cwd, additionalDirectories, ResultLimit)) { LocalByoTool.Create(cwd, ResultLimit) };
            var servers = GetItems(parameters, "mcpServers").Any() ? parameters.GetProperty("mcpServers") : default;
            var mcp = servers.ValueKind == JsonValueKind.Array
                ? await LocalMcpTools.ConnectAsync(servers, cwd, _mcpHttp, tools.Select(tool => tool.Name), ResultLimit, cancellationToken)
                : null;
            if (mcp != null)
            {
                tools.AddRange(mcp.Tools);
            }

            session = new Session($"byo-local-{Guid.NewGuid():N}", BuildSystemPrompt(cwd, additionalDirectories, mcp != null),
                models, SelectDefaultModel(models), tools, mcp);
            _sessions.Add(session.Id, session);
            return new JsonObject { ["sessionId"] = session.Id, ["configOptions"] = session.ConfigOptions() };
        }

        private JsonNode SetConfigOption(JsonElement parameters)
        {
            var session = FindSession(parameters);
            var configId = GetString(parameters, "configId");
            if (configId != ModelConfigId)
            {
                throw new ArgumentException($"Unknown session option '{configId}'. The only option is '{ModelConfigId}'.");
            }

            var value = GetString(parameters, "value");
            var model = session.Models.FirstOrDefault(item => item.Id == value)
                ?? throw new ArgumentException($"There is no local model '{value}'. Models: {string.Join(", ", session.Models.Select(item => item.Id))}.");
            if (session.Chat != null && model.Id != session.Model)
            {
                // The conversation lives in the loaded model, so it cannot follow the session to another one.
                throw new ArgumentException($"The session already runs on model '{session.Model}'. Choose the model before the first prompt.");
            }

            session.Model = model.Id;
            return new JsonObject { ["configOptions"] = session.ConfigOptions() };
        }

        /// <summary>The configured default, else the model downloaded last, else the first one offered.</summary>
        private string SelectDefaultModel(IReadOnlyList<LocalModel> models)
        {
            if (_defaultModel is { } configured)
            {
                return models.FirstOrDefault(model => model.Id.Equals(configured, StringComparison.OrdinalIgnoreCase))?.Id
                    ?? throw new InvalidOperationException($"Model '{configured}' from setting '{SystemConstants.SYSTEM_LocalModel}' is not a local model that supports tools. 'byo agents model list --harness {ToolId}' lists them.");
            }

            return (models.Where(model => model.IsDownloaded).OrderByDescending(model => model.DownloadedAt).FirstOrDefault() ?? models[0]).Id;
        }

        private static string BuildSystemPrompt(string cwd, IReadOnlyList<string> additionalDirectories, bool hasMcpServers)
        {
            var prompt = new StringBuilder("You are an AI agent that BYO CLI runs on a local model. Do what the user asks, following any agent instructions the request starts with.");
            prompt.Append($"\n\nWorking directory: {cwd}");
            if (additionalDirectories.Count > 0)
            {
                prompt.Append($"\nOther folders you can read: {string.Join(", ", additionalDirectories)}");
            }

            prompt.Append("\n\nUse your tools instead of guessing. read_file and list_directory read files in those folders, and write_file creates or replaces a file in the working directory. Relative paths start at the working directory.");
            prompt.Append(" byo runs a BYO CLI command in the working directory: when the request or your instructions say to run `byo <command>`, call byo with <command> and use what it prints. Never write a command's output yourself.");
            if (hasMcpServers)
            {
                prompt.Append(" Tools named <server>__<tool> come from MCP servers.");
            }

            prompt.Append(" Call a tool only when the request needs it. When one call depends on what another returns, make the first call and wait for its result. If a tool fails or is not allowed, do not repeat the same call: work without it or say what you could not do. When you have what you need, reply with the result.");
            return prompt.ToString();
        }

        /// <summary>
        /// Validates a prompt and starts its turn beside the read loop, which keeps taking <c>session/cancel</c> and
        /// the answers to this agent's permission requests while the turn runs.
        /// </summary>
        private async Task StartPromptAsync(JsonRpcRequest request, CancellationToken cancellationToken)
        {
            Session session;
            string prompt;
            try
            {
                var parameters = JsonSerializer.SerializeToElement(request.Params);
                session = FindSession(parameters);
                if (session.IsBusy)
                {
                    throw new InvalidOperationException("The session is still working on its previous prompt.");
                }

                prompt = ReadPrompt(parameters);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                await AnswerAsync(request, () => Task.FromException<JsonNode>(exception), cancellationToken);
                return;
            }

            // The previous turn has ended, though its task may still be sending the answer.
            await Task.WhenAny(session.TurnTask);
            session.Turn?.Dispose();
            var turn = session.Turn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            session.IsBusy = true;
            session.TurnTask = Task.Run(() => AnswerAsync(request, async () =>
            {
                var usage = new PromptUsage();
                try
                {
                    return usage.AddTo(new JsonObject { ["stopReason"] = await RunTurnAsync(session, prompt, usage, turn.Token) });
                }
                catch (OperationCanceledException) when (turn.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    // What the turn used before it was stopped still counts.
                    return usage.AddTo(new JsonObject { ["stopReason"] = "cancelled" });
                }
                finally
                {
                    // Cleared before the answer is sent, so the client can prompt again as soon as it has the answer.
                    session.IsBusy = false;
                }
            }, cancellationToken), CancellationToken.None);
        }

        /// <summary>
        /// One prompt turn: the model answers, and while it asks for tools they are run and their results returned to it.
        /// Each time the model is asked, the turn it starts is reported first, so a client that limits turns can cancel
        /// one too many as soon as it begins.
        /// </summary>
        /// <param name="usage">Collects the tokens the model reports, for the prompt's answer.</param>
        /// <returns>The ACP stop reason.</returns>
        private async Task<string> RunTurnAsync(Session session, string prompt, PromptUsage usage, CancellationToken cancellationToken)
        {
            if (session.Chat == null)
            {
                var model = session.Models.First(item => item.Id == session.Model);
                if (!model.IsDownloaded)
                {
                    throw new InvalidOperationException($"Model '{model.Id}' is not downloaded. Download it with 'byo agents model download --model {model.Id}'.");
                }

                // About a quarter of the context window per tool result, at four characters a token, so that a few
                // results do not crowd the request itself out of a small model's window.
                session.ContextLength = model.ContextLength ?? AssumedContextLength;
                session.ResultLimit = (int)Math.Clamp(session.ContextLength, MinimumResultCharacters, LocalFileTools.MaximumCharacters);
                session.Chat = await _engine.StartChatAsync(model.Id, session.SystemPrompt,
                    session.Tools.Select(tool => new LocalToolDefinition(tool.Name, tool.Description, tool.Schema)).ToArray(), cancellationToken);
            }

            string? userMessage = prompt;
            IReadOnlyList<LocalToolResult> toolResults = [];
            for (var round = 0; round < MaximumRounds; round++)
            {
                session.TurnCount++;
                await SendUsageAsync(session, cancellationToken);
                var text = new StringBuilder();
                var reasoning = new StringBuilder();
                var calls = new List<LocalChatUpdate.ToolCall>();
                var reason = LocalFinishReason.Stop;
                await foreach (var update in session.Chat.SendAsync(userMessage, toolResults, cancellationToken))
                {
                    switch (update)
                    {
                        case LocalChatUpdate.Text { Value.Length: > 0 } answer:
                            text.Append(answer.Value);
                            await SendTextAsync(session, "agent_message_chunk", answer.Value, cancellationToken);
                            break;
                        case LocalChatUpdate.Reasoning { Value.Length: > 0 } thought:
                            reasoning.Append(thought.Value);
                            await SendTextAsync(session, "agent_thought_chunk", thought.Value, cancellationToken);
                            break;
                        case LocalChatUpdate.ToolCall call:
                            calls.Add(call);
                            break;
                        case LocalChatUpdate.Finished finished:
                            reason = finished.Reason;
                            if (finished.Usage is { } tokens)
                            {
                                usage.Add(tokens);
                                // The request and the reply are both in the conversation now.
                                session.ContextUsed = tokens.InputTokens + tokens.OutputTokens;
                            }
                            break;
                    }
                }

                if (calls.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(text.ToString()) && reasoning.ToString().Trim() is { Length: > 0 } unlabelled)
                    {
                        // Some models answer without marking where their reasoning ends, and the engine then labels
                        // the whole reply as reasoning. With nothing else said, that reply is the answer.
                        await SendTextAsync(session, "agent_message_chunk", unlabelled, cancellationToken);
                    }

                    return reason == LocalFinishReason.Length ? "max_tokens" : "end_turn";
                }

                if (text.ToString().TrimEnd(' ', '\t') is { Length: > 0 } said && said[^1] != '\n')
                {
                    // Keeps what the model says before a tool call apart from what it says after it.
                    await SendTextAsync(session, "agent_message_chunk", "\n", cancellationToken);
                }

                var results = new List<LocalToolResult>();
                foreach (var call in calls)
                {
                    // A model can ask for several tools at once, before it has any of their results. Reading that way
                    // is harmless. Changing something is not: the model would be writing what it guessed the earlier
                    // calls would return. So a change is carried out only when it is the first call of its round.
                    var isChange = session.Tools.FirstOrDefault(tool => tool.Name == call.Name) is { RequiresPermission: true };
                    results.Add(new LocalToolResult(call.CallId, isChange && results.Count > 0
                        ? "Not run. This was requested together with other tool calls, before their results were known. Look at those results, then request it again by itself."
                        : await CallToolAsync(session, call, cancellationToken)));
                }

                userMessage = null;
                toolResults = results;
            }

            return "max_turn_requests";
        }

        /// <summary>
        /// Runs one tool call and reports it to the client, asking for permission first when the tool needs it. A
        /// refused or failed call is not an error of the turn: the model is told, so it can carry on without it.
        /// </summary>
        /// <returns>The text given back to the model.</returns>
        private async Task<string> CallToolAsync(Session session, LocalChatUpdate.ToolCall call, CancellationToken cancellationToken)
        {
            var toolCallId = $"call-{++session.ToolCallCount}";
            JsonObject? arguments = null;
            try
            {
                arguments = (string.IsNullOrWhiteSpace(call.Arguments) ? new JsonObject() : JsonNode.Parse(call.Arguments)) as JsonObject;
            }
            catch (JsonException)
            {
            }

            var tool = session.Tools.FirstOrDefault(item => item.Name == call.Name);
            var title = tool != null && arguments != null ? tool.Describe(arguments) : call.Name;
            await SendUpdateAsync(session, new JsonObject
            {
                ["sessionUpdate"] = "tool_call",
                ["toolCallId"] = toolCallId,
                ["title"] = title,
                ["kind"] = tool?.Kind ?? "other",
                ["status"] = tool is { RequiresPermission: false } ? "in_progress" : "pending",
                ["rawInput"] = arguments?.DeepClone() ?? JsonValue.Create(call.Arguments)
            }, cancellationToken);

            string? failure = null;
            var result = string.Empty;
            if (tool == null)
            {
                failure = $"There is no tool named '{call.Name}'. The tools are: {string.Join(", ", session.Tools.Select(item => item.Name))}.";
            }
            else if (arguments == null)
            {
                failure = "The arguments must be a JSON object.";
            }
            else if (tool.RequiresPermission && !await RequestPermissionAsync(session, toolCallId, title, tool.Kind, arguments, cancellationToken))
            {
                failure = "The user did not allow this operation.";
            }
            else
            {
                if (tool.RequiresPermission)
                {
                    await SendToolStatusAsync(session, toolCallId, "in_progress", null, cancellationToken);
                }

                try
                {
                    result = await tool.InvokeAsync(arguments, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    failure = exception.Message;
                }
            }

            // The result itself stays between the tool and the model; the client is told how the call ended.
            await SendToolStatusAsync(session, toolCallId, failure == null ? "completed" : "failed", failure, cancellationToken);
            return failure == null ? result : $"Error: {failure}";
        }

        private async Task<bool> RequestPermissionAsync(Session session, string toolCallId, string title, string kind, JsonObject arguments,
            CancellationToken cancellationToken)
        {
            var id = new RequestId(Interlocked.Increment(ref _nextRequestId));
            var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = answer;
            try
            {
                await _transport.SendMessageAsync(new JsonRpcRequest
                {
                    Id = id,
                    Method = "session/request_permission",
                    Params = new JsonObject
                    {
                        ["sessionId"] = session.Id,
                        ["toolCall"] = new JsonObject
                        {
                            ["toolCallId"] = toolCallId,
                            ["title"] = title,
                            ["kind"] = kind,
                            ["status"] = "pending",
                            ["rawInput"] = arguments.DeepClone()
                        },
                        ["options"] = new JsonArray(
                            new JsonObject { ["optionId"] = AllowOptionId, ["name"] = "Allow", ["kind"] = "allow_once" },
                            new JsonObject { ["optionId"] = RejectOptionId, ["name"] = "Reject", ["kind"] = "reject_once" })
                    }
                }, cancellationToken);
                var response = await answer.Task.WaitAsync(cancellationToken);
                return response.ValueKind == JsonValueKind.Object && response.TryGetProperty("outcome", out var outcome)
                    && GetString(outcome, "outcome") == "selected" && GetString(outcome, "optionId") == AllowOptionId;
            }
            catch (InvalidOperationException)
            {
                // The client answered with an error instead of a choice, which allows nothing.
                return false;
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        /// <summary>
        /// Reports the session's usage: the tokens in its conversation, the model's context window, a cost of nothing
        /// (the model runs on this machine), and, under <see cref="AgentRunMeter.TurnsMetaKey"/>, the turns it has begun.
        /// </summary>
        private Task SendUsageAsync(Session session, CancellationToken cancellationToken) =>
            SendUpdateAsync(session, new JsonObject
            {
                ["sessionUpdate"] = "usage_update",
                ["used"] = session.ContextUsed,
                ["size"] = session.ContextLength,
                ["cost"] = new JsonObject { ["amount"] = 0, ["currency"] = AgentCost.Usd },
                ["_meta"] = new JsonObject { [AgentRunMeter.TurnsMetaKey] = session.TurnCount }
            }, cancellationToken);

        private Task SendTextAsync(Session session, string kind, string text, CancellationToken cancellationToken) =>
            SendUpdateAsync(session, new JsonObject
            {
                ["sessionUpdate"] = kind,
                ["content"] = new JsonObject { ["type"] = "text", ["text"] = text }
            }, cancellationToken);

        private Task SendToolStatusAsync(Session session, string toolCallId, string status, string? failure, CancellationToken cancellationToken)
        {
            var update = new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = toolCallId, ["status"] = status };
            if (failure != null)
            {
                update["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "content",
                    ["content"] = new JsonObject { ["type"] = "text", ["text"] = failure }
                });
            }

            return SendUpdateAsync(session, update, cancellationToken);
        }

        private Task SendUpdateAsync(Session session, JsonObject update, CancellationToken cancellationToken) =>
            _transport.SendMessageAsync(new JsonRpcNotification
            {
                Method = "session/update",
                Params = new JsonObject { ["sessionId"] = session.Id, ["update"] = update }
            }, cancellationToken);

        private Session FindSession(JsonElement parameters) =>
            GetString(parameters, "sessionId") is { } id && _sessions.TryGetValue(id, out var session)
                ? session
                : throw new ArgumentException("Unknown ACP session.");

        /// <summary>The prompt's content blocks as one user message: text, links to resources, and embedded text resources.</summary>
        private static string ReadPrompt(JsonElement parameters)
        {
            var parts = new List<string>();
            foreach (var block in GetItems(parameters, "prompt"))
            {
                switch (GetString(block, "type"))
                {
                    case "text":
                        parts.Add(GetString(block, "text") ?? string.Empty);
                        break;
                    case "resource_link":
                        parts.Add($"[{GetString(block, "name") ?? GetString(block, "uri")}]({GetString(block, "uri")})");
                        break;
                    case "resource" when block.TryGetProperty("resource", out var resource) && GetString(resource, "text") is { } embedded:
                        parts.Add($"Content of {GetString(resource, "uri")}:\n{embedded}");
                        break;
                    case var type:
                        throw new ArgumentException($"Prompt content of type '{type}' is not supported. Send text.");
                }
            }

            var prompt = string.Join("\n\n", parts.Where(part => part.Length > 0));
            return prompt.Length > 0 ? prompt : throw new ArgumentException("The prompt is empty.");
        }

        private static string? GetString(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static IEnumerable<JsonElement> GetItems(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray()
                : [];

        /// <summary>The tokens one prompt's turn used, summed over every time it asked the model.</summary>
        private sealed class PromptUsage
        {
            private long _input;
            private long _output;
            private bool _reported;

            public void Add(LocalTokenUsage tokens)
            {
                _input += tokens.InputTokens;
                _output += tokens.OutputTokens;
                _reported = true;
            }

            /// <summary>Adds the ACP <c>usage</c> to a prompt's answer, unless the engine counted nothing.</summary>
            public JsonObject AddTo(JsonObject answer)
            {
                if (_reported)
                {
                    answer["usage"] = new JsonObject
                    {
                        ["totalTokens"] = _input + _output,
                        ["inputTokens"] = _input,
                        ["outputTokens"] = _output
                    };
                }

                return answer;
            }
        }

        /// <summary>One ACP session: its tools, the model the client selected for it, and its conversation with that model.</summary>
        private sealed class Session(string id, string systemPrompt, IReadOnlyList<LocalModel> models, string model,
            IReadOnlyList<LocalAgentTool> tools, LocalMcpTools? mcp) : IAsyncDisposable
        {
            private volatile bool _isBusy;

            public string Id { get; } = id;

            public string SystemPrompt { get; } = systemPrompt;

            public IReadOnlyList<LocalModel> Models { get; } = models;

            public string Model { get; set; } = model;

            public IReadOnlyList<LocalAgentTool> Tools { get; } = tools;

            /// <summary>The conversation with the loaded model, opened by the first prompt.</summary>
            public ILocalChat? Chat { get; set; }

            /// <summary>The most text one tool result gives the model, sized for the model's context window.</summary>
            public int ResultLimit { get; set; } = MinimumResultCharacters;

            /// <summary>Cancels the running turn; replaced when the next prompt starts.</summary>
            public CancellationTokenSource? Turn { get; set; }

            /// <summary>The latest turn, through to its answer being sent.</summary>
            public Task TurnTask { get; set; } = Task.CompletedTask;

            /// <summary>True while a turn is working on a prompt. A session takes one prompt at a time.</summary>
            public bool IsBusy
            {
                get => _isBusy;
                set => _isBusy = value;
            }

            public int ToolCallCount { get; set; }

            /// <summary>How many times the session has asked the model, over all its prompts.</summary>
            public int TurnCount { get; set; }

            /// <summary>The model's context window in tokens, known once the first prompt loads the model.</summary>
            public long ContextLength { get; set; }

            /// <summary>The tokens in the conversation as of the model's last reply.</summary>
            public long ContextUsed { get; set; }

            public JsonArray ConfigOptions() =>
            [
                new JsonObject
                {
                    ["id"] = ModelConfigId,
                    ["name"] = "Model",
                    ["category"] = "model",
                    ["type"] = "select",
                    ["currentValue"] = Model,
                    ["options"] = new JsonArray(Models.Select(item =>
                    {
                        var option = new JsonObject { ["value"] = item.Id, ["name"] = item.Id };
                        if (item.Description != null)
                        {
                            option["description"] = item.Description;
                        }

                        return (JsonNode?)option;
                    }).ToArray())
                }
            ];

            public async ValueTask DisposeAsync()
            {
                Turn?.Dispose();
                if (Chat != null)
                {
                    await Chat.DisposeAsync();
                }

                if (mcp != null)
                {
                    await mcp.DisposeAsync();
                }
            }
        }
    }
}
