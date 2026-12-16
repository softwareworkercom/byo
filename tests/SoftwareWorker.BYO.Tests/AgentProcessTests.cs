using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

public sealed class AgentProcessTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);

    [Fact]
    public async Task Run_ShouldUseRealAcpProcessAndRelayConfiguredMcpWithPackagesAndPermissions()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var fixture = await BuildFixtureAsync(timeout.Token);
        var workspace = Path.Combine(_storage.Root, "workspace with spaces");
        var serverDirectory = Path.Combine(_storage.Root, "server directory");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(serverDirectory);
        const string credential = "not-a-real-acp-test-credential";
        SecretsService.Update("Agent:Process", credential);
        McpService.Update("stdio", new McpServerConfiguration
        {
            Command = "dotnet", Args = [fixture, "mcp", "argument with spaces"], WorkingDirectory = serverDirectory,
            Env = new() { ["BYO_AGENT_SETTING"] = "configured-value" }, EnvSecrets = new() { ["BYO_AGENT_TOKEN"] = "Agent:Process" }
        });
        McpService.Update("remote", new McpServerConfiguration
        {
            Type = McpTransportType.Http, Url = "https://example.com/mcp", HeaderSecrets = new() { ["Authorization"] = "Agent:Process" }
        });
        McpService.Update("legacy", new McpServerConfiguration { Type = McpTransportType.Sse, Url = "https://example.com/sse" });
        TestSecrets.ApproveMcpServers();
        var output = new StringBuilder();
        var activities = new List<string>();
        var permissionCount = 0;
        var everything = AgentService.ReadPackage(CreatePackage("everything", "Uses everything", "Read playbooks/checks.md before releasing."));
        everything.McpServers = [Agent.All];
        everything.Runtime = new AgentRuntime { Tool = "copilot", Command = "dotnet", Args = [fixture, "agent", serverDirectory] };
        var package = AgentService.Install(everything).DirectoryPath!;
        var agent = AgentService.Compose("everything");
        var target = AgentService.ResolveRuntime(agent);

        await AgentService.RunAsync(target, agent, "Original prompt [literal]", workspace, "test-login", null, text => output.Append(text), activities.Add,
            (request, _) =>
            {
                permissionCount++;
                Assert.Equal("tool-1", request.GetProperty("toolCall").GetProperty("toolCallId").GetString());
                return Task.FromResult<string?>("allow-once");
            }, timeout.Token);

        var lines = output.ToString().Split('\n', 2);
        using var report = JsonDocument.Parse(lines[0]);
        var result = report.RootElement;
        Assert.True(result.GetProperty("authenticated").GetBoolean());
        Assert.True(result.GetProperty("mcpVerified").GetBoolean());
        Assert.True(result.GetProperty("unknownMethodRejected").GetBoolean());
        Assert.Equal(workspace, result.GetProperty("cwd").GetString());
        Assert.Equal(3, result.GetProperty("mcpCount").GetInt32());
        var prompt = result.GetProperty("prompt");
        Assert.Equal(2, prompt.GetArrayLength());
        var role = prompt[0].GetProperty("text").GetString();
        Assert.StartsWith("You are acting as the BYO agent 'everything'", role);
        Assert.Contains("Read playbooks/checks.md before releasing.", role);
        Assert.Contains(package, role);
        Assert.Equal("Original prompt [literal]", prompt[1].GetProperty("text").GetString());
        Assert.Equal(package, result.GetProperty("additionalDirectory").GetString());
        Assert.Equal("Complete [literal].", lines[1]);
        Assert.Equal(1, permissionCount);
        Assert.Contains(activities, message => message.Contains("3 BYO MCP server(s) and 1 agent package(s)"));
        Assert.DoesNotContain(credential, output.ToString() + string.Join('\n', activities) + console.Output + console.SystemOutput);
        Assert.DoesNotContain(credential, File.ReadAllText(McpService.McpFilePath));
        Assert.DoesNotContain(credential, File.ReadAllText(_storage.SecretsFilePath));
        Assert.Null(Environment.GetEnvironmentVariable("BYO_AGENT_TOKEN"));

        // 'byo run agent' finds the agent by name in any bookmark, composes it from its base, launches its stored
        // runtime, and takes everything else from the System:Agents settings.
        var promptFile = Path.Combine(_storage.Root, "prompt with spaces.md");
        File.WriteAllText(promptFile, "Review prompt-gamma.");
        var launcher = "dotnet";
        string[] launcherArguments = [fixture, "agent", serverDirectory];
        if (OperatingSystem.IsWindows())
        {
            launcher = Path.Combine(_storage.Root, "agent fixture.cmd");
            File.WriteAllText(launcher, $"@echo off\ndotnet \"{fixture}\" %*\n");
            launcherArguments = ["agent", serverDirectory];
        }
        AgentService.Install(new Agent
        {
            Name = "team-base", Description = "Team defaults", Instructions = "Apply base-rubric-alpha.", McpServers = [Agent.All]
        });
        var reviewer = AgentService.ReadPackage(CreatePackage("release-reviewer", "Reviews releases", "Apply leaf-checklist-beta."));
        reviewer.Bookmark = "Release";
        reviewer.Extends = "team-base";
        reviewer.Runtime = new AgentRuntime { Tool = "copilot", Command = launcher, Args = [.. launcherArguments], Model = "fast-model" };
        AgentService.Install(reviewer);
        SettingsService.Update("System:Agents:release-reviewer:PromptFile", promptFile);
        SettingsService.Update("System:Agents:release-reviewer:Directory", workspace);
        SettingsService.Update("System:Agents:release-reviewer:Auth", "test-login");
        SettingsService.Update("System:Agents:Permissions", "allow");
        SettingsService.Update("System:Agents:Timeout", "30");
        // --task is the request for this run, so it replaces the PromptFile setting, which stays the default for runs without one.
        // The agent's runtime is for copilot, so naming copilot keeps the agent's own launcher (the fixture).
        var agentRun = CommandsRouter.BuildRootCommand().Parse(["run", "agent", "--name", "release-reviewer", "--task", "Review task-delta.",
            "--harness", "copilot", "--model", "fast-model"]);
        Assert.Empty(agentRun.Errors);
        Assert.Equal(0, await agentRun.InvokeAsync());
        var agentOutput = console.Output;
        Assert.Contains("base-rubric-alpha", agentOutput);
        Assert.True(agentOutput.IndexOf("base-rubric-alpha", StringComparison.Ordinal) < agentOutput.LastIndexOf("leaf-checklist-beta", StringComparison.Ordinal));
        Assert.True(agentOutput.LastIndexOf("leaf-checklist-beta", StringComparison.Ordinal) < agentOutput.LastIndexOf("task-delta", StringComparison.Ordinal));
        Assert.DoesNotContain("prompt-gamma", agentOutput);
        Assert.Contains("Complete [literal].", agentOutput);
        // The saved model was selected through the session config option before the prompt; whitespace is removed
        // because the console wraps the long report line.
        Assert.Contains("\"selectedModel\":\"fast-model\"", System.Text.RegularExpressions.Regex.Replace(agentOutput, @"\s+", string.Empty));
        Assert.Contains("Completed in", agentOutput);
        Assert.DoesNotContain("Failed after", agentOutput);
        // The run output ends with what the agent reported: tokens with its answer, cost in its usage update.
        Assert.Contains("Run: 1 turn · 1,500 tokens (1,000 in, 200 out, 300 cached) · $0.0123 · ", agentOutput);
        Assert.DoesNotContain(credential, agentOutput + console.SystemOutput);
    }

    [Fact]
    public async Task Run_ShouldFailOnUnsupportedVersionAbnormalStopRpcErrorDisconnectAndCancellation()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var fixture = await BuildFixtureAsync(timeout.Token);
        var output = new StringBuilder();
        var activity = new List<string>();
        var agent = new ComposedAgent
        {
            Name = "fixture", Description = "Fixture", Lineage = [], McpServers = new Dictionary<string, McpServerConfiguration>()
        };
        async Task Run(string scenario, CancellationToken token) => await AgentService.RunAsync(
            AgentService.ResolveTool("copilot", "dotnet", [fixture, scenario]), agent, "Prompt", _storage.Root, null, null,
            text => output.Append(text), activity.Add, (_, _) => Task.FromResult<string?>(null), token);

        await Assert.ThrowsAsync<NotSupportedException>(() => Run("bad-version", timeout.Token));
        Assert.Contains("max_tokens", (await Assert.ThrowsAsync<InvalidOperationException>(() => Run("bad-stop", timeout.Token))).Message);
        Assert.Contains("test failure", (await Assert.ThrowsAsync<InvalidOperationException>(() => Run("rpc-error", timeout.Token))).Message);
        await Assert.ThrowsAsync<EndOfStreamException>(() => Run("disconnect", timeout.Token));
        var cancelledFile = Path.Combine(_storage.Root, "cancelled.txt");
        using var cancelRun = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("wait-for-cancel", cancelRun.Token));
        Assert.Equal("cancelled", await File.ReadAllTextAsync(cancelledFile, timeout.Token));

        // A cost budget stops an agent that reports more, and the agent ends its turn when asked to.
        File.Delete(cancelledFile);
        var meter = new AgentRunMeter(new AgentRunBudget(MaxCostUsd: 0.25m));
        var overBudget = await Assert.ThrowsAsync<AgentBudgetExceededException>(() => AgentService.RunAsync(
            AgentService.ResolveTool("copilot", "dotnet", [fixture, "spend"]), agent, "Prompt", _storage.Root, null, null,
            text => output.Append(text), activity.Add, (_, _) => Task.FromResult<string?>(null), timeout.Token, meter));
        Assert.Equal("BYO stopped the agent: the agent reported a cost of $0.50 and 'MaxCostUsd' allows $0.25.", overBudget.Message);
        Assert.Equal("cancelled", await File.ReadAllTextAsync(cancelledFile, timeout.Token));
        Assert.Equal(new AgentCost(0.5m, "USD"), meter.Cost);
    }

    [Fact]
    public async Task Models_ShouldBeListedAndSelectedWithConfigOptionsAndTheEarlierModelsProtocol()
    {
        using var console = new ConsoleScope(width: 300);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var fixture = await BuildFixtureAsync(timeout.Token);
        var activity = new List<string>();
        AgentTool Launcher(string role) => AgentService.ResolveTool("copilot", "dotnet", [fixture, role]);
        Task<IReadOnlyList<AgentModel>> List(string role) => AgentService.ListModelsAsync(Launcher(role), _storage.Root, null, activity.Add, timeout.Token);
        var agent = new ComposedAgent
        {
            Name = "modeler", Description = "Models", Lineage = [], McpServers = new Dictionary<string, McpServerConfiguration>()
        };
        async Task<JsonElement> Run(string role, string model)
        {
            var output = new StringBuilder();
            await AgentService.RunAsync(Launcher(role), agent, "Prompt", _storage.Root, null, model, text => output.Append(text), activity.Add,
                (_, _) => Task.FromResult<string?>("allow-once"), timeout.Token);
            return JsonDocument.Parse(output.ToString().Split('\n')[0]).RootElement.Clone();
        }

        // Session config options: the select option with category "model", grouped; the "mode" option is not a model.
        var configured = await List("models");
        Assert.Equal(["balanced", "fast-model"], configured.Select(model => model.Id));
        Assert.Equal(new AgentModel("fast-model", "Fast", "Quick answers", false), configured[1]);
        Assert.True(configured[0].IsCurrent);

        // The earlier protocol's "models" object lists the same models.
        Assert.Equal(configured, await List("legacy-models"));
        Assert.Empty(await List("no-models"));

        Assert.Equal("fast-model", (await Run("legacy-models", "fast-model")).GetProperty("selectedModel").GetString());
        Assert.Equal(JsonValueKind.Null, (await Run("models", "balanced")).GetProperty("selectedModel").ValueKind);
        Assert.Contains("fast-model", (await Assert.ThrowsAsync<ArgumentException>(() => Run("models", "missing"))).Message);
        await Assert.ThrowsAsync<NotSupportedException>(() => Run("no-models", "fast-model"));

        // 'byo agents model list --name' asks the agent's own runtime.
        AgentService.Install(new Agent
        {
            Name = "modeler", Description = "Models",
            Runtime = new AgentRuntime { Command = "dotnet", Args = [fixture, "models"] }
        });
        var listing = CommandsRouter.BuildRootCommand().Parse(["agents", "model", "list", "--name", "modeler"]);
        Assert.Empty(listing.Errors);
        Assert.Equal(0, await listing.InvokeAsync());
        Assert.Contains("fast-model", console.Output);
        Assert.Contains("Quick answers", console.Output);
    }

    [Fact]
    public async Task Run_ShouldUseTheAutonomousModeOnlyWhenAllowedAndReadTheCostFromTheCostCommand()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var fixture = await BuildFixtureAsync(timeout.Token);
        var agent = new ComposedAgent
        {
            Name = "spender", Description = "Spends", Lineage = [], McpServers = new Dictionary<string, McpServerConfiguration>()
        };
        // ResolveTool keeps the copilot tool's autopilot mode and /usage command with the fixture as its launcher.
        var launcher = AgentService.ResolveTool("copilot", "dotnet", [fixture, "usage"]);
        async Task<(JsonElement Report, string Output, List<string> Activity, AgentRunMeter Meter)> Run(bool autonomous)
        {
            var output = new StringBuilder();
            var activity = new List<string>();
            var meter = new AgentRunMeter();
            await AgentService.RunAsync(launcher, agent, "Prompt", _storage.Root, null, null, text => output.Append(text), activity.Add,
                (_, _) => Task.FromResult<string?>("allow-once"), timeout.Token, meter, autonomous);
            return (JsonDocument.Parse(output.ToString().Split('\n')[0]).RootElement.Clone(), output.ToString(), activity, meter);
        }

        // Under the allow policy the session works in the tool's autopilot mode, matched by the end of its URI ID.
        var allowed = await Run(autonomous: true);
        Assert.Equal("https://example.test/session-modes#autopilot", allowed.Report.GetProperty("selectedMode").GetString());
        Assert.Contains("Using GitHub Copilot's Autopilot mode: every operation is allowed, so it works without asking.", allowed.Activity);

        // The agent reported no cost over ACP, so BYO asked /usage when the prompt ended; the answer reached only the meter.
        Assert.Equal(new AgentCost(0.18m, "AI Credits"), allowed.Meter.Cost);
        Assert.DoesNotContain("AI Credits", allowed.Output);
        Assert.Equal(1_500, allowed.Meter.Tokens!.Total);
        Assert.Contains(" · 0.18 AI Credits · ", allowed.Meter.Summarize());

        // Other policies keep the agent's own mode, so it asks and BYO's policy answers.
        var prompted = await Run(autonomous: false);
        Assert.Equal(JsonValueKind.Null, prompted.Report.GetProperty("selectedMode").ValueKind);
        Assert.DoesNotContain(prompted.Activity, line => line.Contains("Autopilot", StringComparison.Ordinal));
        Assert.Equal(new AgentCost(0.18m, "AI Credits"), prompted.Meter.Cost);
    }

    private string CreatePackage(string name, string description, string hubBody)
    {
        var directory = Path.Combine(_storage.Root, "packages", name);
        Directory.CreateDirectory(Path.Combine(directory, "playbooks"));
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\ndescription: {description}\n---\n\n{hubBody}\n");
        File.WriteAllText(Path.Combine(directory, "playbooks", "checks.md"), "Checks.");
        return directory;
    }

    private async Task<string> BuildFixtureAsync(CancellationToken cancellationToken)
    {
        var source = Path.Combine(_storage.Root, "acp-fixture.cs");
        File.WriteAllText(source, FixtureSource);
        var outputDirectory = Path.Combine(_storage.Root, "fixture-bin");
        var buildInfo = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { "build", source, "--output", outputDirectory, "--nologo", "--verbosity", "quiet" },
            WorkingDirectory = _storage.Root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        using var build = Process.Start(buildInfo)!;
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
        return Path.Combine(outputDirectory, "acp-fixture.dll");
    }

    private const string FixtureSource = """"
        #:property TargetFramework=net10.0
        #:property PublishAot=false
        using System;
        using System.Diagnostics;
        using System.IO;
        using System.Linq;
        using System.Text.Json;
        using System.Threading;
        using System.Threading.Tasks;

        var role = args[0];
        JsonElement session = default;
        JsonElement prompt = default;
        JsonElement promptId = default;
        bool authenticated = false, mcpVerified = false, unknownMethodRejected = false;
        string? selectedModel = null;
        string? selectedMode = null;
        string? line;
        while ((line = Console.ReadLine()) != null)
        {
            using var document = JsonDocument.Parse(line);
            var request = document.RootElement;
            if (!request.TryGetProperty("method", out var method))
            {
                if (request.GetProperty("id").GetString() == "unknown")
                {
                    unknownMethodRejected = request.GetProperty("error").GetProperty("code").GetInt32() == -32601;
                    continue;
                }
                Require(request.GetProperty("result").GetProperty("outcome").GetProperty("optionId").GetString() == "allow-once", "permission selection");
                // As Copilot does, the "usage" role reports no cost over ACP: only its /usage command states it.
                if (role != "usage") Usage(0.0123m);
                Update(JsonSerializer.Serialize(new
                {
                    authenticated, mcpVerified, unknownMethodRejected,
                    cwd = session.GetProperty("cwd").GetString(),
                    mcpCount = session.GetProperty("mcpServers").GetArrayLength(),
                    additionalDirectory = session.TryGetProperty("additionalDirectories", out var directories) ? directories[0].GetString() : null,
                    selectedModel,
                    selectedMode,
                    prompt
                }) + "\n");
                Update("Complete [literal].");
                Reply(promptId, new { stopReason = "end_turn", usage = new { totalTokens = 1500, inputTokens = 1000, outputTokens = 200, cachedReadTokens = 300 } });
                continue;
            }
            var name = method.GetString();
            if (name == "session/cancel")
            {
                File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "cancelled.txt"), "cancelled");
                Reply(promptId, new { stopReason = "cancelled" });
                continue;
            }
            if (!request.TryGetProperty("id", out var id)) continue;
            if (role == "mcp")
            {
                object result = name switch
                {
                    "initialize" => new { protocolVersion = "2025-11-25", capabilities = new { tools = new { } }, serverInfo = new { name = "test", version = "1" } },
                    "tools/list" => new { tools = new[] { new { name = "inspect", description = "Inspect launch", inputSchema = new { type = "object" } } } },
                    _ => new
                    {
                        secret = Environment.GetEnvironmentVariable("BYO_AGENT_TOKEN"),
                        setting = Environment.GetEnvironmentVariable("BYO_AGENT_SETTING"),
                        relayVariable = Environment.GetEnvironmentVariable("BYO_ACP_MCP_LAUNCH"),
                        directory = Environment.CurrentDirectory, argument = args[1]
                    }
                };
                Reply(id, result);
                continue;
            }
            switch (name)
            {
                case "initialize":
                    Require(request.GetProperty("params").GetProperty("protocolVersion").GetInt32() == 1, "protocol version");
                    Reply(id, new
                    {
                        protocolVersion = role == "bad-version" ? 99 : 1,
                        agentCapabilities = new { mcpCapabilities = new { http = true, sse = true }, sessionCapabilities = new { additionalDirectories = new { } } },
                        authMethods = new[] { new { id = "test-login", name = "Test login" } }
                    });
                    break;
                case "authenticate":
                    authenticated = request.GetProperty("params").GetProperty("methodId").GetString() == "test-login";
                    Reply(id, new { });
                    break;
                case "session/new":
                    session = request.GetProperty("params").Clone();
                    if (role == "rpc-error")
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), error = new { code = -32000, message = "test failure" } }));
                        break;
                    }
                    if (role == "disconnect") return;
                    if (role == "agent")
                    {
                        Require(authenticated, "authentication");
                        var servers = session.GetProperty("mcpServers");
                        Require(servers.GetArrayLength() == 3, "server count");
                        Require(servers[1].GetProperty("type").GetString() == "http", "http transport");
                        // The agent is told where to reach the server and how to start it, never the credential itself.
                        Require(!session.GetRawText().Contains("not-a-real-acp-test-credential"), "no credential in session/new");
                        Require(servers[1].GetProperty("url").GetString()!.StartsWith("http://127.0.0.1:"), "http proxy");
                        Require(servers[1].GetProperty("headers")[0].GetProperty("name").GetString() == "X-BYO-Run-Token", "http proxy token");
                        Require(Environment.GetEnvironmentVariable("BYO_AGENT_RUN") == "copilot", "agent marker");
                        Require(servers[2].GetProperty("type").GetString() == "sse", "sse transport");
                        var server = servers[0];
                        var start = new ProcessStartInfo(server.GetProperty("command").GetString()!)
                        {
                            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
                        };
                        foreach (var argument in server.GetProperty("args").EnumerateArray()) start.ArgumentList.Add(argument.GetString()!);
                        foreach (var entry in server.GetProperty("env").EnumerateArray()) start.Environment[entry.GetProperty("name").GetString()!] = entry.GetProperty("value").GetString();
                        using var child = Process.Start(start)!;
                        var stderr = child.StandardError.ReadToEndAsync();
                        try
                        {
                            await child.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
                            using var init = JsonDocument.Parse((await child.StandardOutput.ReadLineAsync())!);
                            Require(init.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString() == "test", "MCP initialize");
                            await child.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
                            using var tools = JsonDocument.Parse((await child.StandardOutput.ReadLineAsync())!);
                            Require(tools.RootElement.GetProperty("result").GetProperty("tools")[0].GetProperty("name").GetString() == "inspect", "MCP discovery");
                            await child.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"inspect","arguments":{}}}""");
                            using var call = JsonDocument.Parse((await child.StandardOutput.ReadLineAsync())!);
                            var data = call.RootElement.GetProperty("result");
                            Require(data.GetProperty("secret").GetString() == "not-a-real-acp-test-credential", "stdio secret");
                            Require(data.GetProperty("setting").GetString() == "configured-value", "stdio environment");
                            Require(data.GetProperty("relayVariable").ValueKind == JsonValueKind.Null, "relay variable removed");
                            Require(data.GetProperty("directory").GetString() == args[1], "stdio working directory");
                            Require(data.GetProperty("argument").GetString() == "argument with spaces", "stdio arguments");
                            mcpVerified = true;
                            child.StandardInput.Close();
                            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                            await child.WaitForExitAsync(shutdown.Token);
                            Require(child.ExitCode == 0, "relay clean shutdown: " + await stderr);
                        }
                        finally
                        {
                            if (!child.HasExited) child.Kill(entireProcessTree: true);
                        }
                    }
                    if (role == "usage") Commands();
                    if (role == "legacy-models") Reply(id, new { sessionId = "test-session", models = new { currentModelId = "balanced", availableModels = new[] { new { modelId = "balanced", name = "Balanced", description = (string?)null }, new { modelId = "fast-model", name = "Fast", description = (string?)"Quick answers" } } } });
                    else if (role == "no-models") Reply(id, new { sessionId = "test-session" });
                    else Reply(id, new { sessionId = "test-session", configOptions = ConfigOptions() });
                    break;
                case "session/set_config_option":
                    var change = request.GetProperty("params");
                    var configId = change.GetProperty("configId").GetString();
                    Require(change.GetProperty("sessionId").GetString() == "test-session" && configId is "model" or "mode", "model or mode config option");
                    if (configId == "mode") selectedMode = change.GetProperty("value").GetString();
                    else selectedModel = change.GetProperty("value").GetString();
                    Reply(id, new { configOptions = ConfigOptions() });
                    break;
                case "session/set_model":
                    selectedModel = request.GetProperty("params").GetProperty("modelId").GetString();
                    Reply(id, new { });
                    break;
                case "session/prompt":
                    if (request.GetProperty("params").GetProperty("prompt")[0].GetProperty("text").GetString() == "/usage")
                    {
                        // Copilot's answer, which only BYO's run meter should see.
                        Update("Session Usage\n\nChanges: +0 -0\nRequests: 0.18 AI Credits (35s)\nTokens: input 1.0k, output 200");
                        Reply(id, new { stopReason = "end_turn", usage = new { totalTokens = 1, inputTokens = 1 } });
                        break;
                    }
                    promptId = id.Clone();
                    if (role == "wait-for-cancel") break;
                    if (role == "spend") { Usage(0.5m); break; }
                    if (role == "bad-stop") { Reply(id, new { stopReason = "max_tokens" }); break; }
                    prompt = request.GetProperty("params").GetProperty("prompt").Clone();
                    Console.WriteLine("""{"jsonrpc":"2.0","id":"unknown","method":"fs/read_text_file","params":{}}""");
                    Console.WriteLine("""{"jsonrpc":"2.0","id":"permission","method":"session/request_permission","params":{"sessionId":"test-session","toolCall":{"toolCallId":"tool-1","title":"Read file"},"options":[{"optionId":"allow-once","kind":"allow_once"}]}}""");
                    break;
            }
        }
        static object[] ConfigOptions() =>
        [
            new { id = "mode", name = "Mode", category = "mode", type = "select", currentValue = "ask", options = new object[]
            {
                new { value = "ask", name = "Ask" },
                new { value = "https://example.test/session-modes#autopilot", name = "Autopilot" }
            } },
            new { id = "model", name = "Model", category = "model", type = "select", currentValue = "balanced", options = new object[]
            {
                new { group = "general", name = "General", options = new object[] { new { value = "balanced", name = "Balanced" } } },
                new { group = "fast", name = "Fast", options = new object[] { new { value = "fast-model", name = "Fast", description = "Quick answers" } } }
            } }
        ];
        static void Commands() => Console.WriteLine(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", method = "session/update", @params = new
            {
                sessionId = "test-session", update = new
                {
                    sessionUpdate = "available_commands_update",
                    availableCommands = new[] { new { name = "compact", description = "Summarize" }, new { name = "usage", description = "Display session usage metrics and statistics" } }
                }
            }
        }));
        static void Reply(JsonElement id, object result) => Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), result }));
        static void Update(string text) => Console.WriteLine(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", method = "session/update", @params = new
            {
                sessionId = "test-session", update = new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text } }
            }
        }));
        // As Claude's adapter reports it: the context in use, the window, and the session's cost so far.
        static void Usage(decimal amount) => Console.WriteLine(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", method = "session/update", @params = new
            {
                sessionId = "test-session", update = new { sessionUpdate = "usage_update", used = 1500, size = 200000, cost = new { amount, currency = "USD" } }
            }
        }));
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException("Fixture verification failed: " + message); }
        """";

    public void Dispose() => _storage.Dispose();
}
