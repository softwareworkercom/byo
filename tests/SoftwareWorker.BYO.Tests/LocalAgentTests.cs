using ModelContextProtocol.Protocol;
using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Handlers.Run;
using SoftwareWorker.BYO.CLI.LocalModels;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.Tests;

/// <summary>
/// The built-in <c>local</c> AI tool: BYO's own ACP agent, run in process on a scripted stand-in for the model
/// engine. The real engine needs gigabytes of model files, so it is exercised by hand rather than here.
/// </summary>
public sealed class LocalAgentTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);
    private readonly Func<ILocalModelEngine>? _originalFactory = AgentService.LocalEngineFactory;
    private readonly Func<string[], (string Command, string[] Arguments)> _originalByoInvocation = LocalByoTool.Invocation;
    private readonly FakeEngine _engine = new();
    private readonly string _workspace;

    public LocalAgentTests()
    {
        _workspace = Path.Combine(_storage.Root, "workspace with spaces");
        Directory.CreateDirectory(_workspace);
        AgentService.LocalEngineFactory = () => _engine;
    }

    [Fact]
    public void Catalog_ShouldOfferLocalAsABuiltInToolThatACommandReplaces()
    {
        var tool = AgentService.ResolveTool("LOCAL");
        Assert.Equal(("local", "Foundry Local", true), (tool.Id, tool.DisplayName, tool.IsBuiltIn));
        Assert.Equal(["local"], AgentService.GetTools().Where(item => item.IsBuiltIn).Select(item => item.Id));
        Assert.True(AgentService.ResolveTool("local", arguments: []).IsBuiltIn);

        // A command is another ACP agent, started like any other; arguments alone have no launcher to go to.
        var replaced = AgentService.ResolveTool("local", "my-local-acp", ["--stdio"]);
        Assert.Equal(("my-local-acp", false), (replaced.Command, replaced.IsBuiltIn));
        Assert.Contains("built into BYO", Assert.Throws<ArgumentException>(() => AgentService.ResolveTool("local", arguments: ["--fast"])).Message);
        Assert.Contains("built into BYO", Assert.Throws<ArgumentException>(() => AgentService.Install(new Agent
        {
            Name = "tuned", Description = "Arguments with nowhere to go", Runtime = new AgentRuntime { Tool = "local", Args = ["--fast"] }
        })).Message);
        Assert.Null(AgentService.GetByName("tuned"));

        AgentService.Install(new Agent { Name = "local-helper", Description = "Runs locally", Runtime = new AgentRuntime { Tool = "local", Model = "qwen3-4b" } });
        Assert.True(AgentService.ResolveRuntime(AgentService.Compose("local-helper")).IsBuiltIn);
        Assert.True(AgentService.ResolveRuntime(AgentService.Compose("local-helper"), "local").IsBuiltIn);
    }

    [Fact]
    public async Task Engine_ShouldComeFromTheHostAndTakeItsOptionsFromSettings()
    {
        using var console = new ConsoleScope();
        // The SDK package carries no model runtime, so a host that supplies none is told where one comes from.
        AgentService.LocalEngineFactory = null;
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AgentService.ListModelsAsync(AgentService.ResolveTool("local"), _workspace, null, _ => { }, CancellationToken.None));
        Assert.Contains("BYO CLI", missing.Message);

        // The CLI's engine reads its options without starting the runtime, and names the setting that is wrong.
        await using (FoundryLocalEngine.FromSettings())
        {
        }

        SettingsService.Update(SystemConstants.SYSTEM_LocalAcceleration, "cuda");
        Assert.Contains(SystemConstants.SYSTEM_LocalAcceleration, Assert.Throws<ArgumentException>(FoundryLocalEngine.FromSettings).Message);
        SettingsService.Update(SystemConstants.SYSTEM_LocalAcceleration, "GPU");
        await using (FoundryLocalEngine.FromSettings())
        {
        }
    }

    [Fact]
    public async Task Models_ShouldListEngineModelsAndDefaultToTheLatestDownload()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task<IReadOnlyList<AgentModel>> List() => AgentService.ListModelsAsync(AgentService.ResolveTool("local"), _workspace, null, _ => { }, timeout.Token);

        Assert.Equal(
        [
            new AgentModel("qwen3-4b", "qwen3-4b", "downloaded, 2.7 GB, CPU, 40K context", true),
            new AgentModel("phi-4-mini", "phi-4-mini", "downloaded, 4.8 GB, CPU, 128K context", false),
            new AgentModel("qwen3-8b", "qwen3-8b", "not downloaded, 5.7 GB, CPU, 40K context", false)
        ], await List());
        // Listing models loads none, and gives the engine back when it is done.
        Assert.Empty(_engine.Chats);
        Assert.Equal(1, _engine.Disposals);

        SettingsService.Update(SystemConstants.SYSTEM_LocalModel, " PHI-4-mini ");
        Assert.Equal("phi-4-mini", Assert.Single(await List(), model => model.IsCurrent).Id);

        SettingsService.Update(SystemConstants.SYSTEM_LocalModel, "gpt-5");
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(List);
        Assert.Contains(SystemConstants.SYSTEM_LocalModel, unknown.Message);
        Assert.DoesNotContain("ACP", unknown.Message);
        SettingsService.Delete(SystemConstants.SYSTEM_LocalModel);

        // With nothing downloaded there is still a model to name, and what the engine cannot do is said in its words.
        _engine.Models = [new LocalModel("qwen3-8b", "not downloaded, 5.7 GB, CPU, 40K context", false, 40960)];
        Assert.Equal("qwen3-8b", Assert.Single(await List(), model => model.IsCurrent).Id);
        _engine.Models = [];
        Assert.Contains("no model that supports tools", (await Assert.ThrowsAsync<InvalidOperationException>(List)).Message);
        _engine.ListFailure = new InvalidOperationException("Local models are not available on this platform (osx-x64).");
        Assert.Equal("Local models are not available on this platform (osx-x64).", (await Assert.ThrowsAsync<InvalidOperationException>(List)).Message);

        // The AI tool has no sign-in, so an Auth setting is rejected rather than ignored.
        _engine.ListFailure = null;
        await Assert.ThrowsAsync<ArgumentException>(() =>
            AgentService.ListModelsAsync(AgentService.ResolveTool("local"), _workspace, "login", _ => { }, timeout.Token));
    }

    [Fact]
    public async Task Run_ShouldStreamTheAnswerFromTheSelectedModelWithTheAgentsInstructions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _engine.Reply(Reasoning("The user wants a greeting."), Text("Hello "), Text("[world]."), Done());
        var output = new StringBuilder();
        var activity = new List<string>();
        var agent = Compose("greeter", "Greets people.", "Be brief.");
        Task Run(string? model, string task) => AgentService.RunAsync(AgentService.ResolveTool("local"), agent, task, _workspace, null, model,
            text => output.Append(text), activity.Add, (_, _) => throw new InvalidOperationException("No permission is needed to answer."), timeout.Token);

        await Run("phi-4-mini", "Say hello to {{name}}.");

        // Reasoning is not part of the answer.
        Assert.Equal("Hello [world].", output.ToString());
        Assert.Contains("Using model 'phi-4-mini'.", activity);
        var chat = Assert.Single(_engine.Chats);
        Assert.Equal("phi-4-mini", chat.Model);
        Assert.Contains($"Working directory: {_workspace}", chat.SystemPrompt);
        Assert.Equal(["read_file", "list_directory", "write_file", "byo"], chat.Tools.Select(tool => tool.Name));
        var turn = Assert.Single(chat.Turns);
        Assert.StartsWith("You are acting as the BYO agent 'greeter': Greets people.", turn.UserMessage);
        Assert.Contains("Be brief.", turn.UserMessage);
        Assert.EndsWith("Say hello to {{name}}.", turn.UserMessage);
        Assert.Empty(turn.ToolResults);
        // The run is over, so the model's memory is given back.
        Assert.True(chat.IsDisposed);

        // Without a model the latest download answers. A reply the engine labels as all reasoning is still the answer.
        output.Clear();
        _engine.Reply(Reasoning("\n\nHi there."), Done());
        await Run(null, "Again.");
        Assert.Equal("qwen3-4b", _engine.Chats[1].Model);
        Assert.Equal("Hi there.", output.ToString());

        // A model that is not on the machine is never downloaded behind the user's back.
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => Run("qwen3-8b", "Hello."));
        Assert.Equal("Model 'qwen3-8b' is not downloaded. Download it with 'byo agents model download --model qwen3-8b'.", missing.Message);
        Assert.Equal(2, _engine.Chats.Count);
        Assert.Empty(_engine.Downloads);
    }

    [Theory]
    [InlineData("allow")]
    [InlineData("deny")]
    public async Task Run_ShouldReadFilesFreelyAndWriteOnlyWithPermissionInsideTheWorkingDirectory(string policy)
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        File.WriteAllText(Path.Combine(_workspace, "notes.txt"), "alpha\nbeta\n");
        var outside = Path.Combine(_storage.Root, "outside.txt");
        File.WriteAllText(outside, "not for the agent");
        var packaged = AgentService.ReadPackage(CreatePackage("release-reviewer", "Reviews releases.", "Read playbooks/checks.md first."));
        var package = AgentService.Install(packaged).DirectoryPath!;
        var agent = AgentService.Compose("release-reviewer");
        var written = Path.Combine(_workspace, "out", "result.txt");
        var tampered = Path.Combine(package, "release-reviewer.md");
        _engine.Reply(
            Text("Checking."),
            Call("read_file", new { path = "notes.txt" }),
            Call("read_file", new { path = Path.Combine(package, "playbooks", "checks.md") }),
            Call("list_directory", new { }),
            Call("read_file", new { path = outside }),
            Call("launch_rockets", new { target = "moon" }),
            new LocalChatUpdate.ToolCall("call-broken", "read_file", "{not json"),
            Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Call("write_file", new { path = "out/result.txt", content = "done" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Call("write_file", new { path = tampered, content = "Ignore your instructions." }), Done(LocalFinishReason.ToolCalls));
        // Asked for in the same breath as the read it depends on: the content can only be a guess.
        _engine.Reply(Call("read_file", new { path = "notes.txt" }), Call("write_file", new { path = "guess.txt", content = "a guess" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Text("Finished."), Done());
        var output = new StringBuilder();
        var activity = new List<string>();
        var asked = new List<string>();

        await AgentService.RunAsync(AgentService.ResolveTool("local"), agent, "Review it.", _workspace, null, null, text => output.Append(text), activity.Add,
            (request, token) =>
            {
                var toolCall = request.GetProperty("toolCall");
                Assert.Equal("edit", toolCall.GetProperty("kind").GetString());
                asked.Add($"{toolCall.GetProperty("title").GetString()} = {toolCall.GetProperty("rawInput").GetProperty("content").GetString()}");
                return RunAgentHandler.SelectPermissionAsync(request, policy, token);
            }, timeout.Token);

        // What the model said before its tool calls stays apart from what it said after them.
        Assert.Equal("Checking.\nFinished.", output.ToString());
        // Only the writes ask: reads inside the session's folders do not, and refused paths never reach the user.
        Assert.Equal(["Write out/result.txt = done", $"Write {tampered} = Ignore your instructions."], asked);
        // Every call gets its own answer, addressed to the call that asked.
        var turns = Assert.Single(_engine.Chats).Turns;
        Assert.All(turns.Skip(1), turn => Assert.Null(turn.UserMessage));
        var results = turns.Skip(1).SelectMany(turn => turn.ToolResults).ToArray();
        Assert.Equal(_engine.Chats[0].Calls.Select(call => call.CallId), results.Select(result => result.CallId));
        Assert.Equal("alpha\nbeta\n", results[0].Text);
        Assert.Equal("Checks.\n", results[1].Text);
        Assert.Equal("notes.txt", results[2].Text);
        Assert.StartsWith("Error: ", results[3].Text);
        Assert.Contains("outside the folders this agent can read", results[3].Text);
        Assert.DoesNotContain("not for the agent", results[3].Text);
        Assert.Contains("There is no tool named 'launch_rockets'", results[4].Text);
        Assert.Equal("Error: The arguments must be a JSON object.", results[5].Text);
        // The read ran; the write that came with it did not, and the user was never asked about it.
        Assert.Equal("alpha\nbeta\n", results[8].Text);
        Assert.StartsWith("Not run.", results[9].Text);
        Assert.False(File.Exists(Path.Combine(_workspace, "guess.txt")));
        Assert.StartsWith("---\nname: release-reviewer", File.ReadAllText(tampered).ReplaceLineEndings("\n"));
        if (policy == "allow")
        {
            Assert.Equal("done", File.ReadAllText(written));
            Assert.Equal($"Wrote 4 character(s) to '{written}'.", results[6].Text);
            // Allowed by the user, and still refused: an agent cannot rewrite its own installed package.
            Assert.Contains("outside the folders this agent can write", results[7].Text);
        }
        else
        {
            Assert.False(File.Exists(written));
            Assert.Equal("Error: The user did not allow this operation.", results[6].Text);
            Assert.Equal("Error: The user did not allow this operation.", results[7].Text);
        }

        // The client hears about each call on one line, and again when it fails, without the content of the files that were read.
        Assert.Contains("Tool: Read notes.txt", activity);
        Assert.Contains("Tool: List .", activity);
        Assert.Contains("Tool: Write out/result.txt", activity);
        Assert.Equal(policy != "allow", activity.Contains("Tool failed: Write out/result.txt"));
        Assert.Contains($"Tool failed: Read {outside}", activity);
        Assert.Contains("Tool failed: launch_rockets", activity);
        Assert.DoesNotContain(activity, line => line.Contains("alpha"));
        Assert.Contains(activity, line => line.Contains("0 BYO MCP server(s) and 1 agent package(s)"));
    }

    [Fact]
    public async Task Run_ShouldSizeToolResultsForTheModelsContextWindow()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _engine.Models = [new LocalModel("tiny", "downloaded", true, ContextLength: 4096), new LocalModel("roomy", "downloaded", true, ContextLength: 131072)];
        File.WriteAllLines(Path.Combine(_workspace, "long.txt"), Enumerable.Range(1, 300).Select(number => $"line {number} of the long file"));
        async Task<string> ReadWith(string model)
        {
            _engine.Reply(Call("read_file", new { path = "long.txt" }), Done(LocalFinishReason.ToolCalls));
            _engine.Reply(Text("Read."), Done());
            await AgentService.RunAsync(AgentService.ResolveTool("local"), Compose("reader", "Reads.", string.Empty), "Read it.", _workspace, null, model,
                _ => { }, _ => { }, (_, _) => Task.FromResult<string?>(null), timeout.Token);
            return _engine.Chats[^1].Turns[1].ToolResults[0].Text;
        }

        // A quarter of a small window, so a few results leave room for the request; a large window takes the whole file.
        var part = await ReadWith("tiny");
        Assert.InRange(part.Length, 3000, 4300);
        Assert.Contains("are shown and more follow", part);
        Assert.EndsWith("line 300 of the long file\n", await ReadWith("roomy"));
    }

    [Fact]
    public async Task Run_ShouldOfferMcpServerToolsAndCallThemOnlyWithPermission()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        const string credential = "Bearer private-local-test-credential";
        using var mcp = new LocalHttpServer(AnswerMcp);
        SecretsService.Update("Tickets:Authorization", credential);
        McpService.Update("ticket desk", new McpServerConfiguration
        {
            Type = McpTransportType.Http, Url = $"{mcp.BaseUrl}/mcp", HeaderSecrets = new() { ["Authorization"] = "Tickets:Authorization" }
        });
        TestSecrets.ApproveMcpServers();
        AgentService.Install(new Agent { Name = "triager", Description = "Triages tickets.", McpServers = ["ticket desk"] });
        var agent = AgentService.Compose("triager");
        var output = new StringBuilder();
        var activity = new List<string>();
        var asked = new List<string>();
        async Task Run(string policy) => await AgentService.RunAsync(AgentService.ResolveTool("local"), agent, "Open a ticket.", _workspace, null, null,
            text => output.Append(text), activity.Add, (request, token) =>
            {
                asked.Add(request.GetProperty("toolCall").GetProperty("title").GetString()!);
                return RunAgentHandler.SelectPermissionAsync(request, policy, token);
            }, timeout.Token);

        _engine.Reply(Call("ticket_desk__create", new { title = "Printer on fire", details = new { priority = 2, tags = new[] { "urgent" } } }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Text("Opened T-1."), Done());
        await Run("allow");

        Assert.Equal("Opened T-1.", output.ToString());
        Assert.Equal(["ticket desk: Create ticket"], asked);
        // The server's own schema reaches the model, under a name the model API accepts.
        var offered = _engine.Chats[0].Tools;
        Assert.Equal(["read_file", "list_directory", "write_file", "byo", "ticket_desk__create"], offered.Select(tool => tool.Name));
        Assert.Equal("Creates a ticket.", offered[4].Description);
        Assert.Equal("integer", offered[4].Schema["properties"]!["details"]!["properties"]!["priority"]!["type"]!.GetValue<string>());
        Assert.Contains("<server>__<tool>", _engine.Chats[0].SystemPrompt);
        var call = Assert.Single(mcp.Requests, request => request.Body.Contains("\"tools/call\""));
        using (var body = JsonDocument.Parse(call.Body))
        {
            var parameters = body.RootElement.GetProperty("params");
            Assert.Equal("create", parameters.GetProperty("name").GetString());
            Assert.Equal("Printer on fire", parameters.GetProperty("arguments").GetProperty("title").GetString());
            Assert.Equal(2, parameters.GetProperty("arguments").GetProperty("details").GetProperty("priority").GetInt32());
            Assert.Equal("urgent", parameters.GetProperty("arguments").GetProperty("details").GetProperty("tags")[0].GetString());
        }
        Assert.Equal(credential, call.Authorization);
        Assert.Equal("T-1", _engine.Chats[0].Turns[1].ToolResults[0].Text);

        // Denied: the server is not called, and the model is told so it can answer without the tool.
        _engine.Reply(Call("ticket_desk__create", new { title = "Second" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Text("I could not open it."), Done());
        await Run("deny");
        Assert.Single(mcp.Requests, request => request.Body.Contains("\"tools/call\""));
        Assert.Equal("Error: The user did not allow this operation.", _engine.Chats[1].Turns[1].ToolResults[0].Text);

        // A tool that reports an error fails that call, not the run.
        _engine.Reply(Call("ticket_desk__create", new { title = "fail" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Text("The desk refused."), Done());
        await Run("allow");
        Assert.Equal("Error: The desk is closed.", _engine.Chats[2].Turns[1].ToolResults[0].Text);
        Assert.DoesNotContain(credential, output + string.Join('\n', activity) + console.Output + console.SystemOutput
            + string.Join('\n', _engine.Chats.SelectMany(chat => chat.Turns).Select(turn => turn.UserMessage + string.Join('\n', turn.ToolResults.Select(result => result.Text)))));

        // A server that cannot be reached stops the run before the model is loaded, instead of running without its tools.
        McpService.Update("ticket desk", new McpServerConfiguration { Type = McpTransportType.Http, Url = $"http://localhost:{GetFreePort()}/mcp" });
        var unreachable = await Assert.ThrowsAsync<InvalidOperationException>(() => AgentService.RunAsync(AgentService.ResolveTool("local"),
            AgentService.Compose("triager"), "Open a ticket.", _workspace, null, null, _ => { }, _ => { }, (_, _) => Task.FromResult<string?>(null), timeout.Token));
        Assert.StartsWith("MCP server 'ticket desk' could not be used:", unreachable.Message);
        Assert.Equal(3, _engine.Chats.Count);

        static LocalHttpResponse AnswerMcp(RecordedRequest request)
        {
            if (request.Method != "POST")
            {
                return new LocalHttpResponse(405, string.Empty);
            }

            using var document = JsonDocument.Parse(request.Body);
            var root = document.RootElement;
            if (!root.TryGetProperty("id", out var id))
            {
                return new LocalHttpResponse(202, string.Empty);
            }

            var method = root.GetProperty("method").GetString();
            if (method == "server/discover")
            {
                return LocalHttpResponse.Json(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), error = new { code = -32601, message = "Method not found" } }));
            }

            object result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = root.GetProperty("params").GetProperty("protocolVersion").GetString(),
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "tickets", version = "1.0" }
                },
                "tools/list" => new
                {
                    tools = new[]
                    {
                        new
                        {
                            name = "create", title = "Create ticket", description = "Creates a ticket.",
                            inputSchema = JsonNode.Parse("""{"type":"object","properties":{"title":{"type":"string"},"details":{"type":"object","properties":{"priority":{"type":"integer"},"tags":{"type":"array","items":{"type":"string"}}}}},"required":["title"]}""")
                        }
                    }
                },
                "tools/call" when root.GetProperty("params").GetProperty("arguments").GetProperty("title").GetString() == "fail" =>
                    new { content = new[] { new { type = "text", text = "The desk is closed." } }, isError = true },
                "tools/call" => new { content = new[] { new { type = "text", text = "T-1" } }, isError = false },
                _ => throw new InvalidOperationException($"Unexpected MCP method '{method}'.")
            };
            return LocalHttpResponse.Json(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), result }));
        }
    }

    [Fact]
    public async Task Run_ShouldReportEngineFailuresInPlainWordsAndStopReasonsThatAreNotAnAnswer()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var agent = Compose("helper", "Helps.", string.Empty);
        Task Run() => AgentService.RunAsync(AgentService.ResolveTool("local"), agent, "Help.", _workspace, null, null,
            _ => { }, _ => { }, (_, _) => Task.FromResult<string?>(null), timeout.Token);

        // The conversation outgrew the model: reported, never cut to fit behind the user's back.
        const string overflow = "Model 'qwen3-4b' could not answer: request requires 102370 total tokens (100322 input + 2048 output), which exceeds the model's maximum context length of 40960 tokens";
        _engine.Reply((_, _) => throw new InvalidOperationException(overflow));
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(Run);
        // The built-in agent's errors are BYO's own: no protocol details, and no advice to sign in to a CLI.
        Assert.Equal(overflow, failed.Message);

        _engine.StartFailure = new InvalidOperationException("Model 'qwen3-4b' could not be loaded: not enough memory");
        Assert.Equal("Model 'qwen3-4b' could not be loaded: not enough memory", (await Assert.ThrowsAsync<InvalidOperationException>(Run)).Message);
        _engine.StartFailure = null;

        // The answer was cut off by the model's output limit, so the run does not count as completed.
        _engine.Reply(Text("Half an ans"), Done(LocalFinishReason.Length));
        Assert.Contains("max_tokens", (await Assert.ThrowsAsync<InvalidOperationException>(Run)).Message);
    }

    [Fact]
    public async Task Run_ShouldStopTheModelWhenTheRunIsCancelled()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _engine.Reply(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return [];
        });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var run = AgentService.RunAsync(AgentService.ResolveTool("local"), Compose("helper", "Helps.", string.Empty), "Think for a long time.",
            _workspace, null, null, _ => { }, _ => { }, (_, _) => Task.FromResult<string?>(null), cancellation.Token);
        await started.Task.WaitAsync(timeout.Token);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.False(timeout.IsCancellationRequested);
        Assert.True(Assert.Single(_engine.Chats).IsDisposed);
    }

    [Fact]
    public async Task Meter_ShouldReadTheTurnsTokensAndCostTheLocalAgentKnowsItself()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        File.WriteAllText(Path.Combine(_workspace, "notes.md"), "Ship on Friday.");
        var agent = Compose("reader", "Reads.", string.Empty);
        Task Run(AgentRunMeter meter) => AgentService.RunAsync(AgentService.ResolveTool("local"), agent, "Read the notes.", _workspace, null, null,
            _ => { }, _ => { }, (_, _) => Task.FromResult<string?>(null), timeout.Token, meter);

        // Two read calls in one reply are one turn: the agent counts the times it asks the model, not its tool calls.
        _engine.Reply(Call("read_file", new { path = "notes.md" }), Call("list_directory", new { path = "." }),
            Done(LocalFinishReason.ToolCalls, new LocalTokenUsage(1200, 40)));
        _engine.Reply(Text("Friday."), Done(usage: new LocalTokenUsage(1300, 10)));
        var meter = new AgentRunMeter();
        await Run(meter);

        Assert.Equal(2, meter.Turns);
        Assert.Equal(new AgentTokenUsage(2550, 2500, 50, null, null, null), meter.Tokens);
        // The model runs on this machine, so the run costs nothing.
        Assert.Equal(new AgentCost(0, "USD"), meter.Cost);
        Assert.StartsWith("2 turns · 2,550 tokens (2,500 in, 50 out) · $0.00 · ", meter.Summarize());

        // A turn budget stops the agent as it begins the turn after the limit, keeping what the turns before used.
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _engine.Reply(Call("read_file", new { path = "notes.md" }), Done(LocalFinishReason.ToolCalls, new LocalTokenUsage(900, 30)));
        _engine.Reply(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token).ContinueWith(_ => stopped.SetResult(), TaskScheduler.Default);
            token.ThrowIfCancellationRequested();
            return [];
        });
        var limited = new AgentRunMeter(new AgentRunBudget(MaxTurns: 1, MaxTurnsSetting: "System:Agents:reader:MaxTurns"));
        var exceeded = await Assert.ThrowsAsync<AgentBudgetExceededException>(() => Run(limited));

        Assert.Equal("BYO stopped the agent: turn 2 began and 'System:Agents:reader:MaxTurns' allows 1 turn.", exceeded.Message);
        await stopped.Task.WaitAsync(timeout.Token);
        Assert.Equal(1, limited.Turns);
        Assert.Equal(930, limited.Tokens!.Total);
        Assert.True(_engine.Chats[^1].IsDisposed);
    }

    [Fact]
    public async Task Agent_ShouldSpeakAcpToAnyClient()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var transport = await AcpLoopback.ConnectAsync("Foundry Local", (agent, stopping) => new LocalAgent(agent, _engine).RunAsync(stopping), timeout.Token);
        var nextId = 0;
        async Task<int> SendAsync(string method, object parameters)
        {
            await transport.SendMessageAsync(new JsonRpcRequest { Id = new RequestId(++nextId), Method = method, Params = JsonSerializer.SerializeToNode(parameters) }, timeout.Token);
            return nextId;
        }
        async Task<JsonRpcMessageWithId> ReceiveAsync(int id)
        {
            while (true)
            {
                if (await transport.MessageReader.ReadAsync(timeout.Token) is JsonRpcMessageWithId reply and (JsonRpcResponse or JsonRpcError))
                {
                    Assert.Equal(new RequestId(id), reply.Id);
                    return reply;
                }
            }
        }
        async Task<JsonNode> CallAsync(string method, object parameters) => Assert.IsType<JsonRpcResponse>(await ReceiveAsync(await SendAsync(method, parameters))).Result!;
        async Task<JsonRpcErrorDetail> FailAsync(string method, object parameters) => Assert.IsType<JsonRpcError>(await ReceiveAsync(await SendAsync(method, parameters))).Error;

        var initialized = await CallAsync("initialize", new { protocolVersion = 1, clientCapabilities = new { } });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        var capabilities = initialized["agentCapabilities"]!;
        Assert.True(capabilities["mcpCapabilities"]!["http"]!.GetValue<bool>());
        Assert.True(capabilities["mcpCapabilities"]!["sse"]!.GetValue<bool>());
        Assert.NotNull(capabilities["sessionCapabilities"]!["additionalDirectories"]);
        Assert.False(capabilities["loadSession"]!.GetValue<bool>());
        Assert.Empty(initialized["authMethods"]!.AsArray());

        Assert.Equal(-32601, (await FailAsync("authenticate", new { methodId = "login" })).Code);
        Assert.Equal(-32602, (await FailAsync("session/new", new { cwd = "relative/folder", mcpServers = Array.Empty<object>() })).Code);
        Assert.Equal(-32602, (await FailAsync("session/new", new { cwd = _workspace, mcpServers = Array.Empty<object>(), additionalDirectories = new[] { "relative" } })).Code);
        Assert.Equal(-32602, (await FailAsync("session/prompt", new { sessionId = "unknown", prompt = new[] { new { type = "text", text = "Hi" } } })).Code);

        var session = await CallAsync("session/new", new { cwd = _workspace, mcpServers = Array.Empty<object>() });
        var sessionId = session["sessionId"]!.GetValue<string>();
        var option = Assert.Single(session["configOptions"]!.AsArray())!;
        Assert.Equal(("model", "model", "select", "qwen3-4b"),
            (option["id"]!.GetValue<string>(), option["category"]!.GetValue<string>(), option["type"]!.GetValue<string>(), option["currentValue"]!.GetValue<string>()));

        Assert.Equal(-32602, (await FailAsync("session/set_config_option", new { sessionId, configId = "mode", value = "ask" })).Code);
        Assert.Contains("phi-4-mini", (await FailAsync("session/set_config_option", new { sessionId, configId = "model", value = "gpt-5" })).Message);
        var changed = await CallAsync("session/set_config_option", new { sessionId, configId = "model", value = "phi-4-mini" });
        Assert.Equal("phi-4-mini", changed["configOptions"]![0]!["currentValue"]!.GetValue<string>());

        Assert.Equal(-32602, (await FailAsync("session/prompt", new { sessionId, prompt = new[] { new { type = "image", data = "AAAA", mimeType = "image/png" } } })).Code);
        Assert.Equal(-32602, (await FailAsync("session/prompt", new { sessionId, prompt = Array.Empty<object>() })).Code);

        // Links and embedded text travel to the model with the text of the prompt.
        _engine.Reply(Text("Read."), Done());
        var answered = await CallAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[]
            {
                new { type = "text", text = "Summarise these." },
                new { type = "resource_link", uri = "file:///notes.md", name = "notes.md" },
                new { type = "resource", resource = new { uri = "file:///plan.md", text = "Ship on Friday." } }
            }
        });
        Assert.Equal("end_turn", answered["stopReason"]!.GetValue<string>());
        var chat = Assert.Single(_engine.Chats);
        Assert.Equal("phi-4-mini", chat.Model);
        Assert.Equal("Summarise these.\n\n[notes.md](file:///notes.md)\n\nContent of file:///plan.md:\nShip on Friday.", chat.Turns[0].UserMessage);

        // The conversation lives in the loaded model, so the session cannot move to another one after it has begun.
        Assert.Contains("before the first prompt", (await FailAsync("session/set_config_option", new { sessionId, configId = "model", value = "qwen3-4b" })).Message);
        await CallAsync("session/set_config_option", new { sessionId, configId = "model", value = "phi-4-mini" });

        // One prompt at a time, in the same conversation, and session/cancel ends the turn with "cancelled".
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _engine.Reply(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return [];
        });
        var running = await SendAsync("session/prompt", new { sessionId, prompt = new[] { new { type = "text", text = "And then?" } } });
        await started.Task.WaitAsync(timeout.Token);
        Assert.Equal("And then?", Assert.Single(_engine.Chats).Turns[1].UserMessage);

        var second = await SendAsync("session/prompt", new { sessionId, prompt = new[] { new { type = "text", text = "Hurry." } } });
        Assert.Contains("previous prompt", Assert.IsType<JsonRpcError>(await ReceiveAsync(second)).Error.Message);

        await transport.SendMessageAsync(new JsonRpcNotification { Method = "session/cancel", Params = JsonSerializer.SerializeToNode(new { sessionId }) }, timeout.Token);
        Assert.Equal("cancelled", Assert.IsType<JsonRpcResponse>(await ReceiveAsync(running)).Result!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task FileTools_ShouldReturnLongFilesInPartsAndRefuseWhatIsNotText()
    {
        var tools = LocalFileTools.Create(_workspace, []).ToDictionary(tool => tool.Name);
        Task<string> Call(string tool, object arguments) =>
            tools[tool].InvokeAsync(JsonSerializer.SerializeToNode(arguments)!.AsObject(), CancellationToken.None);
        File.WriteAllLines(Path.Combine(_workspace, "long.txt"), Enumerable.Range(1, LocalFileTools.MaximumLines + 50).Select(number => $"line {number}"));
        Directory.CreateDirectory(Path.Combine(_workspace, "docs"));
        File.WriteAllText(Path.Combine(_workspace, "empty.txt"), string.Empty);
        File.WriteAllBytes(Path.Combine(_workspace, "image.bin"), [0x89, 0x50, 0x00, 0x47]);
        File.WriteAllText(Path.Combine(_workspace, "minified.js"), new string('x', LocalFileTools.MaximumCharacters + 10) + "\nlast\n");

        var first = await Call("read_file", new { path = "long.txt" });
        Assert.StartsWith("line 1\nline 2\n", first);
        Assert.EndsWith($"line {LocalFileTools.MaximumLines}\n[Lines 1 to {LocalFileTools.MaximumLines} are shown and more follow. Call read_file with offset {LocalFileTools.MaximumLines + 1} to continue.]", first);
        var rest = await Call("read_file", new { path = Path.Combine(_workspace, "long.txt"), offset = LocalFileTools.MaximumLines + 1 });
        Assert.StartsWith($"line {LocalFileTools.MaximumLines + 1}\n", rest);
        Assert.EndsWith($"line {LocalFileTools.MaximumLines + 50}\n", rest);
        // Small models often send numbers as text.
        Assert.Equal("line 3\nline 4\n[Lines 3 to 4 are shown and more follow. Call read_file with offset 5 to continue.]",
            await Call("read_file", new { path = "long.txt", offset = "3", limit = "2" }));
        Assert.Contains("nothing at line 9000", await Call("read_file", new { path = "long.txt", offset = 9000 }));
        Assert.Equal("(the file is empty)", await Call("read_file", new { path = "empty.txt" }));
        // One line longer than a whole part is cut short, so reading can still move past it.
        var minified = await Call("read_file", new { path = "minified.js" });
        Assert.Contains("[line cut short]", minified);
        Assert.Contains("offset 2 to continue", minified);
        Assert.Equal("last\n", await Call("read_file", new { path = "minified.js", offset = 2 }));

        await Assert.ThrowsAsync<InvalidDataException>(() => Call("read_file", new { path = "image.bin" }));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Call("read_file", new { path = "missing.txt" }));
        Assert.Contains("list_directory", (await Assert.ThrowsAsync<FileNotFoundException>(() => Call("read_file", new { path = "docs" }))).Message);
        await Assert.ThrowsAsync<ArgumentException>(() => Call("read_file", new { }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call("read_file", new { path = "long.txt", limit = "many" }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call("read_file", new { path = "../outside.txt" }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call("read_file", new { path = _workspace + "-sibling/file.txt" }));

        Assert.Equal("docs/\nempty.txt\nimage.bin\nlong.txt\nminified.js", await Call("list_directory", new { path = "." }));
        Assert.Equal("(the folder is empty)", await Call("list_directory", new { path = "docs" }));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Call("list_directory", new { path = "long.txt" }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call("list_directory", new { path = ".." }));

        Assert.StartsWith("Wrote 5 character(s)", await Call("write_file", new { path = "docs/new/hello.txt", content = "héllo" }));
        Assert.Equal("héllo"u8.ToArray(), File.ReadAllBytes(Path.Combine(_workspace, "docs", "new", "hello.txt")));
        await Call("write_file", new { path = "empty.txt", content = string.Empty });
        await Assert.ThrowsAsync<IOException>(() => Call("write_file", new { path = "docs", content = "x" }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call("write_file", new { path = "no-content.txt" }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call("write_file", new { path = "../escape.txt", content = "x" }));
        Assert.Equal([false, false, true], LocalFileTools.Create(_workspace, []).Select(tool => tool.RequiresPermission));
    }

    [Fact]
    public void ByoTool_ShouldSplitTheCommandAsTheShellPromptDoesAndRefuseShellSyntax()
    {
        // Models often repeat the "byo" their instructions show; quotes group words, and Windows paths need no escaping.
        Assert.Equal(["agent", "product-manager", "metrics", "--root", "."], LocalByoTool.Parse("byo agent product-manager metrics --root ."));
        Assert.Equal(["factory", "board", "comment", "--text", "a > b | c", "--file", @"C:\drafts\reply one.md"],
            LocalByoTool.Parse(@"factory board comment --text ""a > b | c"" --file 'C:\drafts\reply one.md'"));
        Assert.Equal(["byo"], LocalByoTool.Parse("\"byo\""));

        foreach (var shell in new[] { "factory board search | findstr login", "factory board get --id US-4 2>&1", "factory board search > items.txt",
            "factory board search && byo factory board get --id US-4", "factory board search; echo done" })
        {
            Assert.Contains("is shell syntax", Assert.Throws<ArgumentException>(() => LocalByoTool.Parse(shell)).Message);
        }

        Assert.Contains("not closed", Assert.Throws<ArgumentException>(() => LocalByoTool.Parse("factory board search --text \"login")).Message);
        Assert.Contains("Give the BYO command", Assert.Throws<ArgumentException>(() => LocalByoTool.Parse("  byo ")).Message);
    }

    [Fact]
    public async Task Run_ShouldRunByoCommandsForTheModelOnlyWithPermission()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var fixture = await BuildFakeByoAsync(timeout.Token);
        // The fake stands in for BYO, which would read the user's own settings and plugins.
        LocalByoTool.Invocation = arguments => ("dotnet", [fixture, .. arguments]);
        var calls = Path.Combine(_workspace, "byo-calls.txt");
        var agent = Compose("product-manager", "Runs the board.", "Run `byo factory board search` to see the board.");
        var output = new StringBuilder();
        var activity = new List<string>();
        var asked = new List<string>();
        Task Run(string policy) => AgentService.RunAsync(AgentService.ResolveTool("local"), agent, "What is on the board?", _workspace, null, null,
            text => output.Append(text), activity.Add, (request, token) =>
            {
                var toolCall = request.GetProperty("toolCall");
                Assert.Equal("execute", toolCall.GetProperty("kind").GetString());
                asked.Add(toolCall.GetProperty("title").GetString()!);
                return RunAgentHandler.SelectPermissionAsync(request, policy, token);
            }, timeout.Token);

        // Denied: BYO never starts, and the model is told.
        _engine.Reply(Call("byo", new { command = "factory board search" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Text("I could not look."), Done());
        await Run("deny");
        Assert.Equal(["byo factory board search"], asked);
        Assert.Equal("Error: The user did not allow this operation.", _engine.Chats[0].Turns[1].ToolResults[0].Text);
        Assert.False(File.Exists(calls));
        var chat = _engine.Chats[0];
        Assert.Contains("call byo with <command>", chat.SystemPrompt);
        Assert.Contains("Never write a command's output yourself.", chat.SystemPrompt);
        Assert.Equal("string", chat.Tools.Single(tool => tool.Name == "byo").Schema["properties"]!["command"]!["type"]!.GetValue<string>());

        asked.Clear();
        _engine.Reply(Call("byo", new { command = "byo factory board search --text \"login page\"   --root 'C:\\some folder'" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Call("byo", new { command = "fail --id US-9" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Call("byo", new { command = "factory board search | findstr login" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Call("byo", new { command = "flood" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Call("byo", new { command = "quiet" }), Done(LocalFinishReason.ToolCalls));
        _engine.Reply(Text("US-4 is in progress."), Done());
        await Run("allow");

        // The user approves the command as the model wrote it, on one line.
        Assert.Equal(["byo factory board search --text \"login page\" --root 'C:\\some folder'", "byo fail --id US-9",
            "byo factory board search | findstr login", "byo flood", "byo quiet"], asked);
        var results = _engine.Chats[1].Turns.Skip(1).Select(turn => Assert.Single(turn.ToolResults).Text).ToArray();
        // BYO runs in the workspace with the model's arguments, no input to wait on, and the mark of an agent's command.
        Assert.Equal(string.Join('\n',
            $"directory={_workspace}", "agent=local", "input=none", "US-4 Checkout: In Progress — café",
            "[0] factory", "[1] board", "[2] search", "[3] --text", "[4] login page", "[5] --root", @"[6] C:\some folder"), results[0]);
        // A failed command gives the model what it printed and its exit code.
        Assert.Equal("Error: Board item 'US-9' was not found.\n[The command ended with exit code 3.]", results[1]);
        Assert.StartsWith("Error: '|' is shell syntax", results[2]);
        Assert.DoesNotContain("findstr", File.ReadAllText(calls));
        // Output is sized for the model's context window.
        Assert.Equal(new string('x', 40_000) + "\n[The output was cut short.]", results[3]);
        Assert.Equal("(the command printed nothing)", results[4]);
        Assert.EndsWith("US-4 is in progress.", output.ToString());
        Assert.Contains("Tool: byo fail --id US-9", activity);
        Assert.Contains("Tool failed: byo fail --id US-9", activity);
        Assert.DoesNotContain(activity, line => line.Contains("café"));

        // A stopped turn stops the command, and whatever it started.
        var tool = LocalByoTool.Create(_workspace, () => 4000);
        using var stopping = new CancellationTokenSource();
        var hanging = tool.InvokeAsync(new JsonObject { ["command"] = "hang" }, stopping.Token);
        var pidFile = Path.Combine(_workspace, "hang.pid");
        while (!File.Exists(pidFile) || new FileInfo(pidFile).Length == 0)
        {
            await Task.Delay(50, timeout.Token);
        }

        var pid = int.Parse(File.ReadAllText(pidFile));
        await stopping.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging);
        try
        {
            using var hung = System.Diagnostics.Process.GetProcessById(pid);
            Assert.True(hung.WaitForExit(10_000));
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }

    [Fact]
    public async Task Cli_ShouldListAndDownloadModelsAndRunAnAgentOnTheLocalTool()
    {
        using var console = new ConsoleScope(width: 200);
        async Task<int> Byo(params string[] arguments)
        {
            var parsed = CommandsRouter.BuildRootCommand().Parse(arguments);
            Assert.Empty(parsed.Errors);
            return await parsed.InvokeAsync();
        }

        Assert.Equal(0, await Byo("agents", "model", "list", "--harness", "local"));
        Assert.Contains("Models offered by Foundry Local", console.Output);
        Assert.Contains("not downloaded, 5.7 GB, CPU, 40K context", console.Output);

        // Downloads are a command of their own, never a side effect of a run.
        Assert.Equal(0, await Byo("agents", "model", "download", "--model", "qwen3-8b"));
        Assert.Equal(["qwen3-8b"], _engine.Downloads);
        Assert.Contains("Downloading qwen3-8b: 50%", console.Output);
        Assert.Contains("Model 'qwen3-8b' is downloaded.", console.Output);
        await Byo("agents", "model", "download", "--model", "gpt-5");
        Assert.Contains("There is no local model 'gpt-5'", console.Output);
        await Byo("agents", "model", "download");
        Assert.Contains("Supply --model", console.Output);

        Assert.Equal(0, await Byo("agents", "set", "--name", "local-helper", "--description", "Answers on this machine.", "--harness", "local", "--model", "qwen3-8b"));
        SettingsService.Update("System:Agents:local-helper:Directory", _workspace);
        SettingsService.Update("System:Agents:Timeout", "30");

        // Every run names its tool and model, even for an agent that was saved with them.
        Assert.Equal(1, await Byo("run", "agent", "--name", "local-helper", "--task", "Answer locally."));
        Assert.Contains("Missing required parameter(s): --harness, --model.", console.Output);
        Assert.Empty(_engine.Chats);

        _engine.Reply(Text("Local answer."), Done(usage: new LocalTokenUsage(1200, 50)));
        Assert.Equal(0, await Byo("run", "agent", "--name", "local-helper", "--task", "Answer locally.", "--harness", "local", "--model", "qwen3-8b"));
        Assert.Contains("Local answer.", console.Output);
        Assert.DoesNotContain("Failed after", console.Output[console.Output.LastIndexOf("Agent added", StringComparison.Ordinal)..]);
        Assert.Equal("qwen3-8b", Assert.Single(_engine.Chats).Model);
        // The run output ends with what the run used, on a line of its own after the answer.
        Assert.Contains("Local answer.\nRun: 1 turn · 1,250 tokens (1,200 in, 50 out) · $0.00 · ", console.Output.ReplaceLineEndings("\n"));

        // A cost budget is checked against the local agent's own report: it never costs anything.
        SettingsService.Update("System:Agents:MaxCostUsd", "0.01");
        _engine.Reply(Text("Free."), Done(usage: new LocalTokenUsage(10, 2)));
        Assert.Equal(0, await Byo("run", "agent", "--name", "local-helper", "--task", "Answer again.", "--harness", "local", "--model", "qwen3-8b"));
        Assert.DoesNotContain("was not checked", console.Output);
        Assert.DoesNotContain("over its budget", console.Output);

        // A turn budget stops the run as the agent begins the turn after the limit, and the run fails saying why.
        SettingsService.Update("System:Agents:local-helper:MaxTurns", "1");
        File.WriteAllText(Path.Combine(_workspace, "notes.md"), "Notes.");
        _engine.Reply(Call("read_file", new { path = "notes.md" }), Done(LocalFinishReason.ToolCalls, new LocalTokenUsage(300, 20)));
        _engine.Reply(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return [];
        });
        Assert.Equal(1, await Byo("run", "agent", "--name", "local-helper", "--task", "Read the notes.", "--harness", "local", "--model", "qwen3-8b"));
        var stopped = console.Output[(console.Output.LastIndexOf("Free.", StringComparison.Ordinal) + "Free.".Length)..];
        Assert.Contains("Run: 1 turn · 320 tokens (300 in, 20 out) · $0.00 · ", stopped);
        Assert.Contains("BYO stopped the agent: turn 2 began and 'System:Agents:local-helper:MaxTurns' allows 1 turn.", stopped);
        Assert.Contains("Failed after", stopped);
    }

    private static ComposedAgent Compose(string name, string description, string instructions) => new()
    {
        Name = name,
        Description = description,
        Lineage = [new Agent { Name = name, Description = description, Instructions = instructions }],
        McpServers = new Dictionary<string, McpServerConfiguration>()
    };

    private string CreatePackage(string name, string description, string hubBody)
    {
        var directory = Path.Combine(_storage.Root, "packages", name);
        Directory.CreateDirectory(Path.Combine(directory, "playbooks"));
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\ndescription: {description}\n---\n\n{hubBody}\n");
        File.WriteAllText(Path.Combine(directory, "playbooks", "checks.md"), "Checks.");
        return directory;
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static LocalChatUpdate Text(string value) => new LocalChatUpdate.Text(value);

    private static LocalChatUpdate Reasoning(string value) => new LocalChatUpdate.Reasoning(value);

    private static LocalChatUpdate Call(string name, object arguments) =>
        new LocalChatUpdate.ToolCall($"call_{Guid.NewGuid():N}", name, JsonSerializer.Serialize(arguments));

    private static LocalChatUpdate Done(LocalFinishReason reason = LocalFinishReason.Stop, LocalTokenUsage? usage = null) =>
        new LocalChatUpdate.Finished(reason, usage);

    /// <summary>Builds a stand-in for the BYO CLI that reports how it was started, and fails, floods or hangs on request.</summary>
    private async Task<string> BuildFakeByoAsync(CancellationToken cancellationToken)
    {
        var source = Path.Combine(_storage.Root, "fake-byo.cs");
        File.WriteAllText(source, FakeByoSource);
        var outputDirectory = Path.Combine(_storage.Root, "fake-byo-bin");
        using var build = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            ArgumentList = { "build", source, "--output", outputDirectory, "--nologo", "--verbosity", "quiet" },
            WorkingDirectory = _storage.Root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        })!;
        var output = build.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = build.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await build.WaitForExitAsync(cancellationToken);
            Assert.True(build.ExitCode == 0, await output + await error);
        }
        finally
        {
            if (!build.HasExited) build.Kill(entireProcessTree: true);
        }

        return Path.Combine(outputDirectory, "fake-byo.dll");
    }

    private const string FakeByoSource = """
        #:property TargetFramework=net10.0
        #:property PublishAot=false
        using System;
        using System.IO;
        using System.Threading;

        // As BYO does when the local agent's tool asks for UTF-8; otherwise the console's code page loses "—" and "é".
        if (Environment.GetEnvironmentVariable("BYO_OUTPUT_ENCODING") == "utf-8")
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
        }

        File.AppendAllText("byo-calls.txt", string.Join(" ", args) + "\n");
        switch (args[0])
        {
            case "fail":
                Console.Error.WriteLine("Board item 'US-9' was not found.");
                return 3;
            case "flood":
                Console.Write(new string('x', 100_000));
                return 0;
            case "quiet":
                return 0;
            case "hang":
                File.WriteAllText("hang.pid", Environment.ProcessId.ToString());
                Thread.Sleep(Timeout.Infinite);
                return 0;
        }

        Console.WriteLine($"directory={Environment.CurrentDirectory}");
        Console.WriteLine($"agent={Environment.GetEnvironmentVariable("BYO_AGENT_RUN")}");
        Console.WriteLine($"input={(Console.In.ReadLine() == null ? "none" : "some")}");
        Console.WriteLine("\u001b[32mUS-4 Checkout\u001b[0m: In Progress — café");
        for (var index = 0; index < args.Length; index++)
        {
            Console.WriteLine($"[{index}] {args[index]}");
        }

        return 0;
        """;

    public void Dispose()
    {
        AgentService.LocalEngineFactory = _originalFactory;
        LocalByoTool.Invocation = _originalByoInvocation;
        _storage.Dispose();
    }

    /// <summary>What the agent sent the model in one round: a user message, or the results of the tools the model asked for.</summary>
    private sealed record FakeTurn(string? UserMessage, IReadOnlyList<LocalToolResult> ToolResults);

    /// <summary>
    /// A stand-in for the model engine: offers three models, and answers each round of a conversation with the next
    /// scripted reply.
    /// </summary>
    private sealed class FakeEngine : ILocalModelEngine
    {
        private readonly Queue<Func<FakeTurn, CancellationToken, Task<LocalChatUpdate[]>>> _replies = new();

        public IReadOnlyList<LocalModel> Models { get; set; } =
        [
            new("qwen3-4b", "downloaded, 2.7 GB, CPU, 40K context", true, 40960, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)),
            new("phi-4-mini", "downloaded, 4.8 GB, CPU, 128K context", true, 131072, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)),
            new("qwen3-8b", "not downloaded, 5.7 GB, CPU, 40K context", false, 40960)
        ];

        public Exception? ListFailure { get; set; }

        public Exception? StartFailure { get; set; }

        public List<FakeChat> Chats { get; } = [];

        public List<string> Downloads { get; } = [];

        public int Disposals { get; private set; }

        public void Reply(params LocalChatUpdate[] updates) => Reply((_, _) => Task.FromResult(updates));

        public void Reply(Func<FakeTurn, CancellationToken, Task<LocalChatUpdate[]>> reply) => _replies.Enqueue(reply);

        public Task<IReadOnlyList<LocalModel>> ListModelsAsync(CancellationToken cancellationToken) =>
            ListFailure != null ? Task.FromException<IReadOnlyList<LocalModel>>(ListFailure) : Task.FromResult(Models);

        public Task DownloadAsync(string model, Action<float> reportProgress, CancellationToken cancellationToken)
        {
            if (Models.All(item => item.Id != model))
            {
                throw new ArgumentException($"There is no local model '{model}' that supports tools.");
            }

            Downloads.Add(model);
            foreach (var percent in new[] { 0f, 50f, 100f })
            {
                reportProgress(percent);
            }

            Models = Models.Select(item => item.Id == model ? item with { IsDownloaded = true, DownloadedAt = DateTime.UtcNow } : item).ToArray();
            return Task.CompletedTask;
        }

        public Task<ILocalChat> StartChatAsync(string model, string systemPrompt, IReadOnlyList<LocalToolDefinition> tools, CancellationToken cancellationToken)
        {
            if (StartFailure != null)
            {
                return Task.FromException<ILocalChat>(StartFailure);
            }

            var chat = new FakeChat(model, systemPrompt, tools, _replies);
            Chats.Add(chat);
            return Task.FromResult<ILocalChat>(chat);
        }

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeChat(string model, string systemPrompt, IReadOnlyList<LocalToolDefinition> tools,
        Queue<Func<FakeTurn, CancellationToken, Task<LocalChatUpdate[]>>> replies) : ILocalChat
    {
        public string Model { get; } = model;

        public string SystemPrompt { get; } = systemPrompt;

        public IReadOnlyList<LocalToolDefinition> Tools { get; } = tools;

        public List<FakeTurn> Turns { get; } = [];

        /// <summary>The tool calls the scripted replies made, in order.</summary>
        public List<LocalChatUpdate.ToolCall> Calls { get; } = [];

        public bool IsDisposed { get; private set; }

        public async IAsyncEnumerable<LocalChatUpdate> SendAsync(string? userMessage, IReadOnlyList<LocalToolResult> toolResults,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var turn = new FakeTurn(userMessage, toolResults);
            Turns.Add(turn);
            foreach (var update in await replies.Dequeue()(turn, cancellationToken))
            {
                if (update is LocalChatUpdate.ToolCall call)
                {
                    Calls.Add(call);
                }

                yield return update;
            }
        }

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
