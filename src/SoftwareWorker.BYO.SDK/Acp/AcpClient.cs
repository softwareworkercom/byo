using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Acp
{
    internal sealed class AcpClient(
        ITransport transport,
        Action<string> writeText,
        Action<string> reportActivity,
        Func<JsonElement, CancellationToken, Task<string?>> selectPermission)
    {
        /// <summary>The longest tool call title shown on its progress line.</summary>
        private const int MaxToolTitleLength = 200;

        private readonly Dictionary<string, ToolCall> _toolCalls = new(StringComparer.Ordinal);
        private HashSet<string> _commands = new(StringComparer.OrdinalIgnoreCase);
        private StringBuilder? _commandAnswer;
        private int _nextId;
        private string? _sessionId;
        private bool _stopping;
        private bool _cancelSent;

        /// <summary>
        /// True when the agent is part of BYO. Its errors are BYO's own messages, complete as written, so they are
        /// reported without the protocol details and sign-in advice that an external agent's errors need.
        /// </summary>
        public bool IsBuiltInAgent { get; init; }

        /// <summary>
        /// Measures the run from the session's updates. When the run goes over the meter's budget, the client stops the
        /// agent the way it does when the run is cancelled; see <see cref="StopGracePeriod"/>.
        /// </summary>
        public AgentRunMeter? Meter { get; init; }

        /// <summary>
        /// How long an agent that was asked to stop has to end its turn before the client gives up on it. The run is
        /// stopped when it goes over the <see cref="Meter"/>'s budget, or when the caller cancels it once a session is
        /// open (Ctrl+C or the run's timeout): the client sends <c>session/cancel</c> once, declines the agent's
        /// permission requests, and keeps reading until the agent ends its turn, whose answer still carries its usage,
        /// rather than closing the connection on an agent that is still working.
        /// </summary>
        public TimeSpan StopGracePeriod { get; init; } = TimeSpan.FromSeconds(10);

        public async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancellationToken)
        {
            var id = new RequestId(++_nextId);
            try
            {
                await transport.SendMessageAsync(new JsonRpcRequest
                {
                    Id = id,
                    Method = method,
                    Params = JsonSerializer.SerializeToNode(parameters)
                }, cancellationToken);
                return await ReceiveResponseAsync(id, method, cancellationToken);
            }
            catch (ClientTransportClosedException exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new EndOfStreamException($"The ACP agent disconnected while waiting for {method}. Check the agent's installation and authentication.", exception);
            }
        }

        private async Task<JsonElement> ReceiveResponseAsync(RequestId id, string method, CancellationToken cancellationToken)
        {
            // Reads follow the caller's token until the agent is asked to stop, and the grace period from then on, so
            // that the answer ending the agent's turn can still arrive after the caller has cancelled.
            using var grace = new CancellationTokenSource();
            var reading = cancellationToken;
            var stoppedForBudget = false;
            while (true)
            {
                try
                {
                    if (!await transport.MessageReader.WaitToReadAsync(reading))
                    {
                        break;
                    }

                    while (transport.MessageReader.TryRead(out var message))
                    {
                        switch (message)
                        {
                            case JsonRpcError error when error.Id == id:
                                throw new InvalidOperationException(IsBuiltInAgent
                                    ? error.Error.Message
                                    : $"ACP {method} failed ({error.Error.Code}): {error.Error.Message}. If authentication is required, log in with the agent CLI first or supply --auth.");
                            case JsonRpcResponse response when response.Id == id:
                                return JsonSerializer.SerializeToElement(response.Result);
                            case JsonRpcNotification notification when notification.Method == "session/update":
                                HandleUpdate(JsonSerializer.SerializeToElement(notification.Params));
                                if (!_stopping && Meter?.OverBudget is { } overBudget && _sessionId != null)
                                {
                                    stoppedForBudget = true;
                                    await StopAsync($"Stopping the agent: {overBudget}.", grace);
                                    reading = grace.Token;
                                }
                                break;
                            case JsonRpcRequest request:
                                await HandleRequestAsync(request, _stopping ? grace.Token : cancellationToken);
                                break;
                            case JsonRpcResponse or JsonRpcError:
                                throw new InvalidDataException("The ACP agent returned an unexpected response ID.");
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !_stopping && _sessionId != null)
                {
                    // Ctrl+C or the run's timeout. Closing the connection now would cut the agent off mid-turn, losing
                    // its usage and leaving it to report its own cancellation as an error.
                    await StopAsync("Stopping the agent: the run was cancelled or timed out.", grace);
                    reading = grace.Token;
                }
                catch (OperationCanceledException) when (_stopping && grace.IsCancellationRequested)
                {
                    if (!stoppedForBudget)
                    {
                        throw new OperationCanceledException("The agent did not end its turn after it was asked to stop, so its connection was closed.", cancellationToken);
                    }

                    throw new AgentBudgetExceededException($"BYO stopped the agent: {Meter!.OverBudget}. The agent did not end its turn within {StopGracePeriod.TotalSeconds:0} seconds, so its connection was closed.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new EndOfStreamException($"The ACP agent disconnected while waiting for {method}. Check the agent's installation and authentication.");
        }

        /// <summary>
        /// Asks the agent to end its turn: sends <c>session/cancel</c> and starts the <see cref="StopGracePeriod"/>.
        /// Failing to send it only shortens the wait, which then ends when the agent disconnects.
        /// </summary>
        private async Task StopAsync(string reason, CancellationTokenSource grace)
        {
            _stopping = true;
            reportActivity(reason);
            grace.CancelAfter(StopGracePeriod);
            try
            {
                await CancelAsync(grace.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException)
            {
                reportActivity("The agent could not be asked to stop; waiting for it to disconnect.");
            }
        }

        public void SetSession(string sessionId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
            _sessionId = sessionId;
        }

        /// <summary>Whether the agent's latest <c>available_commands_update</c> offers the slash command <paramref name="name"/> (without its <c>/</c>).</summary>
        public bool OffersCommand(string name) => _commands.Contains(name);

        /// <summary>
        /// Sends the slash command <paramref name="name"/> as a prompt in the open session and returns the text the agent
        /// answers with. The answer is not written out, and nothing the agent sends for it reaches the
        /// <see cref="Meter"/>: it is BYO asking the agent, not the agent working. Permission requests are refused.
        /// </summary>
        public async Task<string> AskCommandAsync(string name, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            var sessionId = _sessionId ?? throw new InvalidOperationException("No ACP session is open.");
            _commandAnswer = new StringBuilder();
            try
            {
                await RequestAsync("session/prompt", new { sessionId, prompt = new[] { new { type = "text", text = "/" + name } } }, cancellationToken);
                return _commandAnswer.ToString();
            }
            finally
            {
                _commandAnswer = null;
            }
        }

        /// <summary>Sends <c>session/cancel</c> for the open session, at most once; without a session it sends nothing.</summary>
        public async Task CancelAsync(CancellationToken cancellationToken)
        {
            if (_sessionId == null || _cancelSent)
            {
                return;
            }

            await transport.SendMessageAsync(new JsonRpcNotification
            {
                Method = "session/cancel",
                Params = JsonSerializer.SerializeToNode(new { sessionId = _sessionId })
            }, cancellationToken);
            _cancelSent = true;
        }

        private void HandleUpdate(JsonElement parameters)
        {
            if (_sessionId != null && parameters.GetProperty("sessionId").GetString() != _sessionId)
            {
                throw new InvalidDataException("The ACP agent sent an update for a different session.");
            }

            var update = parameters.GetProperty("update");
            var kind = update.GetProperty("sessionUpdate").GetString();
            if (kind == "available_commands_update")
            {
                ReadCommands(update);
                return;
            }

            if (_commandAnswer != null)
            {
                // BYO asked a slash command: its answer is for BYO alone.
                if (kind == "agent_message_chunk" && update.TryGetProperty("content", out var answer)
                    && GetString(answer, "type") == "text" && GetString(answer, "text") is { } text)
                {
                    _commandAnswer.Append(text);
                }
                return;
            }

            Meter?.Observe(update);
            switch (kind)
            {
                case "agent_message_chunk":
                    var content = update.GetProperty("content");
                    if (content.GetProperty("type").GetString() == "text")
                    {
                        writeText(content.GetProperty("text").GetString()!);
                    }
                    break;
                case "tool_call":
                case "tool_call_update":
                    ReportToolCall(update);
                    break;
            }
        }

        /// <summary>Keeps the names of the slash commands the agent offers; each update replaces the whole list.</summary>
        private void ReadCommands(JsonElement update)
        {
            var commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (update.TryGetProperty("availableCommands", out var available) && available.ValueKind == JsonValueKind.Array)
            {
                foreach (var command in available.EnumerateArray())
                {
                    if (command.ValueKind == JsonValueKind.Object && GetString(command, "name") is { Length: > 0 } name)
                    {
                        commands.Add(name);
                    }
                }
            }

            _commands = commands;
        }

        /// <summary>
        /// Reports a tool call on one line once its input is known, and again if it fails, instead of every update the
        /// agent sends about it. Agents that stream a call's input announce the call with an empty <c>rawInput</c> and
        /// fill it in later, as Claude Code's adapter does, so such a call is shown when its input arrives, or at the
        /// latest when it starts running or ends.
        /// </summary>
        private void ReportToolCall(JsonElement update)
        {
            if (GetString(update, "toolCallId") is not { } id)
            {
                return;
            }

            if (!_toolCalls.TryGetValue(id, out var call))
            {
                call = new ToolCall(id);
                _toolCalls[id] = call;
            }

            if (GetString(update, "title") is { } title && !string.IsNullOrWhiteSpace(title))
            {
                call.Title = title;
            }

            call.Kind = GetString(update, "kind") ?? call.Kind;
            var status = GetString(update, "status");
            if (status == "failed")
            {
                if (!call.Failed)
                {
                    call.Failed = call.Shown = true;
                    reportActivity($"Tool failed: {call.Describe(MaxToolTitleLength)}");
                }
                return;
            }

            var hasInput = update.TryGetProperty("rawInput", out var input)
                ? HasValue(input)
                : update.GetProperty("sessionUpdate").GetString() == "tool_call";
            if (!call.Shown && (hasInput || status is "in_progress" or "completed"))
            {
                call.Shown = true;
                reportActivity($"Tool: {call.Describe(MaxToolTitleLength)}");
            }
        }

        private static bool HasValue(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Object => value.EnumerateObject().Any(),
            JsonValueKind.Array => value.GetArrayLength() > 0,
            JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()),
            JsonValueKind.Null or JsonValueKind.Undefined => false,
            _ => true
        };

        private static string? GetString(JsonElement element, string property) =>
            element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        /// <summary>What the client has shown of one tool call.</summary>
        private sealed class ToolCall(string id)
        {
            public string? Title { get; set; }
            public string? Kind { get; set; }
            public bool Shown { get; set; }
            public bool Failed { get; set; }

            /// <summary>The call's title on one line, at most <paramref name="maxLength"/> characters, else its kind or ID.</summary>
            public string Describe(int maxLength)
            {
                var text = string.Join(' ', (Title ?? Kind ?? id).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                return text.Length <= maxLength ? text : $"{text[..(maxLength - 3)]}...";
            }
        }

        private async Task HandleRequestAsync(JsonRpcRequest request, CancellationToken cancellationToken)
        {
            if (request.Method != "session/request_permission")
            {
                await transport.SendMessageAsync(new JsonRpcError
                {
                    Id = request.Id,
                    Error = new JsonRpcErrorDetail { Code = -32601, Message = $"Client method '{request.Method}' is not supported." }
                }, cancellationToken);
                return;
            }

            var parameters = JsonSerializer.SerializeToElement(request.Params);
            if (_sessionId == null || parameters.GetProperty("sessionId").GetString() != _sessionId)
            {
                await transport.SendMessageAsync(new JsonRpcError
                {
                    Id = request.Id,
                    Error = new JsonRpcErrorDetail { Code = -32602, Message = "Unknown ACP session." }
                }, cancellationToken);
                return;
            }

            if (_stopping || _commandAnswer != null)
            {
                // The run is being stopped, or BYO is asking a slash command, so nothing more is allowed and nobody is asked.
                await SendPermissionResponseAsync(request.Id, null, cancellationToken);
                return;
            }

            try
            {
                var optionId = await selectPermission(parameters, cancellationToken);
                if (optionId != null && !parameters.GetProperty("options").EnumerateArray()
                    .Any(option => option.GetProperty("optionId").GetString() == optionId))
                {
                    throw new InvalidDataException("The selected permission option was not offered by the ACP agent.");
                }

                await SendPermissionResponseAsync(request.Id, optionId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await SendPermissionResponseAsync(request.Id, null, timeout.Token);
                throw;
            }
        }

        private Task SendPermissionResponseAsync(RequestId id, string? optionId, CancellationToken cancellationToken)
        {
            JsonNode outcome = optionId == null
                ? new JsonObject { ["outcome"] = "cancelled" }
                : new JsonObject { ["outcome"] = "selected", ["optionId"] = optionId };
            return transport.SendMessageAsync(new JsonRpcResponse
            {
                Id = id,
                Result = new JsonObject { ["outcome"] = outcome }
            }, cancellationToken);
        }
    }
}
