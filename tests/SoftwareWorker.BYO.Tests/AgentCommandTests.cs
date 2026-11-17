using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Handlers.Agents;
using SoftwareWorker.BYO.CLI.Service.Agents;
using SoftwareWorker.BYO.CLI.Shell;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

public sealed class AgentCommandTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);

    [Fact]
    public void Catalog_ShouldUseExactlyTheSkillTargetIdsWithoutClaimingEveryToolSupportsAcp()
    {
        var targets = AgentCatalog.GetList();
        Assert.Equal(SkillService.GetInstallTargets().Select(target => target.Id), targets.Select(target => target.Id));
        Assert.Equal("claude-agent-acp", AgentCatalog.Resolve("CLAUDE").Command);
        Assert.Equal(["--acp"], AgentCatalog.Resolve("copilot").Arguments);
        Assert.Equal(["acp"], AgentCatalog.Resolve("opencode").Arguments);
        Assert.Throws<ArgumentException>(() => AgentCatalog.Resolve("unknown"));
        Assert.Contains("--command", Assert.Throws<ArgumentException>(() => AgentCatalog.Resolve("windsurf")).Message);
        Assert.Equal(new[] { "--stdio", "argument with spaces" },
            AgentCatalog.Resolve("windsurf", "custom-adapter", ["--stdio", "argument with spaces"]).Arguments);
        Assert.Empty(AgentCatalog.Resolve("copilot", "custom-adapter").Arguments);
        Assert.Equal(["--custom"], AgentCatalog.Resolve("copilot", arguments: ["--custom"]).Arguments);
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
    public void Catalog_ShouldUseDocumentedAcpLaunchers(string id, string command, params string[] arguments)
    {
        var target = AgentCatalog.Resolve(id);
        Assert.Equal(command, target.Command);
        Assert.Equal(arguments, target.Arguments);
    }

    [Fact]
    public void List_ShouldDisplayLaunchersWithoutCreatingSkillDirectories()
    {
        using var console = new ConsoleScope(width: 300);
        using var _ = new SearchPathScope(Path.Combine(_storage.Root, "empty"));
        Invoke("list");
        Assert.Contains("claude-agent-acp", console.Output);
        Assert.Contains("codex-acp", console.Output);
        Assert.Contains("Requires --command", console.Output);
        Assert.Contains("Not every skill target", console.Output);
        Assert.False(Directory.Exists(SkillService.SkillsDirectoryPath));
    }

    [Fact]
    public void List_ShouldShowDetectedAgentsAsInstalledFirstAndEverythingElseAsSupported()
    {
        var bin = CreateLauncher("codex-acp");
        CreateLauncher("opencode");
        using var console = new ConsoleScope(width: 300);
        using var _ = new SearchPathScope(bin);

        Invoke("list");

        var lines = console.Output.Split('\n');
        var rows = AgentCatalog.GetList().ToDictionary(target => target.Id, target => RowFor(lines, target.Id));
        var installed = new[] { "codex", "opencode" };
        foreach (var (id, row) in rows)
        {
            Assert.Contains(installed.Contains(id) ? "Installed" : "Supported", row);
            Assert.DoesNotContain(installed.Contains(id) ? "Supported" : "Installed", row);
        }
        Assert.All(installed, id => Assert.Contains(bin, rows[id]));
        Assert.Contains("Requires --command", rows["windsurf"]);
        var lastInstalled = installed.Max(id => Array.IndexOf(lines, rows[id]));
        var firstSupported = rows.Where(pair => !installed.Contains(pair.Key)).Min(pair => Array.IndexOf(lines, pair.Value));
        Assert.True(lastInstalled < firstSupported, "Installed agents should be listed before supported ones.");
    }

    [Fact]
    public void List_ShouldReportEveryTargetAsSupportedWhenNothingIsInstalled()
    {
        using var console = new ConsoleScope(width: 300);
        using var _ = new SearchPathScope(Path.Combine(_storage.Root, "empty"));

        Invoke("list");

        var lines = console.Output.Split('\n');
        Assert.All(AgentCatalog.GetList(), target =>
        {
            var row = RowFor(lines, target.Id);
            Assert.Contains("Supported", row);
            Assert.DoesNotContain("Installed", row);
        });
    }

    [Fact]
    public void Detection_ShouldFindLaunchersOnPathAndKeepCatalogOrderWithinGroups()
    {
        var bin = CreateLauncher("vibe-acp");
        CreateLauncher("copilot");

        var listings = AgentCatalog.GetListings(bin);

        Assert.Equal(["copilot", "mistral-vibe"], listings.Where(listing => listing.IsInstalled).Select(listing => listing.Target.Id));
        Assert.All(listings.Where(listing => listing.IsInstalled), listing => Assert.StartsWith(bin, listing.InstalledPath));
        Assert.Equal(AgentCatalog.GetList().Select(target => target.Id).Order(),
            listings.Select(listing => listing.Target.Id).Order());
        Assert.Equal(
            AgentCatalog.GetList().Select(target => target.Id).Where(id => id is not ("copilot" or "mistral-vibe")),
            listings.Where(listing => !listing.IsInstalled).Select(listing => listing.Target.Id));
    }

    [Fact]
    public void Detection_ShouldNeverReportTargetsWithoutABuiltInLauncherAsInstalled()
    {
        var bin = CreateLauncher("windsurf");

        var listings = AgentCatalog.GetListings(bin);

        Assert.DoesNotContain(listings, listing => listing.IsInstalled);
    }

    [Fact]
    public void Detection_ShouldIgnoreMissingDirectoriesBlankEntriesMalformedEntriesAndQuotes()
    {
        var bin = CreateLauncher("goose");
        var path = string.Join(Path.PathSeparator, Path.Combine(_storage.Root, "missing"), string.Empty, "bad\0entry", $"\"{bin}\"");

        Assert.NotNull(AgentCatalog.FindExecutable("goose", path));
        Assert.Null(AgentCatalog.FindExecutable("goose", null));
        Assert.Null(AgentCatalog.FindExecutable("goose", string.Empty));
    }

    [Fact]
    public void Detection_ShouldRequireALaunchableFileRatherThanAnyMatchingName()
    {
        var bin = Path.Combine(_storage.Root, "bin");
        Directory.CreateDirectory(Path.Combine(bin, "kimi")); // a directory is not a launcher
        File.WriteAllText(Path.Combine(bin, "kiro-cli"), "#!/bin/sh"); // no .cmd/.exe on Windows, no execute bit elsewhere

        Assert.Null(AgentCatalog.FindExecutable("kimi", bin));
        Assert.Null(AgentCatalog.FindExecutable("kiro-cli", bin));
    }

    /// <summary>The single table row for a target ID (cells are space padded, which separates the ID from names and launchers).</summary>
    private static string RowFor(string[] lines, string id) => Assert.Single(lines, line => line.Contains($" {id} "));

    private string CreateLauncher(string command)
    {
        var bin = Path.Combine(_storage.Root, "bin");
        Directory.CreateDirectory(bin);
        var file = Path.Combine(bin, OperatingSystem.IsWindows() ? command + ".cmd" : command);
        File.WriteAllText(file, OperatingSystem.IsWindows() ? "@echo off\r\n" : "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return bin;
    }

    private sealed class SearchPathScope : IDisposable
    {
        public SearchPathScope(string path) => AgentCatalog.SearchPathOverride = path;

        public void Dispose() => AgentCatalog.SearchPathOverride = null;
    }

    [Fact]
    public void Commands_ShouldBeDiscoverableInHelpAndShellCompletion()
    {
        var root = CommandsRouter.BuildRootCommand();
        var agents = Assert.Single(root.Subcommands, command => command.Name == "agents");
        Assert.Equal(["list", "run"], agents.Subcommands.Select(command => command.Name).Order());
        Assert.Empty(root.Parse(["agents", "run", "--help"]).Errors);
        var run = agents.Subcommands.Single(command => command.Name == "run");
        Assert.Equal(["allow", "deny", "prompt"], run.Options.Single(option => option.Name == "--permissions")
            .GetCompletions(CompletionContext.Empty).Select(item => item.Label).Order());
        var completion = new ShellCompletionProvider(root, new Dictionary<string, string>());
        Assert.Contains(completion.GetCompletions("agents ", 7).Items, item => item.Label == "run");
    }

    [Theory]
    [InlineData("neither")]
    [InlineData("both")]
    [InlineData("empty")]
    [InlineData("args-null")]
    [InlineData("args-value-null")]
    [InlineData("args-object")]
    [InlineData("args-malformed")]
    [InlineData("invalid-policy")]
    [InlineData("prompt-in-script")]
    [InlineData("timeout-zero")]
    [InlineData("timeout-negative")]
    [InlineData("timeout-text")]
    [InlineData("timeout-overflow")]
    [InlineData("missing-file")]
    public async Task Run_ShouldRejectInvalidInputBeforeLaunching(string scenario)
    {
        using var console = new ConsoleScope();
        var handler = new AgentRunHandler { Agent = "copilot", Command = "must-not-launch", Prompt = "Hello" };
        switch (scenario)
        {
            case "neither": handler.Prompt = null; break;
            case "both": handler.File = "unused.md"; break;
            case "empty": handler.Prompt = " "; break;
            case "args-null": handler.Args = "null"; break;
            case "args-value-null": handler.Args = "[null]"; break;
            case "args-object": handler.Args = "{}"; break;
            case "args-malformed": handler.Args = "["; break;
            case "invalid-policy": handler.Permissions = "always"; break;
            case "prompt-in-script": handler.Permissions = "prompt"; break;
            case "timeout-zero": handler.Timeout = "0"; break;
            case "timeout-negative": handler.Timeout = "-1"; break;
            case "timeout-text": handler.Timeout = "forever"; break;
            case "timeout-overflow": handler.Timeout = "4294968"; break;
            case "missing-file": handler.Prompt = null; handler.File = Path.Combine(_storage.Root, "missing.md"); break;
        }
        var exception = await Record.ExceptionAsync(handler.ExecuteAsync);
        Assert.NotNull(exception);
        Assert.True(exception is ArgumentException or JsonException or FileNotFoundException, exception.ToString());
    }

    [Fact]
    public async Task Run_ShouldReadPromptFileAndRejectMissingWorkingDirectoryBeforeLaunching()
    {
        using var console = new ConsoleScope();
        var file = Path.Combine(_storage.Root, "prompt with spaces.md");
        File.WriteAllText(file, "Use the release skill.");
        await Assert.ThrowsAsync<DirectoryNotFoundException>(new AgentRunHandler
        {
            Agent = "copilot", Command = "must-not-launch", File = file,
            Directory = Path.Combine(_storage.Root, "missing"), Args = "[\"argument with spaces\"]"
        }.ExecuteAsync);
    }

    [Fact]
    public void Prompt_ShouldIncludeAllLibraryInstructionsResourcePathsAndExactUserPrompt()
    {
        var skill = SkillService.Create("release", "A release guide", "Read references/checks.md.\nUse [safe] mode.");
        Directory.CreateDirectory(Path.Combine(skill.DirectoryPath, "references"));
        var reference = Path.Combine(skill.DirectoryPath, "references", "checks.md");
        File.WriteAllText(reference, "Supporting content");
        const string prompt = "Original user prompt\n[red]literal[/]";

        var blocks = AgentService.BuildPrompt(prompt, SkillService.GetList());

        Assert.Equal(3, blocks.Count);
        Assert.All(blocks, block => Assert.Equal("text", block!["type"]!.GetValue<string>()));
        Assert.Contains(skill.Instructions, blocks[1]!["text"]!.GetValue<string>());
        Assert.Contains(skill.Description, blocks[1]!["text"]!.GetValue<string>());
        Assert.Contains(skill.DirectoryPath, blocks[1]!["text"]!.GetValue<string>());
        Assert.Equal(prompt, blocks[2]!["text"]!.GetValue<string>());
        Assert.Equal("Supporting content", File.ReadAllText(reference));
        Assert.Single(AgentService.BuildPrompt(prompt, []));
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

    [Theory]
    [InlineData("deny", "reject")]
    [InlineData("allow", "allow")]
    public async Task Permissions_ShouldSelectOnlyMatchingOneTimeOptions(string policy, string expected)
    {
        using var console = new ConsoleScope();
        var request = JsonSerializer.SerializeToElement(new
        {
            toolCall = new { title = "[red]Untrusted operation[/]", rawInput = new { path = "target.txt" } },
            options = new[]
            {
                new { optionId = "always", kind = "allow_always" },
                new { optionId = "reject", kind = "reject_once" },
                new { optionId = "allow", kind = "allow_once" }
            }
        });
        Assert.Equal(expected, await AgentRunHandler.SelectPermissionAsync(request, policy, CancellationToken.None));
        Assert.Contains("[red]Untrusted operation[/]", console.Output);
    }

    [Fact]
    public async Task Permissions_ShouldCancelInsteadOfSelectingAnAlwaysOption()
    {
        using var console = new ConsoleScope();
        var request = JsonSerializer.SerializeToElement(new
        {
            toolCall = new { title = "Operation" }, options = new[] { new { optionId = "always", kind = "allow_always" } }
        });
        Assert.Null(await AgentRunHandler.SelectPermissionAsync(request, "allow", CancellationToken.None));
        Assert.Contains("denied", console.Output);
    }

    private static void Invoke(params string[] args)
    {
        var parsed = CommandsRouter.BuildRootCommand().Parse(["agents", .. args]);
        Assert.Empty(parsed.Errors);
        parsed.Invoke();
    }

    public void Dispose() => _storage.Dispose();
}
