using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Model;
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
        Assert.Contains("System:Agents:portable:Tool", Assert.Throws<ArgumentException>(() => AgentService.ResolveRuntime(AgentService.Compose("portable"))).Message);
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
    public void McpServers_ShouldResolveSecretsAndPreserveTransportsArgumentsAndWorkingDirectories()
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
            Type = McpTransportType.Http, Url = "https://example.com/mcp",
            HeaderSecrets = new() { ["Authorization"] = "Agent:Token" }
        });
        McpService.Update("legacy", new McpServerConfiguration { Type = McpTransportType.Sse, Url = "https://example.com/sse" });
        var initialized = JsonSerializer.SerializeToElement(new { agentCapabilities = new { mcpCapabilities = new { http = true, sse = true } } });

        var servers = AgentService.BuildMcpServers(McpService.GetList(), initialized, _storage.Root);

        var local = servers[0]!;
        Assert.Equal("local", local["name"]!.GetValue<string>());
        Assert.True(Path.IsPathFullyQualified(local["command"]!.GetValue<string>()));
        Assert.Contains(AcpStdioBridge.Argument, local["args"]!.AsArray().Select(arg => arg!.GetValue<string>()));
        var environment = local["env"]!.AsArray().ToDictionary(item => item!["name"]!.GetValue<string>(), item => item!["value"]!.GetValue<string>());
        Assert.Equal(secret, environment["TOKEN"]);
        Assert.Equal("warning", environment["LEVEL"]);
        var launch = JsonSerializer.Deserialize<AcpStdioBridge.Launch>(environment[AcpStdioBridge.ConfigurationVariable])!;
        Assert.Equal("test-server", launch.Command);
        Assert.Equal(["--stdio", "argument with spaces"], launch.Arguments);
        Assert.Equal(_storage.Root, launch.WorkingDirectory);
        Assert.DoesNotContain(secret, environment[AcpStdioBridge.ConfigurationVariable]);
        Assert.Equal("http", servers[1]!["type"]!.GetValue<string>());
        Assert.Equal(secret, servers[1]!["headers"]![0]!["value"]!.GetValue<string>());
        Assert.Equal("sse", servers[2]!["type"]!.GetValue<string>());
        Assert.DoesNotContain(secret, File.ReadAllText(McpService.McpFilePath));
        Assert.DoesNotContain(secret, File.ReadAllText(_storage.SecretsFilePath));
        Assert.DoesNotContain(secret, console.Output + console.SystemOutput);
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
            AgentService.BuildMcpServers(servers, initialized, _storage.Root)).Message);
    }

    [Fact]
    public void McpServers_ShouldRejectMissingSecretsMissingDirectoriesAndReservedEnvironmentVariables()
    {
        var initialized = JsonSerializer.SerializeToElement(new { });
        var server = new McpServerConfiguration { Command = "server", EnvSecrets = new() { ["TOKEN"] = "Missing" } };
        var servers = new Dictionary<string, McpServerConfiguration> { ["local"] = server };
        Assert.Throws<InvalidOperationException>(() => AgentService.BuildMcpServers(servers, initialized, _storage.Root));
        server.EnvSecrets.Clear();
        server.WorkingDirectory = Path.Combine(_storage.Root, "missing");
        Assert.Throws<DirectoryNotFoundException>(() => AgentService.BuildMcpServers(servers, initialized, _storage.Root));
        server.WorkingDirectory = null;
        server.Env[AcpStdioBridge.ConfigurationVariable] = "conflict";
        Assert.Throws<ArgumentException>(() => AgentService.BuildMcpServers(servers, initialized, _storage.Root));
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
