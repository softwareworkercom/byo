using ModelContextProtocol.Protocol;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

public sealed class McpServiceTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);

    [Fact]
    public void Configuration_ShouldLiveAlongsideOtherByoFiles()
    {
        Assert.Equal(Path.Combine(SystemConstants.USER_PROFILE_FOLDER, "mcp.json"), SystemConstants.STORAGE_MCP_FILE);
        Assert.Empty(McpService.GetList());
        Assert.False(File.Exists(McpService.McpFilePath));
    }

    [Fact]
    public void Configuration_ShouldRoundTripAndManageServers_WithoutResolvingSecrets()
    {
        var remote = RemoteServer();
        remote.HeaderSecrets["Authorization"] = "Mcp:Missing";
        McpService.Update("Remote", remote);
        McpService.Update("local", new McpServerConfiguration
        {
            Command = "my-server",
            Args = ["--read-only", "argument with spaces"],
            WorkingDirectory = _storage.Root,
            Env = new() { ["LOG_LEVEL"] = "warning" },
            EnvSecrets = new() { ["API_TOKEN"] = "Mcp:Local:Token" }
        });

        var saved = Assert.IsType<McpServerConfiguration>(McpService.GetByName("REMOTE"));
        Assert.Equal(McpTransportType.Http, saved.Type);
        Assert.Equal("Mcp:Missing", saved.HeaderSecrets["Authorization"]);
        var local = Assert.IsType<McpServerConfiguration>(McpService.GetByName("LOCAL"));
        Assert.Equal(["--read-only", "argument with spaces"], local.Args);
        Assert.Equal(_storage.Root, local.WorkingDirectory);
        Assert.Equal("warning", local.Env["LOG_LEVEL"]);
        Assert.Equal("Mcp:Local:Token", local.EnvSecrets["API_TOKEN"]);
        Assert.False(File.Exists(_storage.SecretsFilePath));

        McpService.Update("remote", new McpServerConfiguration { Type = McpTransportType.Sse, Url = "https://example.com/sse" });
        Assert.Equal(2, McpService.GetList().Count);
        Assert.Equal(McpTransportType.Sse, McpService.GetByName("REMOTE")!.Type);
        McpService.Delete("REMOTE");
        Assert.Null(McpService.GetByName("remote"));
        Assert.Single(McpService.GetList());
        Assert.Throws<KeyNotFoundException>(() => McpService.Delete("missing"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"mcpServers\":null}")]
    [InlineData("{\"mcpServers\":{\"test\":{\"type\":\"unknown\"}}}")]
    [InlineData("{\"mcpServers\":{\"test\":{\"type\":1}}}")]
    [InlineData("{\"mcpServers\":{\"test\":{\"command\":\"server\",\"envSecrets\":null}}}")]
    [InlineData("{\"mcpServers\":{\"test\":{\"type\":\"http\",\"url\":\"https://example.com\",\"headers\":{\"Authorization\":\"plaintext\"}}}}")]
    public void Configuration_ShouldRejectMalformedOrUnknownFields(string json)
    {
        File.WriteAllText(McpService.McpFilePath, json);
        Assert.Throws<JsonException>(() => McpService.GetList());
    }

    [Theory]
    [InlineData("file:///tmp/server")]
    [InlineData("http://example.com/mcp")]
    [InlineData("https://user:password@example.com/mcp")]
    [InlineData("https://example.com/mcp#fragment")]
    [InlineData("relative")]
    public void Configuration_ShouldRejectUnsafeOrInvalidEndpoints(string url)
    {
        var server = RemoteServer();
        server.Url = url;
        Assert.Throws<ArgumentException>(() => McpService.Update("test", server));
        Assert.False(File.Exists(McpService.McpFilePath));
    }

    [Theory]
    [InlineData("http://localhost:3000/mcp")]
    [InlineData("http://127.0.0.1:3000/mcp")]
    [InlineData("http://[::1]:3000/mcp")]
    public void Configuration_ShouldAllowLocalHttpServers(string url)
    {
        var server = RemoteServer();
        server.Url = url;
        McpService.Update("local", server);
        Assert.Equal(url, McpService.GetByName("local")!.Url);
    }

    [Fact]
    public void Configuration_ShouldRejectMixedTransportsAndConflictingEnvironment()
    {
        Assert.Throws<ArgumentException>(() => McpService.Update("test", new McpServerConfiguration()));
        var remote = RemoteServer();
        remote.Command = "server";
        Assert.Throws<ArgumentException>(() => McpService.Update("test", remote));
        Assert.Throws<ArgumentException>(() => McpService.Update("test", new McpServerConfiguration
        {
            Command = "server",
            HeaderSecrets = new() { ["Authorization"] = "Mcp:Token" }
        }));
        Assert.Throws<ArgumentException>(() => McpService.Update("test", new McpServerConfiguration
        {
            Command = "server",
            Env = new() { ["TOKEN"] = "plain" },
            EnvSecrets = new() { ["TOKEN"] = "Mcp:Token" }
        }));
        Assert.Throws<ArgumentException>(() => McpService.Update("test", new McpServerConfiguration { Type = (McpTransportType)999 }));
        Assert.Throws<ArgumentException>(() => McpService.Update(" ", RemoteServer()));
        Assert.Throws<ArgumentException>(() => McpService.GetByName(" "));
        Assert.Throws<ArgumentException>(() => McpService.Delete(" "));
    }

    [Fact]
    public void Configuration_ShouldRejectDuplicateNamesAndNullServers()
    {
        File.WriteAllText(McpService.McpFilePath, """{"mcpServers":{"A":{"command":"one"},"a":{"command":"two"}}}""");
        Assert.Throws<InvalidOperationException>(() => McpService.GetList());
        File.WriteAllText(McpService.McpFilePath, """{"mcpServers":{"test":null}}""");
        Assert.Throws<ArgumentNullException>(() => McpService.GetList());
    }

    [Fact]
    public async Task Connect_ShouldAuthenticateDiscoverAndCallTools_WithoutPersistingOrLoggingCredentials()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var handler = new McpHandler();
        using var httpClient = new HttpClient(handler);
        const string credential = "Bearer private-mcp-credential";
        SecretsService.Update("Mcp:Auth", credential);
        var remote = RemoteServer();
        remote.HeaderSecrets["Authorization"] = "Mcp:Auth";
        McpService.Update("remote", remote);
        TestSecrets.Approve(remote);

        await using (var client = await McpService.ConnectAsync("REMOTE", httpClient, timeout.Token))
        {
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.Equal("echo", Assert.Single(tools).Name);
            var result = await client.CallToolAsync("echo", new Dictionary<string, object?> { ["value"] = "hello" }, cancellationToken: timeout.Token);
            Assert.Equal("hello", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        }

        Assert.Contains("initialize", handler.Methods);
        Assert.Contains("notifications/initialized", handler.Methods);
        Assert.Contains("tools/list", handler.Methods);
        Assert.Contains("tools/call", handler.Methods);
        Assert.All(handler.Authorizations, value => Assert.Equal(credential, value));
        Assert.DoesNotContain(credential, File.ReadAllText(McpService.McpFilePath));
        Assert.DoesNotContain(credential, File.ReadAllText(_storage.SecretsFilePath));
        Assert.DoesNotContain(credential, console.Output + console.SystemOutput);
        using var response = await httpClient.GetAsync("https://example.com/still-owned", timeout.Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task Connect_ShouldFailBeforeRequests_WhenSecretIsMissingOrEmpty_AndNotUseSettings()
    {
        using var console = new ConsoleScope();
        using var handler = new McpHandler();
        using var httpClient = new HttpClient(handler);
        var remote = RemoteServer();
        remote.HeaderSecrets["Authorization"] = "Mcp:Auth";
        McpService.Update("remote", remote);
        TestSecrets.Approve(remote);
        SettingsService.Update("Mcp:Auth", "must-not-be-used");

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => McpService.ConnectAsync("remote", httpClient));
        Assert.Contains("Mcp:Auth", missing.Message);
        SettingsService.Delete("Mcp:Auth");
        SecretsService.Update("Mcp:Auth", " ");
        await Assert.ThrowsAsync<InvalidOperationException>(() => McpService.ConnectAsync("remote", httpClient));
        Assert.Empty(handler.Methods);
    }

    [Fact]
    public async Task Connect_ShouldPropagateMissingServerCancellationAndHttpErrors()
    {
        using var handler = new McpHandler { RejectRequests = true };
        using var httpClient = new HttpClient(handler);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => McpService.ConnectAsync("missing", httpClient));
        McpService.Update("remote", RemoteServer());
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => McpService.ConnectAsync("remote", httpClient, cancelled.Token));
        Assert.Empty(handler.Methods);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<HttpRequestException>(() => McpService.ConnectAsync("remote", httpClient, timeout.Token));
    }

    [Fact]
    public async Task Connect_ShouldLaunchStdioWithSecretEnvironmentArgumentsAndWorkingDirectory()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var serverPath = Path.Combine(_storage.Root, "server.cs");
        File.WriteAllText(serverPath, """
            #:property TargetFramework=net10.0
            #:property PublishAot=false
            using System;
            using System.Text.Json;
            string? line;
            while ((line = Console.ReadLine()) != null)
            {
                using var request = JsonDocument.Parse(line);
                var root = request.RootElement;
                if (!root.TryGetProperty("id", out var id)) continue;
                if (root.GetProperty("method").GetString() == "server/discover")
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), error = new { code = -32601, message = "Method not found" } }));
                    continue;
                }
                object result = root.GetProperty("method").GetString() switch
                {
                    "initialize" => new
                    {
                        protocolVersion = root.GetProperty("params").GetProperty("protocolVersion").GetString(),
                        capabilities = new { tools = new { } },
                        serverInfo = new { name = "stdio-test", version = "1.0" }
                    },
                    "tools/call" => new
                    {
                        content = new[] { new { type = "text", text = JsonSerializer.Serialize(new
                        {
                            secret = Environment.GetEnvironmentVariable("BYO_MCP_TEST_SECRET"),
                            setting = Environment.GetEnvironmentVariable("BYO_MCP_TEST_SETTING"),
                            directory = Environment.CurrentDirectory,
                            argument = args[0]
                        }) } }
                    },
                    _ => new { }
                };
                Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), result }));
            }
            """);
        var outputDirectory = Path.Combine(_storage.Root, "server-bin");
        var buildInfo = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { "build", serverPath, "--output", outputDirectory, "--nologo", "--verbosity", "quiet" },
            WorkingDirectory = _storage.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using (var build = Process.Start(buildInfo)!)
        {
            var output = build.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = build.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await build.WaitForExitAsync(timeout.Token);
                Assert.True(build.ExitCode == 0, await output + await error);
            }
            finally
            {
                if (!build.HasExited) build.Kill(entireProcessTree: true);
            }
        }

        const string credential = "stdio-private-credential";
        SecretsService.Update("Mcp:Stdio", credential);
        McpService.Update("stdio", new McpServerConfiguration
        {
            Command = "dotnet",
            Args = [Path.Combine(outputDirectory, "server.dll"), "argument with spaces"],
            WorkingDirectory = _storage.Root,
            Env = new() { ["BYO_MCP_TEST_SETTING"] = "non-sensitive" },
            EnvSecrets = new() { ["BYO_MCP_TEST_SECRET"] = "Mcp:Stdio" }
        });
        TestSecrets.ApproveMcpServers();

        await using (var client = await McpService.ConnectAsync("stdio", timeout.Token))
        {
            var result = await client.CallToolAsync("echo", cancellationToken: timeout.Token);
            using var payload = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text!);
            Assert.Equal(credential, payload.RootElement.GetProperty("secret").GetString());
            Assert.Equal("non-sensitive", payload.RootElement.GetProperty("setting").GetString());
            Assert.Equal(_storage.Root, payload.RootElement.GetProperty("directory").GetString());
            Assert.Equal("argument with spaces", payload.RootElement.GetProperty("argument").GetString());
        }

        Assert.Null(Environment.GetEnvironmentVariable("BYO_MCP_TEST_SECRET"));
        Assert.DoesNotContain(credential, File.ReadAllText(McpService.McpFilePath));
        Assert.DoesNotContain(credential, console.Output + console.SystemOutput);
    }

    private static McpServerConfiguration RemoteServer() => new() { Type = McpTransportType.Http, Url = "https://example.com/mcp" };

    public void Dispose() => _storage.Dispose();

    private sealed class McpHandler : HttpMessageHandler
    {
        public List<string> Methods { get; } = [];
        public List<string?> Authorizations { get; } = [];
        public bool RejectRequests { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Post)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            var method = root.GetProperty("method").GetString()!;
            Methods.Add(method);
            Authorizations.Add(request.Headers.Authorization?.ToString());
            if (RejectRequests)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            if (!root.TryGetProperty("id", out var id))
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            if (method == "server/discover")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), error = new { code = -32601, message = "Method not found" } }), Encoding.UTF8, "application/json")
                };
            }

            object result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = root.GetProperty("params").GetProperty("protocolVersion").GetString(),
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "test", version = "1.0" }
                },
                "tools/list" => new { tools = new[] { new { name = "echo", inputSchema = new { type = "object" } } } },
                "tools/call" => new { content = new[] { new { type = "text", text = root.GetProperty("params").GetProperty("arguments").GetProperty("value").GetString() } } },
                _ => throw new InvalidOperationException($"Unexpected MCP method '{method}'.")
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), result }), Encoding.UTF8, "application/json")
            };
        }
    }
}
