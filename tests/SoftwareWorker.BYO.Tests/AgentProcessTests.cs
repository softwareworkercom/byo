using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Service.Agents;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using System.CommandLine;
using SoftwareWorker.BYO.Tests.Support;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

public sealed class AgentProcessTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);

    [Fact]
    public async Task Run_ShouldUseRealAcpProcessAndRelayConfiguredMcpWithSkillsAndPermissions()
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
        var skill = SkillService.Create("release", "Release guidance", "Read references/checks.md before releasing.");
        var output = new StringBuilder();
        var activities = new List<string>();
        var permissionCount = 0;
        var target = AgentCatalog.Resolve("copilot", "dotnet", [fixture, "agent", serverDirectory]);

        await AgentService.RunAsync(target, "Original prompt [literal]", workspace, "test-login", text => output.Append(text), activities.Add,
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
        Assert.Equal(3, prompt.GetArrayLength());
        Assert.Contains(skill.Instructions, prompt[1].GetProperty("text").GetString());
        Assert.Contains(skill.DirectoryPath, prompt[1].GetProperty("text").GetString());
        Assert.Equal("Original prompt [literal]", prompt[2].GetProperty("text").GetString());
        Assert.Equal(Path.GetFullPath(SkillService.SkillsDirectoryPath), result.GetProperty("additionalDirectory").GetString());
        Assert.Equal("Complete [literal].", lines[1]);
        Assert.Equal(1, permissionCount);
        Assert.Contains(activities, message => message.Contains("3 BYO MCP server(s) and 1 skill(s)"));
        Assert.DoesNotContain(credential, output.ToString() + string.Join('\n', activities) + console.Output + console.SystemOutput);
        Assert.DoesNotContain(credential, File.ReadAllText(McpService.McpFilePath));
        Assert.DoesNotContain(credential, File.ReadAllText(_storage.SecretsFilePath));
        Assert.Null(Environment.GetEnvironmentVariable("BYO_AGENT_TOKEN"));

        var promptFile = Path.Combine(_storage.Root, "prompt with spaces.md");
        File.WriteAllText(promptFile, "Prompt loaded from file.");
        var launcher = "dotnet";
        string[] launcherArguments = [fixture, "agent", serverDirectory];
        if (OperatingSystem.IsWindows())
        {
            launcher = Path.Combine(_storage.Root, "agent fixture.cmd");
            File.WriteAllText(launcher, $"@echo off\ndotnet \"{fixture}\" %*\n");
            launcherArguments = ["agent", serverDirectory];
        }
        var parsed = CommandsRouter.BuildRootCommand().Parse([
            "agents", "run", "--agent", "copilot", "--command", launcher,
            "--args", JsonSerializer.Serialize(launcherArguments), "--file", promptFile,
            "--directory", workspace, "--auth", "test-login", "--permissions", "allow", "--timeout", "30"
        ]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(0, await parsed.InvokeAsync());
        Assert.Contains("Prompt loaded from file.", console.Output);
        Assert.Contains("Complete [literal].", console.Output);
        Assert.Contains("Completed in", console.Output);
        Assert.DoesNotContain("Failed after", console.Output);
        Assert.DoesNotContain(credential, console.Output + console.SystemOutput);
    }

    [Fact]
    public async Task Run_ShouldFailOnUnsupportedVersionAbnormalStopRpcErrorDisconnectAndCancellation()
    {
        using var console = new ConsoleScope();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var fixture = await BuildFixtureAsync(timeout.Token);
        var output = new StringBuilder();
        var activity = new List<string>();
        async Task Run(string scenario, CancellationToken token) => await AgentService.RunAsync(
            AgentCatalog.Resolve("copilot", "dotnet", [fixture, scenario]), "Prompt", _storage.Root, null,
            text => output.Append(text), activity.Add, (_, _) => Task.FromResult<string?>(null), token);

        await Assert.ThrowsAsync<NotSupportedException>(() => Run("bad-version", timeout.Token));
        Assert.Contains("max_tokens", (await Assert.ThrowsAsync<InvalidOperationException>(() => Run("bad-stop", timeout.Token))).Message);
        Assert.Contains("test failure", (await Assert.ThrowsAsync<InvalidOperationException>(() => Run("rpc-error", timeout.Token))).Message);
        await Assert.ThrowsAsync<EndOfStreamException>(() => Run("disconnect", timeout.Token));
        var cancelledFile = Path.Combine(_storage.Root, "cancelled.txt");
        using var cancelRun = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("wait-for-cancel", cancelRun.Token));
        Assert.Equal("cancelled", await File.ReadAllTextAsync(cancelledFile, timeout.Token));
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
                Update(JsonSerializer.Serialize(new
                {
                    authenticated, mcpVerified, unknownMethodRejected,
                    cwd = session.GetProperty("cwd").GetString(),
                    mcpCount = session.GetProperty("mcpServers").GetArrayLength(),
                    additionalDirectory = session.GetProperty("additionalDirectories")[0].GetString(),
                    prompt
                }) + "\n");
                Update("Complete [literal].");
                Reply(promptId, new { stopReason = "end_turn" });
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
                        Require(servers[1].GetProperty("headers")[0].GetProperty("value").GetString() == "not-a-real-acp-test-credential", "http header");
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
                    Reply(id, new { sessionId = "test-session" });
                    break;
                case "session/prompt":
                    promptId = id.Clone();
                    if (role == "wait-for-cancel") break;
                    if (role == "bad-stop") { Reply(id, new { stopReason = "max_tokens" }); break; }
                    prompt = request.GetProperty("params").GetProperty("prompt").Clone();
                    Console.WriteLine("""{"jsonrpc":"2.0","id":"unknown","method":"fs/read_text_file","params":{}}""");
                    Console.WriteLine("""{"jsonrpc":"2.0","id":"permission","method":"session/request_permission","params":{"sessionId":"test-session","toolCall":{"toolCallId":"tool-1","title":"Read file"},"options":[{"optionId":"allow-once","kind":"allow_once"}]}}""");
                    break;
            }
        }
        static void Reply(JsonElement id, object result) => Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id.Clone(), result }));
        static void Update(string text) => Console.WriteLine(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", method = "session/update", @params = new
            {
                sessionId = "test-session", update = new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text } }
            }
        }));
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException("Fixture verification failed: " + message); }
        """";

    public void Dispose() => _storage.Dispose();
}
