using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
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
        private int _nextId;
        private string? _sessionId;
        private bool _stopping;

        /// <summary>
        /// True when the agent is part of BYO. Its errors are BYO's own messages, complete as written, so they are
        /// reported without the protocol details and sign-in advice that an external agent's errors need.
        /// </summary>
        public bool IsBuiltInAgent { get; init; }

        /// <summary>
        /// Measures the run from the session's updates. When the run goes over the meter's budget, the client sends
        /// <c>session/cancel</c> once, declines the agent's permission requests, and keeps waiting for the agent to end
        /// its turn, whose answer still carries its usage, for <see cref="StopGracePeriod"/> at most.
        /// </summary>
        public AgentRunMeter? Meter { get; init; }

        /// <summary>How long an agent stopped for its budget has to end its turn before the client gives up on it.</summary>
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
            // Cancelled on its own when the agent does not end its turn in time after a budget stop.
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                await foreach (var message in transport.MessageReader.ReadAllAsync(reading.Token))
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
                                _stopping = true;
                                reportActivity($"Stopping the agent: {overBudget}.");
                                await CancelAsync(cancellationToken);
                                reading.CancelAfter(StopGracePeriod);
                            }
                            break;
                        case JsonRpcRequest request:
                            await HandleRequestAsync(request, cancellationToken);
                            break;
                        case JsonRpcResponse or JsonRpcError:
                            throw new InvalidDataException("The ACP agent returned an unexpected response ID.");
                    }
                }
            }
            catch (OperationCanceledException) when (_stopping && !cancellationToken.IsCancellationRequested)
            {
                throw new AgentBudgetExceededException($"BYO stopped the agent: {Meter!.OverBudget}. The agent did not end its turn within {StopGracePeriod.TotalSeconds:0} seconds, so its connection was closed.");
            }

            throw new EndOfStreamException($"The ACP agent disconnected while waiting for {method}. Check the agent's installation and authentication.");
        }

        public void SetSession(string sessionId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
            _sessionId = sessionId;
        }

        public Task CancelAsync(CancellationToken cancellationToken) => _sessionId == null
            ? Task.CompletedTask
            : transport.SendMessageAsync(new JsonRpcNotification
            {
                Method = "session/cancel",
                Params = JsonSerializer.SerializeToNode(new { sessionId = _sessionId })
            }, cancellationToken);

        private void HandleUpdate(JsonElement parameters)
        {
            if (_sessionId != null && parameters.GetProperty("sessionId").GetString() != _sessionId)
            {
                throw new InvalidDataException("The ACP agent sent an update for a different session.");
            }

            var update = parameters.GetProperty("update");
            Meter?.Observe(update);
            switch (update.GetProperty("sessionUpdate").GetString())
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
                    reportActivity($"Tool {update.GetProperty("toolCallId").GetString()}: {update.GetRawText()}");
                    break;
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

            if (_stopping)
            {
                // The run is being stopped, so nothing more is allowed and nobody is asked.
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
