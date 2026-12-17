using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Handlers.Agents;
using SoftwareWorker.BYO.CLI.Shell;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.CommandLine;
using System.CommandLine.Completions;

namespace SoftwareWorker.BYO.Tests;

public sealed class McpCommandTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new();

    [Theory]
    [InlineData("http", McpTransportType.Http)]
    [InlineData("sse", McpTransportType.Sse)]
    [InlineData("HTTP", McpTransportType.Http)]
    public void Add_ShouldSaveRemoteServerAndSecretReferences_WithoutReadingSecrets(string type, McpTransportType expectedType)
    {
        using var console = new ConsoleScope();
        File.WriteAllText(_storage.SecretsFilePath, "not valid JSON; must not be read");
        var root = CommandsRouter.BuildRootCommand();
        var parsed = root.Parse(["agents", "mcp", "add", "--name", "remote", "--type", type, "--url", "https://example.com/mcp", "--headersecrets", """{"Authorization":"Mcp:Auth","X-API-Key":"Mcp:ApiKey"}"""]);
        Assert.Empty(parsed.Errors);

        Assert.Equal(0, parsed.Invoke());

        var server = Assert.IsType<McpServerConfiguration>(McpService.GetByName("remote"));
        Assert.Equal(expectedType, server.Type);
        Assert.Equal("https://example.com/mcp", server.Url);
        Assert.Equal("Mcp:Auth", server.HeaderSecrets["Authorization"]);
        Assert.Equal("Mcp:ApiKey", server.HeaderSecrets["X-API-Key"]);
        Assert.Equal("not valid JSON; must not be read", File.ReadAllText(_storage.SecretsFilePath));
        Assert.False(File.Exists(_storage.SettingsFilePath));
        Assert.Contains("MCP server added successfully!", console.Output);
    }

    [Fact]
    public void Add_ShouldSaveStdioArgumentsEnvironmentAndWorkingDirectory()
    {
        using var console = new ConsoleScope();
        var parsed = CommandsRouter.BuildRootCommand().Parse([
            "agents", "mcp", "add", "--name", "local", "--command", "not-installed-mcp-server",
            "--args", """["--read-only","argument with spaces","a=b"]""",
            "--directory", _storage.Root,
            "--env", """{"LOG_LEVEL":"warning","EMPTY":""}""",
            "--envsecrets", """{"API_TOKEN":"Mcp:Local:Token"}"""
        ]);
        Assert.Empty(parsed.Errors);

        Assert.Equal(0, parsed.Invoke());

        var server = Assert.IsType<McpServerConfiguration>(McpService.GetByName("local"));
        Assert.Equal(McpTransportType.Stdio, server.Type);
        Assert.Equal("not-installed-mcp-server", server.Command);
        Assert.Equal(["--read-only", "argument with spaces", "a=b"], server.Args);
        Assert.Equal(_storage.Root, server.WorkingDirectory);
        Assert.Equal("warning", server.Env["LOG_LEVEL"]);
        Assert.Equal("", server.Env["EMPTY"]);
        Assert.Equal("Mcp:Local:Token", server.EnvSecrets["API_TOKEN"]);
        Assert.False(File.Exists(_storage.SecretsFilePath));
        Assert.Contains("MCP server added successfully!", console.Output);
    }

    [Fact]
    public async Task Add_ShouldPreserveExistingServers_AndRejectDuplicateNames()
    {
        using var console = new ConsoleScope();
        await new AgentMcpAddHandler { Name = "existing", Command = "original" }.ExecuteAsync();
        await new AgentMcpAddHandler { Name = "new", Command = "new-server" }.ExecuteAsync();
        var original = File.ReadAllText(McpService.McpFilePath);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new AgentMcpAddHandler { Name = "EXISTING", Command = "replacement" }.ExecuteAsync());

        Assert.Contains("already exists", error.Message);
        Assert.Equal(original, File.ReadAllText(McpService.McpFilePath));
        Assert.Equal("original", McpService.GetByName("existing")!.Command);
        Assert.Equal(2, McpService.GetList().Count);
    }

    [Theory]
    [InlineData("args", "not-json")]
    [InlineData("args", "{}")]
    [InlineData("args", "[42]")]
    [InlineData("args", "null")]
    [InlineData("env", "[]")]
    [InlineData("env", "null")]
    [InlineData("env", "{\"TOKEN\":42}")]
    [InlineData("envsecrets", "[]")]
    [InlineData("envsecrets", "null")]
    [InlineData("headersecrets", "[]")]
    [InlineData("headersecrets", "null")]
    public void Add_ShouldReportInvalidJson_WithoutSavingOrEchoingInput(string option, string value)
    {
        using var console = new ConsoleScope();
        var parsed = CommandsRouter.BuildRootCommand().Parse(["agents", "mcp", "add", "--name", "invalid", "--command", "server", $"--{option}", value]);
        Assert.Empty(parsed.Errors);

        parsed.Invoke();

        Assert.False(File.Exists(McpService.McpFilePath));
        Assert.Contains($"--{option}", console.Output);
        Assert.Contains("Failed after", console.Output);
        Assert.DoesNotContain("MCP server added successfully!", console.Output);
        Assert.DoesNotContain("Completed in", console.Output);
    }

    [Theory]
    [InlineData("--type", "unsupported")]
    [InlineData("--type", "1")]
    [InlineData("--type", " ")]
    [InlineData("--type", "http")]
    [InlineData("--url", "https://example.com/mcp")]
    [InlineData("--envsecrets", "{\"TOKEN\":\"\"}")]
    [InlineData("--headersecrets", "{\"Authorization\":\"Mcp:Auth\"}")]
    public void Add_ShouldRejectInvalidTransportConfiguration(string option, string value)
    {
        using var console = new ConsoleScope();
        var parsed = CommandsRouter.BuildRootCommand().Parse(["agents", "mcp", "add", "--name", "invalid", "--command", "server", option, value]);
        Assert.Empty(parsed.Errors);

        parsed.Invoke();

        Assert.False(File.Exists(McpService.McpFilePath));
        Assert.Contains("Failed after", console.Output);
        Assert.DoesNotContain("MCP server added successfully!", console.Output);
    }

    [Fact]
    public void Add_ShouldRequireNameAndCommandWithoutPrompting()
    {
        using var console = new ConsoleScope();
        var root = CommandsRouter.BuildRootCommand();
        root.Parse(["agents", "mcp", "add", "--command", "server"]).Invoke();
        root.Parse(["agents", "mcp", "add", "--name", "missing-command"]).Invoke();

        Assert.Contains("Missing required parameter(s): --name", console.Output);
        Assert.Contains("requires a command", console.Output);
        Assert.False(File.Exists(McpService.McpFilePath));
    }

    [Fact]
    public async Task Add_ShouldValidateName_WhenInvokedDirectlyOrInteractively()
    {
        using var console = new ConsoleScope(interactive: true);
        await Assert.ThrowsAsync<ArgumentException>(() => new AgentMcpAddHandler { Command = "server" }.ExecuteAsync());
        Assert.False(File.Exists(McpService.McpFilePath));
    }

    [Fact]
    public void Add_ShouldBeDiscoverableInHelpAndShellCompletion()
    {
        var root = CommandsRouter.BuildRootCommand();
        Assert.DoesNotContain(root.Subcommands, command => command.Name == "mcp");
        var agents = Assert.Single(root.Subcommands, command => command.Name == "agents");
        var mcp = Assert.Single(agents.Subcommands, command => command.Name == "mcp");
        var add = Assert.Single(mcp.Subcommands, command => command.Name == "add");
        Assert.Equal(["http", "sse", "stdio"], add.Options.Single(option => option.Name == "--type").GetCompletions(CompletionContext.Empty).Select(item => item.Label).Order());
        Assert.Contains(add.Options, option => option.Name == "--headersecrets");
        Assert.Contains(add.Options, option => option.Name == "--envsecrets");
        Assert.Empty(root.Parse(["agents", "mcp", "add", "--help"]).Errors);

        var completion = new ShellCompletionProvider(root, new Dictionary<string, string>());
        Assert.Contains(completion.GetCompletions("agents ", 7).Items, item => item.Label == "mcp");
        Assert.Contains(completion.GetCompletions("agents mcp ", 11).Items, item => item.Label == "add");
        Assert.Contains(completion.GetCompletions("agents mcp add --type ", 22).Items, item => item.Label == "http");
    }

    public void Dispose() => _storage.Dispose();
}
