using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

/// <summary>
/// Running agents in the SDK's <see cref="AgentService"/>: resolving launchers from the tool catalog, building the
/// prompt and the MCP server list, and relaying local MCP servers. End-to-end runs are in <see cref="AgentProcessTests"/>.
/// </summary>
public sealed class AgentServiceRunTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);

    [Fact]
    public void Tools_ShouldResolveCatalogLaunchersAndOverrides()
    {
        Assert.All(AgentService.GetTools(), tool => Assert.Equal(tool, AgentService.ResolveTool(tool.Id.ToUpperInvariant())));
        Assert.Equal("claude-agent-acp", AgentService.ResolveTool("CLAUDE").Command);
        Assert.Equal(["--acp"], AgentService.ResolveTool("copilot").Arguments);
        Assert.Contains("claude", Assert.Throws<ArgumentException>(() => AgentService.ResolveTool("windsurf")).Message);
        Assert.Equal(new[] { "--stdio", "argument with spaces" },
            AgentService.ResolveTool("copilot", "custom-adapter", ["--stdio", "argument with spaces"]).Arguments);
        Assert.Empty(AgentService.ResolveTool("copilot", "custom-adapter").Arguments);
        Assert.Equal(["--custom"], AgentService.ResolveTool("copilot", arguments: ["--custom"]).Arguments);
    }

    [Theory]
    [InlineData("claude", "claude-agent-acp")]
    [InlineData("codex", "codex-acp")]
    [InlineData("copilot", "copilot", "--acp")]
    [InlineData("gemini", "gemini", "--acp")]
    [InlineData("qwen", "qwen", "--acp")]
    [InlineData("opencode", "opencode", "acp")]
    [InlineData("cline", "cline", "--acp")]
    [InlineData("augment", "auggie", "--acp")]
    [InlineData("amp", "amp-acp")]
    [InlineData("cursor", "cursor-agent", "acp")]
    [InlineData("devin", "devin", "acp")]
    [InlineData("droid", "droid", "exec", "--output-format", "acp-daemon")]
    [InlineData("goose", "goose", "acp")]
    [InlineData("junie", "junie", "--acp=true")]
    [InlineData("kilo", "kilo", "acp")]
    [InlineData("kimi", "kimi", "acp")]
    [InlineData("kiro", "kiro-cli", "acp")]
    [InlineData("mistral-vibe", "vibe-acp")]
    [InlineData("local", "byo")]
    public void Catalog_ShouldUseDocumentedAcpLaunchers(string id, string command, params string[] arguments)
    {
        var target = AgentService.ResolveTool(id);
        Assert.Equal(command, target.Command);
        Assert.Equal(arguments, target.Arguments);
    }

    [Fact]
    public void Runtime_ShouldUseTheComposedRuntimeUnlessTheToolSettingReplacesIt()
    {
        AgentService.Install(new Agent { Name = "team-base", Description = "Team defaults", Runtime = new AgentRuntime { Tool = "claude" } });
        AgentService.Install(new Agent { Name = "inherits", Description = "Inherits the runtime", Extends = "team-base" });
        AgentService.Install(new Agent
        {
            Name = "adapter-agent", Description = "Custom adapter", Runtime = new AgentRuntime { Command = "my-adapter", Args = ["--stdio"] }
        });
        AgentService.Install(new Agent
        {
            Name = "tuned", Description = "Tool with arguments",
            Runtime = new AgentRuntime { Tool = "copilot", Command = "C:\\Tools\\copilot.cmd", Args = ["--acp", "--fast"] }
        });
        AgentService.Install(new Agent { Name = "portable", Description = "No runtime" });

        Assert.Equal("claude-agent-acp", AgentService.ResolveRuntime(AgentService.Compose("inherits")).Command);
        var adapter = AgentService.ResolveRuntime(AgentService.Compose("adapter-agent"));
        Assert.Equal(("adapter-agent", "my-adapter"), (adapter.Id, adapter.Command));
        Assert.Equal(["--stdio"], adapter.Arguments);
        var tuned = AgentService.ResolveRuntime(AgentService.Compose("tuned"));
        Assert.Equal("C:\\Tools\\copilot.cmd", tuned.Command);
        Assert.Equal(["--acp", "--fast"], tuned.Arguments);

        var replaced = AgentService.ResolveRuntime(AgentService.Compose("tuned"), "gemini");
        Assert.Equal("gemini", replaced.Command);
        Assert.Equal(["--acp"], replaced.Arguments);
        Assert.Contains("'portable' does not define a runtime", Assert.Throws<ArgumentException>(() => AgentService.ResolveRuntime(AgentService.Compose("portable"))).Message);
        Assert.Equal("codex-acp", AgentService.ResolveRuntime(AgentService.Compose("portable"), "codex").Command);
    }

    [Fact]
    public void Prompt_ShouldLeadWithTheAgentRoleAndLayeredInstructionsBeforeTheTask()
    {
        Agent[] lineage =
        [
            new() { Name = "team-base", Description = "Team defaults", Instructions = "Base rules." },
            new() { Name = "silent", Description = "No instructions of its own" },
            new() { Name = "release-reviewer", Description = "Reviews releases", Instructions = "Leaf rules." }
        ];

        var blocks = AgentService.BuildPrompt("The task", lineage);

        Assert.Equal(2, blocks.Count);
        Assert.All(blocks, block => Assert.Equal("text", block!["type"]!.GetValue<string>()));
        var role = blocks[0]!["text"]!.GetValue<string>();
        Assert.StartsWith("You are acting as the BYO agent 'release-reviewer': Reviews releases", role);
        Assert.True(role.IndexOf("Base rules.", StringComparison.Ordinal) < role.IndexOf("Leaf rules.", StringComparison.Ordinal));
        Assert.DoesNotContain("## Agent: silent", role);
        Assert.Equal("The task", blocks[1]!["text"]!.GetValue<string>());

        var bare = AgentService.BuildPrompt("The task", [new() { Name = "bare", Description = "Only a role" }]);
        Assert.Equal("You are acting as the BYO agent 'bare': Only a role", bare[0]!["text"]!.GetValue<string>());
        Assert.Single(AgentService.BuildPrompt("The task", []));
    }

    [Fact]
    public void Prompt_ShouldTellAPackagedAgentWhereItsSpokesAreAndHowToResolveHubPaths()
    {
        var installed = AgentService.Install(AgentService.ReadPackage(CreatePackage("agent-architect", "Designs agents.", "Load `playbooks/discovery.md`.")));
        var composed = AgentService.Compose("agent-architect");

        var role = AgentService.BuildPrompt("Design an agent.", composed.Lineage)[0]!["text"]!.GetValue<string>();

        Assert.Contains($"Hub-and-Spoke package in '{installed.DirectoryPath}'", role);
        Assert.Contains(".claude/agents/agent-architect/", role);
        Assert.Contains("Load `playbooks/discovery.md`.", role);
        Assert.Equal([installed.DirectoryPath!], AgentService.GetPackageDirectories(composed.Lineage));
    }

    [Fact]
    public async Task McpServers_ShouldGiveTheAgentReferencesInsteadOfCredentials()
    {
        using var console = new ConsoleScope();
        const string secret = "private-agent-test-credential";
        SecretsService.Update("Agent:Token", secret);
        McpService.Update("local", new McpServerConfiguration
        {
            Command = "test-server", Args = ["--stdio", "argument with spaces"], WorkingDirectory = _storage.Root,
            Env = new() { ["LEVEL"] = "warning" }, EnvSecrets = new() { ["TOKEN"] = "Agent:Token" }
        });
        McpService.Update("remote", new McpServerConfiguration
        {
            Type = McpTransportType.Http, Url = "https://example.com/mcp?tenant=one",
            HeaderSecrets = new() { ["Authorization"] = "Agent:Token" }
        });
        McpService.Update("legacy", new McpServerConfiguration { Type = McpTransportType.Sse, Url = "https://example.com/sse" });
        TestSecrets.ApproveMcpServers();
        var initialized = JsonSerializer.SerializeToElement(new { agentCapabilities = new { mcpCapabilities = new { http = true, sse = true } } });
        var credentials = new McpCredentialHost(proxyRemoteServers: true);

        var servers = AgentService.BuildMcpServers(McpService.GetList(), initialized, _storage.Root, credentials);

        // Nothing the agent is told holds the credential.
        Assert.DoesNotContain(secret, servers.ToJsonString());
        var local = servers[0]!;
        Assert.Equal("local", local["name"]!.GetValue<string>());
        Assert.True(Path.IsPathFullyQualified(local["command"]!.GetValue<string>()));
        Assert.Contains(AcpStdioBridge.Argument, local["args"]!.AsArray().Select(arg => arg!.GetValue<string>()));
        var environment = local["env"]!.AsArray().ToDictionary(item => item!["name"]!.GetValue<string>(), item => item!["value"]!.GetValue<string>());
        Assert.Equal([AcpStdioBridge.ConfigurationVariable], environment.Keys);

        // The relay redeems its ticket for what to start, and that is where the credential is.
        var ticket = JsonSerializer.Deserialize<AcpStdioBridge.Ticket>(environment[AcpStdioBridge.ConfigurationVariable])!;
        var launch = await AcpStdioBridge.RedeemAsync(ticket);
        Assert.Equal("test-server", launch.Command);
        Assert.Equal(["--stdio", "argument with spaces"], launch.Arguments);
        Assert.Equal(_storage.Root, launch.WorkingDirectory);
        Assert.Equal(secret, launch.Environment["TOKEN"]);
        Assert.Equal("warning", launch.Environment["LEVEL"]);

        // A remote server with secret headers is reached through a loopback proxy and a token made for the run.
        Assert.Equal("http", servers[1]!["type"]!.GetValue<string>());
        var proxied = new Uri(servers[1]!["url"]!.GetValue<string>());
        Assert.Equal(("127.0.0.1", "/mcp?tenant=one"), (proxied.Host, proxied.PathAndQuery));
        var header = Assert.Single(servers[1]!["headers"]!.AsArray());
        Assert.Equal(McpHeaderProxy.TokenHeader, header!["name"]!.GetValue<string>());
        Assert.Equal("sse", servers[2]!["type"]!.GetValue<string>());
        Assert.Equal("https://example.com/sse", servers[2]!["url"]!.GetValue<string>());
        Assert.DoesNotContain(secret, File.ReadAllText(McpService.McpFilePath));
        Assert.DoesNotContain(secret, File.ReadAllText(_storage.SecretsFilePath));
        Assert.DoesNotContain(secret, console.Output + console.SystemOutput);

        // A grant that was never given is refused, and so is every grant once the run has ended.
        Assert.Contains("not part of a running agent",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => AcpStdioBridge.RedeemAsync(ticket with { Grant = "never-given" }))).Message);
        await credentials.DisposeAsync();
        var patience = AcpStdioBridge.ConnectTimeoutMilliseconds;
        AcpStdioBridge.ConnectTimeoutMilliseconds = 300;
        try
        {
            Assert.Contains("has ended", (await Assert.ThrowsAsync<InvalidOperationException>(() => AcpStdioBridge.RedeemAsync(ticket))).Message);
        }
        finally
        {
            AcpStdioBridge.ConnectTimeoutMilliseconds = patience;
        }
    }

    [Fact]
    public async Task McpServers_ShouldAnswerAGrantOnlyForByoItself()
    {
        SecretsService.Update("Agent:Token", "private-agent-test-credential");
        var server = new McpServerConfiguration { Command = "test-server", EnvSecrets = new() { ["TOKEN"] = "Agent:Token" } };
        TestSecrets.Approve(server);
        await using var credentials = new McpCredentialHost(proxyRemoteServers: true);
        var servers = AgentService.BuildMcpServers(new Dictionary<string, McpServerConfiguration> { ["local"] = server },
            JsonSerializer.SerializeToElement(new { }), _storage.Root, credentials);
        var ticket = JsonSerializer.Deserialize<AcpStdioBridge.Ticket>(servers[0]!["env"]![0]!["value"]!.GetValue<string>())!;

        // A program that connects and leaves, with or without part of a message, must not stop the next relay.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            using var dropped = new System.IO.Pipes.NamedPipeClientStream(".", ticket.Pipe, System.IO.Pipes.PipeDirection.InOut);
            dropped.Connect(5000);
            if (attempt % 2 == 1)
            {
                dropped.Write("{\"grant\":"u8);
                dropped.Flush();
            }
        }

        Assert.Equal("test-server", (await AcpStdioBridge.RedeemAsync(ticket)).Command);

        var check = PipePeer.Override;
        PipePeer.Override = _ => "process 1 runs 'another-program', not 'byo'";
        try
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => AcpStdioBridge.RedeemAsync(ticket));
            Assert.Contains("Only BYO's own relay", refusal.Message);
            Assert.DoesNotContain("private-agent-test-credential", refusal.Message);
        }
        finally
        {
            PipePeer.Override = check;
        }
    }

    [Fact]
    public async Task McpServers_ShouldGiveHeadersOnlyToByosOwnAgentWhichRunsInThisProcess()
    {
        const string secret = "private-agent-test-credential";
        SecretsService.Update("Agent:Token", secret);
        var server = new McpServerConfiguration { Type = McpTransportType.Http, Url = "https://example.com/mcp", HeaderSecrets = new() { ["Authorization"] = "Agent:Token" } };
        TestSecrets.Approve(server);
        var initialized = JsonSerializer.SerializeToElement(new { agentCapabilities = new { mcpCapabilities = new { http = true } } });
        await using var credentials = new McpCredentialHost(proxyRemoteServers: false);

        var servers = AgentService.BuildMcpServers(new Dictionary<string, McpServerConfiguration> { ["remote"] = server }, initialized, _storage.Root, credentials);

        Assert.Equal("https://example.com/mcp", servers[0]!["url"]!.GetValue<string>());
        Assert.Equal(secret, servers[0]!["headers"]![0]!["value"]!.GetValue<string>());
    }

    [Fact]
    public void McpServers_ShouldNeedAPersonsApprovalOfADefinitionThatUsesSecrets()
    {
        using var console = new ConsoleScope();
        SecretsService.Update("Agent:Token", "private-agent-test-credential");
        var server = new McpServerConfiguration { Command = "test-server", EnvSecrets = new() { ["TOKEN"] = "Agent:Token" } };
        var servers = new Dictionary<string, McpServerConfiguration> { ["local"] = server };
        var initialized = JsonSerializer.SerializeToElement(new { });
        var credentials = new McpCredentialHost(proxyRemoteServers: true);

        var refusal = Assert.Throws<SecretAccessDeniedException>(() => AgentService.BuildMcpServers(servers, initialized, _storage.Root, credentials));
        Assert.Contains("MCP server 'local' uses the secret 'Agent:Token'", refusal.Message);
        Assert.Contains("byo configuration secrets approve", refusal.Message);

        TestSecrets.Approve(server);
        Assert.Single(AgentService.BuildMcpServers(servers, initialized, _storage.Root, credentials));

        // The approval was for that definition. Pointing the secret at another command needs a new one.
        server.Command = "another-program";
        Assert.Throws<SecretAccessDeniedException>(() => AgentService.BuildMcpServers(servers, initialized, _storage.Root, credentials));
    }

    [Fact]
    public async Task HeaderProxy_ShouldAddTheSecretHeadersForRequestsThatCarryTheRunsToken()
    {
        using var upstream = new LocalHttpServer(_ => LocalHttpResponse.Json("""{"answer":"from the server"}"""));
        await using var proxy = McpHeaderProxy.Start(new Uri($"{upstream.BaseUrl}/mcp?tenant=one"),
            new Dictionary<string, string> { ["Authorization"] = "Bearer the-servers-credential" });
        using var client = new HttpClient();

        // Without the run's token the proxy does not reach the server at all.
        using var stranger = await client.PostAsync(proxy.Endpoint, new StringContent("{}"));
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Empty(upstream.Requests);

        using var request = new HttpRequestMessage(HttpMethod.Post, proxy.Endpoint)
        {
            Content = new StringContent("""{"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Add(McpHeaderProxy.TokenHeader, proxy.Token);
        // A header BYO supplies is never the agent's to set.
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer the-agents-own");
        using var answer = await client.SendAsync(request);

        Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("""{"answer":"from the server"}""", await answer.Content.ReadAsStringAsync());
        var seen = Assert.Single(upstream.Requests);
        Assert.Equal(("POST", "/mcp?tenant=one"), (seen.Method, seen.PathAndQuery));
        Assert.Equal("Bearer the-servers-credential", seen.Authorization);
        Assert.Equal("""{"method":"tools/list"}""", seen.Body);
        Assert.StartsWith("application/json", seen.ContentType);
    }

    [Fact]
    public async Task HeaderProxy_ShouldCarryAnMcpSessionForAClientThatHoldsOnlyTheRunsToken()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var upstream = new LocalHttpServer(request =>
        {
            if (request.Method != "POST")
            {
                return new LocalHttpResponse(405, string.Empty);
            }

            using var message = JsonDocument.Parse(request.Body);
            if (!message.RootElement.TryGetProperty("id", out var id))
            {
                return new LocalHttpResponse(202, string.Empty);
            }

            var method = message.RootElement.GetProperty("method").GetString();
            if (method is not ("initialize" or "tools/list"))
            {
                return LocalHttpResponse.Json(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), error = new { code = -32601, message = "Method not found" } }));
            }

            object result = method == "initialize"
                ? new
                {
                    protocolVersion = message.RootElement.GetProperty("params").GetProperty("protocolVersion").GetString(),
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "tickets", version = "1.0" }
                }
                : new { tools = new[] { new { name = "create", description = "Creates a ticket.", inputSchema = new { type = "object" } } } };
            return LocalHttpResponse.Json(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), result }));
        });
        await using var proxy = McpHeaderProxy.Start(new Uri($"{upstream.BaseUrl}/mcp"),
            new Dictionary<string, string> { ["Authorization"] = "Bearer the-servers-credential" });

        // What an agent does with what it is given: the proxy's address and the run's token.
        await using (var client = await ModelContextProtocol.Client.McpClient.CreateAsync(
            new ModelContextProtocol.Client.HttpClientTransport(new ModelContextProtocol.Client.HttpClientTransportOptions
            {
                Endpoint = proxy.Endpoint,
                TransportMode = ModelContextProtocol.Client.HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { [McpHeaderProxy.TokenHeader] = proxy.Token }
            }), cancellationToken: timeout.Token))
        {
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.Equal("create", Assert.Single(tools).Name);
        }

        var posts = upstream.Requests.Where(request => request.Method == "POST").ToList();
        Assert.Contains(posts, request => request.Body.Contains("\"tools/list\""));
        Assert.All(posts, request => Assert.Equal("Bearer the-servers-credential", request.Authorization));
    }

    [Fact]
    public async Task HeaderProxy_ShouldPassAnEventStreamOnAsItIsProduced()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var port = GetFreePort();
        using var upstream = new System.Net.HttpListener();
        upstream.Prefixes.Add($"http://localhost:{port}/");
        upstream.Start();
        var secondEvent = new TaskCompletionSource();
        string? authorization = null;
        var serving = Task.Run(async () =>
        {
            var context = await upstream.GetContextAsync();
            authorization = context.Request.Headers["Authorization"];
            context.Response.ContentType = "text/event-stream";
            context.Response.SendChunked = true;
            await context.Response.OutputStream.WriteAsync("data: one\n\n"u8.ToArray());
            await context.Response.OutputStream.FlushAsync();
            await secondEvent.Task;
            await context.Response.OutputStream.WriteAsync("data: two\n\n"u8.ToArray());
            context.Response.Close();
        });
        await using var proxy = McpHeaderProxy.Start(new Uri($"http://localhost:{port}/sse"),
            new Dictionary<string, string> { ["Authorization"] = "Bearer the-servers-credential" });
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, proxy.Endpoint);
        request.Headers.Add(McpHeaderProxy.TokenHeader, proxy.Token);

        using var answer = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await answer.Content.ReadAsStreamAsync(timeout.Token));

        // The first event arrives while the server still holds the stream open, before it sends the second.
        Assert.Equal("text/event-stream", answer.Content.Headers.ContentType?.MediaType);
        Assert.Equal("data: one", await reader.ReadLineAsync(timeout.Token));
        secondEvent.SetResult();
        Assert.Equal(string.Empty, await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("data: two", await reader.ReadLineAsync(timeout.Token));
        await serving.WaitAsync(timeout.Token);
        Assert.Equal("Bearer the-servers-credential", authorization);
    }

    private static int GetFreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Theory]
    [InlineData(McpTransportType.Http)]
    [InlineData(McpTransportType.Sse)]
    public void McpServers_ShouldRejectUnsupportedRemoteTransportsInsteadOfOmittingTools(McpTransportType type)
    {
        var initialized = JsonSerializer.SerializeToElement(new { agentCapabilities = new { } });
        var servers = new Dictionary<string, McpServerConfiguration>
        {
            ["remote"] = new() { Type = type, Url = "https://example.com/mcp" }
        };
        Assert.Contains("No servers were omitted", Assert.Throws<NotSupportedException>(() =>
            AgentService.BuildMcpServers(servers, initialized, _storage.Root, new McpCredentialHost(proxyRemoteServers: true))).Message);
    }

    [Fact]
    public void McpServers_ShouldRejectMissingSecretsMissingDirectoriesAndReservedEnvironmentVariables()
    {
        using var console = new ConsoleScope();
        var initialized = JsonSerializer.SerializeToElement(new { });
        var server = new McpServerConfiguration { Command = "server", EnvSecrets = new() { ["TOKEN"] = "Missing" } };
        var servers = new Dictionary<string, McpServerConfiguration> { ["local"] = server };
        var credentials = new McpCredentialHost(proxyRemoteServers: true);
        Assert.Throws<InvalidOperationException>(() => AgentService.BuildMcpServers(servers, initialized, _storage.Root, credentials));
        server.EnvSecrets.Clear();
        server.WorkingDirectory = Path.Combine(_storage.Root, "missing");
        Assert.Throws<DirectoryNotFoundException>(() => AgentService.BuildMcpServers(servers, initialized, _storage.Root, credentials));
        server.WorkingDirectory = null;
        server.Env[AcpStdioBridge.ConfigurationVariable] = "conflict";
        Assert.Throws<ArgumentException>(() => AgentService.BuildMcpServers(servers, initialized, _storage.Root, credentials));
    }

    [Fact]
    public void Models_ShouldBeReadFromTheModelConfigOptionBeforeTheEarlierModelsObject()
    {
        var session = JsonSerializer.SerializeToElement(new
        {
            sessionId = "s",
            configOptions = new object[]
            {
                new { id = "mode", name = "Mode", category = "mode", type = "select", currentValue = "ask", options = new[] { new { value = "ask", name = "Ask" } } },
                new { id = "thinking", name = "Thinking", category = "model", type = "boolean", currentValue = true },
                new { id = "model", name = "Model", category = "model", type = "select", currentValue = "large", options = new object[]
                {
                    new { value = "small", name = "Small", description = "Fast and cheap" },
                    new { value = "large", name = "Large" }
                } }
            },
            models = new { currentModelId = "ignored", availableModels = new[] { new { modelId = "ignored", name = "Ignored" } } }
        });

        var choice = AgentService.ReadModels(session);

        Assert.Equal("model", choice.ConfigId);
        Assert.Equal([new AgentModel("small", "Small", "Fast and cheap", false), new AgentModel("large", "Large", null, true)], choice.Models);

        var legacy = AgentService.ReadModels(JsonSerializer.SerializeToElement(new
        {
            sessionId = "s",
            models = new { currentModelId = "b", availableModels = new[] { new { modelId = "a", name = "A" }, new { modelId = "b", name = "B" } } }
        }));
        Assert.Null(legacy.ConfigId);
        Assert.Equal(["a", "b"], legacy.Models.Select(model => model.Id));
        Assert.True(legacy.Models[1].IsCurrent);

        var none = AgentService.ReadModels(JsonSerializer.SerializeToElement(new { sessionId = "s", configOptions = Array.Empty<object>() }));
        Assert.Empty(none.Models);
    }

    [Fact]
    public void Modes_ShouldBeReadFromTheModeConfigOptionBeforeTheEarlierModesObject()
    {
        const string autopilot = "https://agentclientprotocol.com/protocol/session-modes#autopilot";
        var session = JsonSerializer.SerializeToElement(new
        {
            sessionId = "s",
            configOptions = new object[]
            {
                new { id = "model", name = "Model", category = "model", type = "select", currentValue = "large", options = new[] { new { value = "large", name = "Large" } } },
                new { id = "mode", name = "Mode", category = "mode", type = "select", currentValue = "https://agentclientprotocol.com/protocol/session-modes#agent", options = new[]
                {
                    new { value = "https://agentclientprotocol.com/protocol/session-modes#agent", name = "Agent" },
                    new { value = autopilot, name = "Autopilot" }
                } }
            },
            modes = new { currentModeId = "ignored", availableModes = new[] { new { id = "ignored", name = "Ignored" } } }
        });

        var choice = AgentService.ReadModes(session);

        Assert.Equal("mode", choice.ConfigId);
        Assert.Equal(["Agent", "Autopilot"], choice.Modes.Select(mode => mode.Name));
        Assert.True(choice.Modes[0].IsCurrent);
        Assert.Equal(autopilot, Assert.Single(choice.Modes, mode => mode.Is("autopilot")).Id);

        var legacy = AgentService.ReadModes(JsonSerializer.SerializeToElement(new
        {
            sessionId = "s",
            modes = new { currentModeId = "default", availableModes = new[] { new { id = "default", name = "Default" }, new { id = "bypassPermissions", name = "Bypass Permissions" } } }
        }));
        Assert.Null(legacy.ConfigId);
        Assert.Equal(["default", "bypassPermissions"], legacy.Modes.Select(mode => mode.Id));
        Assert.True(legacy.Modes[0].IsCurrent);
        Assert.Empty(AgentService.ReadModes(JsonSerializer.SerializeToElement(new { sessionId = "s" })).Modes);
    }

    [Theory]
    [InlineData("autopilot", "Autopilot", "autopilot", true)]
    [InlineData("https://agentclientprotocol.com/protocol/session-modes#autopilot", "Autopilot", "AUTOPILOT", true)]
    [InlineData("urn/modes/autopilot", "Hands off", "autopilot", true)]
    [InlineData("auto", "Autopilot", "autopilot", true)]
    [InlineData("https://agentclientprotocol.com/protocol/session-modes#agent", "Agent", "autopilot", false)]
    [InlineData("not-autopilot", "Not autopilot", "autopilot", false)]
    public void Mode_ShouldMatchByIdTheEndOfAUriIdOrName(string id, string name, string wanted, bool expected) =>
        Assert.Equal(expected, new AgentService.SessionMode(id, name, false).Is(wanted));

    [Fact]
    public void Copilot_ShouldWorkInAutopilotAndStateItsCostWithUsage()
    {
        var copilot = Assert.Single(AgentService.GetTools(), tool => tool.Id == "copilot");
        Assert.Equal("autopilot", copilot.AutonomousMode);
        Assert.Equal("usage", copilot.CostCommand);
        // A custom launcher for the same tool keeps them; other tools have none.
        Assert.Equal("usage", AgentService.ResolveTool("copilot", "copilot-preview").CostCommand);
        Assert.All(AgentService.GetTools().Where(tool => tool.Id != "copilot"), tool => Assert.Null(tool.AutonomousMode ?? tool.CostCommand));
    }

    [Fact]
    public void Relay_ShouldRelaunchTheByoCliRatherThanTheSdk()
    {
        var (command, arguments) = AcpStdioBridge.GetInvocation();

        Assert.True(Path.IsPathFullyQualified(command));
        Assert.Equal(AcpStdioBridge.Argument, arguments[^1]);
        var host = arguments.Length > 1 ? arguments[^2] : command;
        Assert.Equal("byo", Path.GetFileNameWithoutExtension(host));
        Assert.True(File.Exists(host), host);
    }

    private string CreatePackage(string name, string description, string body)
    {
        var directory = Path.Combine(_storage.Root, "packages", name);
        Directory.CreateDirectory(Path.Combine(directory, "playbooks"));
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\ndescription: {description}\nversion: 1.0.0\n---\n\n{body}\n");
        File.WriteAllText(Path.Combine(directory, "playbooks", "discovery.md"), "Discovery steps.");
        return directory;
    }

    public void Dispose() => _storage.Dispose();
}
