using ModelContextProtocol.Protocol;
using SoftwareWorker.BYO.SDK.Acp;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace SoftwareWorker.BYO.Tests;

public sealed class AcpClientTests
{
    [Fact]
    public async Task Request_ShouldStreamLiteralOutputAndHandleInterleavedNotificationsAndAgentRequests()
    {
        await using var transport = new FakeTransport();
        var output = new StringBuilder();
        var activity = new List<string>();
        var permissionCalls = 0;
        var client = new AcpClient(transport, text => output.Append(text), activity.Add, (request, _) =>
        {
            permissionCalls++;
            Assert.Equal("tool-1", request.GetProperty("toolCall").GetProperty("toolCallId").GetString());
            return Task.FromResult<string?>("allow");
        });
        client.SetSession("session-1");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"session-1","update":{"sessionUpdate":"agent_thought_chunk","content":{"type":"text","text":"not public output"}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"session-1","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Hello [red]"}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"session-1","update":{"sessionUpdate":"tool_call","toolCallId":"tool-1","title":"Read file","status":"pending"}}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":"permission-1","method":"session/request_permission","params":{"sessionId":"session-1","toolCall":{"toolCallId":"tool-1"},"options":[{"optionId":"allow","kind":"allow_once"}]}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":"unsupported","method":"fs/read_text_file","params":{"path":"file.txt"}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"session-1","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"world[/]"}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":1,"result":{"stopReason":"end_turn"}}""");

        var result = await client.RequestAsync("session/prompt", new { sessionId = "session-1", prompt = new[] { new { type = "text", text = "Test" } } }, CancellationToken.None);

        Assert.Equal("end_turn", result.GetProperty("stopReason").GetString());
        Assert.Equal("Hello [red]world[/]", output.ToString());
        Assert.Equal("Tool: Read file", Assert.Single(activity));
        Assert.Equal(1, permissionCalls);
        var request = Assert.IsType<JsonRpcRequest>(transport.Sent[0]);
        Assert.Equal("session/prompt", request.Method);
        Assert.Equal("Test", request.Params!["prompt"]![0]!["text"]!.GetValue<string>());
        var response = Assert.IsType<JsonRpcResponse>(transport.Sent[1]);
        Assert.Equal(new RequestId("permission-1"), response.Id);
        Assert.Equal("selected", response.Result!["outcome"]!["outcome"]!.GetValue<string>());
        Assert.Equal("allow", response.Result!["outcome"]!["optionId"]!.GetValue<string>());
        Assert.Equal(-32601, Assert.IsType<JsonRpcError>(transport.Sent[2]).Error.Code);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("reject")]
    public async Task Permission_ShouldReturnCancellationOrTheSelectedRejection(string selection)
    {
        await using var transport = new FakeTransport();
        var client = new AcpClient(transport, _ => { }, _ => { }, (_, _) => Task.FromResult(selection == "null" ? null : selection));
        client.SetSession("s");
        transport.Feed("""{"jsonrpc":"2.0","id":9,"method":"session/request_permission","params":{"sessionId":"s","options":[{"optionId":"reject","kind":"reject_once"}]}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":1,"result":{}}""");
        await client.RequestAsync("session/prompt", new { }, CancellationToken.None);
        var response = Assert.IsType<JsonRpcResponse>(transport.Sent[1]);
        Assert.Equal(selection == "null" ? "cancelled" : "selected", response.Result!["outcome"]!["outcome"]!.GetValue<string>());
        if (selection != "null") Assert.Equal("reject", response.Result!["outcome"]!["optionId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Permission_ShouldRejectUnknownSessionAndInvalidOption()
    {
        await using var transport = new FakeTransport();
        var selected = false;
        var client = new AcpClient(transport, _ => { }, _ => { }, (_, _) =>
        {
            selected = true;
            return Task.FromResult<string?>("not-offered");
        });
        client.SetSession("s");
        transport.Feed("""{"jsonrpc":"2.0","id":9,"method":"session/request_permission","params":{"sessionId":"other","options":[]}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":1,"result":{}}""");
        await client.RequestAsync("session/prompt", new { }, CancellationToken.None);
        Assert.False(selected);
        Assert.Equal(-32602, Assert.IsType<JsonRpcError>(transport.Sent[1]).Error.Code);
        transport.Feed("""{"jsonrpc":"2.0","id":10,"method":"session/request_permission","params":{"sessionId":"s","options":[]}}""");
        await Assert.ThrowsAsync<InvalidDataException>(() => client.RequestAsync("session/prompt", new { }, CancellationToken.None));
        Assert.True(selected);
    }

    [Fact]
    public async Task Request_ShouldReportRpcErrorAndAuthenticationGuidance()
    {
        await using var transport = new FakeTransport();
        transport.Feed("""{"jsonrpc":"2.0","id":1,"error":{"code":-32000,"message":"Authentication required"}}""");
        var client = CreateClient(transport);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => client.RequestAsync("session/new", new { }, CancellationToken.None));
        Assert.Contains("Authentication required", exception.Message);
        Assert.Contains("--auth", exception.Message);
    }

    [Fact]
    public async Task Request_ShouldRejectMismatchedResponseIdsAndSessionUpdates()
    {
        await using var transport = new FakeTransport();
        var client = CreateClient(transport);
        transport.Feed("""{"jsonrpc":"2.0","id":999,"result":{}}""");
        await Assert.ThrowsAsync<InvalidDataException>(() => client.RequestAsync("initialize", new { }, CancellationToken.None));
        client.SetSession("s");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"other","update":{"sessionUpdate":"agent_message_chunk"}}}""");
        await Assert.ThrowsAsync<InvalidDataException>(() => client.RequestAsync("session/prompt", new { }, CancellationToken.None));
    }

    [Fact]
    public async Task Request_ShouldReportDisconnectWithoutHanging()
    {
        await using var transport = new FakeTransport();
        transport.Complete();
        var exception = await Assert.ThrowsAsync<EndOfStreamException>(() => CreateClient(transport).RequestAsync("initialize", new { }, CancellationToken.None));
        Assert.Contains("disconnected", exception.Message);
    }

    [Fact]
    public async Task Cancellation_ShouldInterruptWaitingAndSendSessionCancelNotification()
    {
        await using var transport = new FakeTransport();
        var client = CreateClient(transport);
        using var cancellation = new CancellationTokenSource();
        var waiting = client.RequestAsync("initialize", new { }, cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await client.CancelAsync(CancellationToken.None);
        Assert.Single(transport.Sent);
        client.SetSession("session-to-cancel");
        await client.CancelAsync(CancellationToken.None);
        var notification = Assert.IsType<JsonRpcNotification>(transport.Sent[1]);
        Assert.Equal("session/cancel", notification.Method);
        Assert.Equal("session-to-cancel", notification.Params!["sessionId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cancellation_ShouldAnswerPendingPermissionWithCancelledOutcome()
    {
        await using var transport = new FakeTransport();
        using var cancellation = new CancellationTokenSource();
        var client = new AcpClient(transport, _ => { }, _ => { }, (_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult<string?>("must-not-be-selected");
        }) { StopGracePeriod = TimeSpan.FromMilliseconds(200) };
        client.SetSession("s");
        transport.Feed("""{"jsonrpc":"2.0","id":"pending","method":"session/request_permission","params":{"sessionId":"s","options":[]}}""");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.RequestAsync("session/prompt", new { }, cancellation.Token));
        var response = Assert.IsType<JsonRpcResponse>(transport.Sent[1]);
        Assert.Equal(new RequestId("pending"), response.Id);
        Assert.Equal("cancelled", response.Result!["outcome"]!["outcome"]!.GetValue<string>());
        Assert.Equal("session/cancel", Assert.IsType<JsonRpcNotification>(transport.Sent[2]).Method);
    }

    [Fact]
    public async Task Cancellation_ShouldAskTheAgentToEndItsTurnAndKeepItsLastReport()
    {
        await using var transport = new FakeTransport();
        var activity = new List<string>();
        var asked = false;
        var meter = new AgentRunMeter(new AgentRunBudget());
        var client = new AcpClient(transport, _ => { }, activity.Add, (_, _) =>
        {
            asked = true;
            return Task.FromResult<string?>("allow");
        }) { Meter = meter };
        client.SetSession("s");
        using var cancellation = new CancellationTokenSource();
        transport.OnSend = message =>
        {
            if (message is JsonRpcNotification { Method: "session/cancel" })
            {
                // The agent still asks for one more permission, then ends its turn with its usage.
                transport.Feed("""{"jsonrpc":"2.0","id":"late","method":"session/request_permission","params":{"sessionId":"s","toolCall":{"toolCallId":"t2"},"options":[{"optionId":"allow","kind":"allow_once"}]}}""");
                transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"usage_update","used":1,"size":2,"cost":{"amount":0.42,"currency":"USD"}}}}""");
                transport.Feed("""{"jsonrpc":"2.0","id":1,"result":{"stopReason":"cancelled","usage":{"totalTokens":300,"inputTokens":250,"outputTokens":50}}}""");
            }
        };

        var waiting = client.RequestAsync("session/prompt", new { sessionId = "s", prompt = Array.Empty<object>() }, cancellation.Token);
        await cancellation.CancelAsync();
        var result = await waiting;
        meter.ObservePromptResult(result);

        Assert.Equal("cancelled", result.GetProperty("stopReason").GetString());
        Assert.Contains("Stopping the agent: the run was cancelled or timed out.", activity);
        Assert.Equal(new AgentCost(0.42m, "USD"), meter.Cost);
        Assert.Equal(300L, meter.Tokens!.Total);
        Assert.False(asked);
        Assert.Equal("cancelled", Assert.IsType<JsonRpcResponse>(transport.Sent[^1]).Result!["outcome"]!["outcome"]!.GetValue<string>());

        // Sent once: closing the session afterwards does not ask again.
        await client.CancelAsync(CancellationToken.None);
        Assert.Single(transport.Sent.OfType<JsonRpcNotification>());
    }

    [Fact]
    public async Task Cancellation_ShouldCloseTheConnectionWhenTheAgentDoesNotEndItsTurn()
    {
        await using var transport = new FakeTransport();
        var client = new AcpClient(transport, _ => { }, _ => { }, (_, _) => Task.FromResult<string?>(null))
        {
            StopGracePeriod = TimeSpan.FromMilliseconds(200)
        };
        client.SetSession("s");
        using var cancellation = new CancellationTokenSource();
        var waiting = client.RequestAsync("session/prompt", new { sessionId = "s", prompt = Array.Empty<object>() }, cancellation.Token);
        await cancellation.CancelAsync();

        var stopped = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        Assert.Contains("did not end its turn", stopped.Message);
        Assert.Equal(cancellation.Token, stopped.CancellationToken);
        Assert.Equal("session/cancel", Assert.Single(transport.Sent.OfType<JsonRpcNotification>()).Method);
    }

    [Fact]
    public async Task ToolCalls_ShouldBeReportedOnceWhenTheirInputIsKnownAndAgainWhenTheyFail()
    {
        await using var transport = new FakeTransport();
        var activity = new List<string>();
        var client = new AcpClient(transport, _ => { }, activity.Add, (_, _) => Task.FromResult<string?>(null));
        client.SetSession("s");
        void Update(string json) => transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":""" + json + "}}");

        // Claude Code's adapter: announced with an empty input, filled in, then the result arrives twice.
        Update("""{"sessionUpdate":"tool_call","toolCallId":"bash","title":"Terminal","kind":"execute","status":"pending","rawInput":{}}""");
        Update("""{"sessionUpdate":"tool_call_update","toolCallId":"bash","title":"cd src &&\n  grep -rn \"class\" .","rawInput":{"command":"cd src && grep -rn \"class\" ."}}""");
        Update("""{"sessionUpdate":"tool_call_update","toolCallId":"bash","_meta":{"claudeCode":{"toolResponse":{"stdout":"a.cs:1"}}}}""");
        Update("""{"sessionUpdate":"tool_call_update","toolCallId":"bash","status":"completed","rawOutput":"a.cs:1","content":[]}""");
        // An input that never arrives is shown when the call ends; a failure says so once.
        Update("""{"sessionUpdate":"tool_call","toolCallId":"read","title":"Read","kind":"read","status":"pending","rawInput":{}}""");
        Update("""{"sessionUpdate":"tool_call_update","toolCallId":"read","status":"completed"}""");
        Update("""{"sessionUpdate":"tool_call","toolCallId":"edit","title":"Edit README.md","status":"pending","rawInput":{"path":"README.md"}}""");
        Update("""{"sessionUpdate":"tool_call_update","toolCallId":"edit","status":"failed"}""");
        Update("""{"sessionUpdate":"tool_call_update","toolCallId":"edit","status":"failed"}""");
        Update("""{"sessionUpdate":"tool_call","toolCallId":"fetch","status":"pending","rawInput":{}}""");
        Update("""{"sessionUpdate":"tool_call_update","toolCallId":"fetch","status":"failed"}""");
        Update($$"""{"sessionUpdate":"tool_call","toolCallId":"long","title":"{{new string('x', 300)}}"}""");
        transport.Feed("""{"jsonrpc":"2.0","id":1,"result":{"stopReason":"end_turn"}}""");

        await client.RequestAsync("session/prompt", new { }, CancellationToken.None);

        Assert.Equal(new[]
        {
            "Tool: cd src && grep -rn \"class\" .",
            "Tool: Read",
            "Tool: Edit README.md",
            "Tool failed: Edit README.md",
            "Tool failed: fetch",
            $"Tool: {new string('x', 197)}..."
        }, activity);
    }

    [Fact]
    public async Task Budget_ShouldCancelTheSessionOnceRefusePermissionsAndKeepTheAgentsLastReport()
    {
        await using var transport = new FakeTransport();
        var activity = new List<string>();
        var asked = false;
        var meter = new AgentRunMeter(new AgentRunBudget(MaxTurns: 1, MaxTurnsSetting: "System:Agents:MaxTurns"));
        var client = new AcpClient(transport, _ => { }, activity.Add, (_, _) =>
        {
            asked = true;
            return Task.FromResult<string?>("allow");
        }) { Meter = meter };
        client.SetSession("s");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Looking."}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"tool_call","toolCallId":"t1","status":"pending"}}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"tool_call_update","toolCallId":"t1","status":"completed"}}}""");
        // The model answers again: a second turn, one more than the budget allows.
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Now "}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"writing."}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":"late","method":"session/request_permission","params":{"sessionId":"s","toolCall":{"toolCallId":"t2"},"options":[{"optionId":"allow","kind":"allow_once"}]}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":1,"result":{"stopReason":"cancelled","usage":{"totalTokens":300,"inputTokens":250,"outputTokens":50}}}""");

        var result = await client.RequestAsync("session/prompt", new { sessionId = "s", prompt = Array.Empty<object>() }, CancellationToken.None);

        Assert.Equal("cancelled", result.GetProperty("stopReason").GetString());
        Assert.Equal("turn 2 began and 'System:Agents:MaxTurns' allows 1 turn", meter.OverBudget);
        Assert.Contains($"Stopping the agent: {meter.OverBudget}.", activity);
        var cancel = Assert.Single(transport.Sent.OfType<JsonRpcNotification>());
        Assert.Equal("session/cancel", cancel.Method);
        // The permission asked for after the stop was refused without asking anyone.
        Assert.False(asked);
        var refusal = Assert.IsType<JsonRpcResponse>(transport.Sent[^1]);
        Assert.Equal(new RequestId("late"), refusal.Id);
        Assert.Equal("cancelled", refusal.Result!["outcome"]!["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task Budget_ShouldCloseTheConnectionWhenTheStoppedAgentDoesNotEndItsTurn()
    {
        await using var transport = new FakeTransport();
        var meter = new AgentRunMeter(new AgentRunBudget(MaxCostUsd: 0.10m));
        var client = new AcpClient(transport, _ => { }, _ => { }, (_, _) => Task.FromResult<string?>(null))
        {
            Meter = meter, StopGracePeriod = TimeSpan.FromMilliseconds(200)
        };
        client.SetSession("s");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"usage_update","used":1,"size":2,"cost":{"amount":0.25,"currency":"USD"}}}}""");

        var stopped = await Assert.ThrowsAsync<AgentBudgetExceededException>(() =>
            client.RequestAsync("session/prompt", new { sessionId = "s", prompt = Array.Empty<object>() }, CancellationToken.None));

        Assert.StartsWith("BYO stopped the agent: the agent reported a cost of $0.25 and 'MaxCostUsd' allows $0.10.", stopped.Message);
        Assert.Contains("did not end its turn", stopped.Message);
        Assert.Equal("session/cancel", Assert.Single(transport.Sent.OfType<JsonRpcNotification>()).Method);
    }

    [Fact]
    public async Task Command_ShouldBeOfferedByTheLatestListAndAnsweredOnlyToBYO()
    {
        await using var transport = new FakeTransport();
        var output = new StringBuilder();
        var activity = new List<string>();
        var asked = false;
        var meter = new AgentRunMeter();
        var client = new AcpClient(transport, text => output.Append(text), activity.Add, (_, _) =>
        {
            asked = true;
            return Task.FromResult<string?>("allow");
        }) { Meter = meter };
        client.SetSession("s");
        Assert.False(client.OffersCommand("usage"));
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"available_commands_update","availableCommands":[{"name":"usage","description":"Usage"},{"name":"compact"}]}}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Session Usage\n\n"}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"tool_call","toolCallId":"t1","title":"Read file","status":"pending"}}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":"p","method":"session/request_permission","params":{"sessionId":"s","toolCall":{"toolCallId":"t1"},"options":[{"optionId":"allow","kind":"allow_once"}]}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Requests: 0.18 AI Credits (35s)"}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":1,"result":{"stopReason":"end_turn"}}""");

        var answer = await client.AskCommandAsync("usage", CancellationToken.None);

        Assert.Equal("Session Usage\n\nRequests: 0.18 AI Credits (35s)", answer);
        Assert.True(client.OffersCommand("USAGE"));
        Assert.False(client.OffersCommand("context"));
        var request = Assert.IsType<JsonRpcRequest>(transport.Sent[0]);
        Assert.Equal("session/prompt", request.Method);
        Assert.Equal("/usage", request.Params!["prompt"]![0]!["text"]!.GetValue<string>());
        // Nothing of the command reached the user or the meter, and its permission request was refused without asking.
        Assert.Empty(output.ToString());
        Assert.Empty(activity);
        Assert.Equal(0, meter.Turns);
        Assert.False(asked);
        Assert.Equal("cancelled", Assert.IsType<JsonRpcResponse>(transport.Sent[1]).Result!["outcome"]!["outcome"]!.GetValue<string>());

        // Each list replaces the last one, and agent output after the command is the agent's again.
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"available_commands_update","availableCommands":[]}}}""");
        transport.Feed("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Hi."}}}}""");
        transport.Feed("""{"jsonrpc":"2.0","id":2,"result":{"stopReason":"end_turn"}}""");
        await client.RequestAsync("session/prompt", new { sessionId = "s", prompt = Array.Empty<object>() }, CancellationToken.None);
        Assert.False(client.OffersCommand("usage"));
        Assert.Equal("Hi.", output.ToString());
        Assert.Equal(1, meter.Turns);
    }

    private static AcpClient CreateClient(ITransport transport) => new(transport, _ => { }, _ => { }, (_, _) => Task.FromResult<string?>(null));

    private sealed class FakeTransport : ITransport
    {
        private readonly Channel<JsonRpcMessage> _messages = Channel.CreateUnbounded<JsonRpcMessage>();
        public string? SessionId => null;
        public ChannelReader<JsonRpcMessage> MessageReader => _messages.Reader;
        public List<JsonRpcMessage> Sent { get; } = [];

        /// <summary>Lets a test answer what the client sends, as the agent would.</summary>
        public Action<JsonRpcMessage>? OnSend { get; set; }

        public Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Sent.Add(message);
            OnSend?.Invoke(message);
            return Task.CompletedTask;
        }

        public void Feed(string json) => Assert.True(_messages.Writer.TryWrite(JsonSerializer.Deserialize<JsonRpcMessage>(json)!));
        public void Complete() => _messages.Writer.TryComplete();
        public ValueTask DisposeAsync()
        {
            Complete();
            return ValueTask.CompletedTask;
        }
    }
}
