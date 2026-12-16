using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Handlers.Agents;
using SoftwareWorker.BYO.CLI.Handlers.Run;
using SoftwareWorker.BYO.CLI.Shell;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

/// <summary>Managing agents with <c>byo agents</c> and running them with <c>byo run agent</c>.</summary>
public sealed class AgentCommandTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);

    [Fact]
    public void Commands_ShouldManageAgentsLikeCommandsAndWorkflowsAndFindThemThroughRun()
    {
        var root = CommandsRouter.BuildRootCommand();
        Assert.DoesNotContain(root.Subcommands, command => command.Name is "skills" or "mcp");
        var agents = Assert.Single(root.Subcommands, command => command.Name == "agents");
        Assert.Equal(["delete", "list", "mcp", "model", "set"], agents.Subcommands.Select(command => command.Name).Order());
        var model = Assert.Single(agents.Subcommands, command => command.Name == "model");
        Assert.Equal(["download", "list"], model.Subcommands.Select(command => command.Name).Order());
        var run = Assert.Single(root.Subcommands, command => command.Name == "run");
        Assert.Equal(["agent", "command", "workflow"], run.Subcommands.Select(command => command.Name).Order());
        Assert.DoesNotContain(run.Options, option => option.Name == "--target");
        var agent = Assert.Single(run.Subcommands, command => command.Name == "agent");
        // Agent names are unique, so no bookmark is needed to find one.
        Assert.All(["--bookmark", "--prompt", "--file", "--directory", "--auth", "--permissions", "--timeout"],
            name => Assert.DoesNotContain(agent.Options, option => option.Name == name));
        Assert.Empty(root.Parse(["run", "agent", "--name", "reviewer", "--task", "Review the 2.4 branch.", "--harness", "claude", "--model", "opus"]).Errors);
        Assert.All(["--name", "--task", "--harness", "--model"], name => Assert.Contains(agent.Options, option => option.Name == name));

        // Every kind takes extra --Key value pairs as token values (an agent's Prompt setting can use them).
        Assert.Empty(root.Parse(["run", "command", "--name", "Deploy", "--Tenant", "prod"]).Errors);
        Assert.Empty(root.Parse(["run", "workflow", "--name", "Deploy", "--Tenant", "prod"]).Errors);
        Assert.Empty(root.Parse(["run", "agent", "--name", "reviewer", "--Branch", "release/2.4"]).Errors);

        // The old --target form is gone, and run alone only groups its subcommands.
        Assert.NotEmpty(root.Parse(["run", "--target", "agent"]).Errors);
        Assert.NotEmpty(root.Parse(["run"]).Errors);
    }

    [Fact]
    public void ShellCompletion_ShouldOfferAgentBookmarksAndNamesForRunAndSet()
    {
        AgentService.Install(new Agent { Name = "release-reviewer", Description = "Reviews releases", Bookmark = "Release" });
        AgentService.Install(new Agent { Name = "ticket-triager", Description = "Triages tickets" });
        CommandService.Create("not-an-agent", "echo command", folderPath: "Commands");
        var completion = new ShellCompletionProvider(CommandsRouter.BuildRootCommand(), new Dictionary<string, string>());
        IEnumerable<string> Complete(string line) => completion.GetCompletions(line, line.Length).Items.Select(item => item.Label);

        Assert.Equal(["release-reviewer", "ticket-triager"], Complete("run agent --name "));
        // A bookmark typed anyway does not narrow 'run agent', which finds agents by name alone.
        Assert.Equal(["release-reviewer", "ticket-triager"], Complete("run agent --bookmark Release --name "));
        Assert.Empty(Complete("run agent --bookmark "));
        Assert.Equal(["/", "Release"], Complete("agents set --bookmark "));
        Assert.Equal(["ticket-triager"], Complete("agents set --bookmark / --name "));
        Assert.Equal(AgentService.GetTools().Select(tool => tool.Id).Order(StringComparer.OrdinalIgnoreCase), Complete("run agent --harness "));
        Assert.Contains("local", Complete("agents set --harness "));
    }

    [Fact]
    public void Set_ShouldCreateAgentsInBookmarksAndReportReferencesThatCannotRunYet()
    {
        using var console = new ConsoleScope(width: 300);
        var file = Path.Combine(_storage.Root, "instructions.md");
        File.WriteAllText(file, "# Reviewer\n\nCheck everything.");

        Invoke("set", "--name", "team-base", "--description", "Team defaults", "--harness", "claude", "--model", "opus", "--mcpservers", "*");
        Invoke("set", "--bookmark", "Release/Checks", "--name", "reviewer", "--description", "Reviews releases", "--extends", "team-base",
            "--file", file, "--mcpservers", "missing-server", "--command", "custom-acp", "--args", "[\"--stdio\"]");

        var reviewer = AgentService.GetByName("reviewer")!;
        Assert.Equal("Release/Checks", reviewer.Bookmark);
        Assert.Equal("team-base", reviewer.Extends);
        Assert.Equal("# Reviewer\n\nCheck everything.", reviewer.Instructions);
        Assert.Equal(["missing-server"], reviewer.McpServers);
        Assert.Equal("custom-acp", reviewer.Runtime!.Command);
        Assert.Null(reviewer.Runtime.Tool);
        Assert.Equal(["--stdio"], reviewer.Runtime.Args!);
        Assert.Null(AgentService.GetByName("team-base")!.Bookmark);
        Assert.Equal([Agent.All], AgentService.GetByName("team-base")!.McpServers);
        Assert.Equal(("claude", "opus"), (AgentService.GetByName("team-base")!.Runtime!.Tool, AgentService.GetByName("team-base")!.Runtime!.Model));
        Assert.Contains("Agent added successfully!", console.Output);
        Assert.Contains("'missing-server'", console.Output);
        Assert.Contains("byo run agent --name reviewer --harness <harness> --model <model> --task", console.Output);
        Assert.Contains("byo run agent --name team-base --harness claude --model opus --task", console.Output);
    }

    [Fact]
    public void Set_ShouldInstallAHubAndSpokePackageFromItsFolderOrHub()
    {
        using var console = new ConsoleScope(width: 300);
        var package = CreatePackage("agent-architect", "Designs agents.", "# Agent Architect\n\nLoad `playbooks/discovery.md` in Phase 1.");

        Invoke("set", "--path", package, "--bookmark", "Factory", "--harness", "claude");

        var installed = AgentService.GetByName("agent-architect")!;
        Assert.Equal(("Designs agents.", "Factory", "claude"), (installed.Description, installed.Bookmark, installed.Runtime!.Tool));
        Assert.StartsWith("# Agent Architect", installed.Instructions);
        Assert.True(File.Exists(Path.Combine(installed.DirectoryPath!, "playbooks", "discovery.md")));
        Assert.Contains("Hub-and-Spoke package installed at", console.Output);
    }

    [Theory]
    [InlineData("description")]
    [InlineData("instructions")]
    [InlineData("file")]
    [InlineData("other-name")]
    [InlineData("missing")]
    public async Task Set_ShouldRefuseHubFieldsAndMismatchesForAPackage(string scenario)
    {
        using var console = new ConsoleScope();
        var handler = new AgentSetHandler { Path = CreatePackage("hubbed", "From the hub.", "Hub body.") };
        switch (scenario)
        {
            case "description": handler.Description = "Override"; break;
            case "instructions": handler.Instructions = "Override"; break;
            case "file": handler.File = "unused.md"; break;
            case "other-name": handler.Name = "other"; break;
            case "missing": handler.Path = Path.Combine(_storage.Root, "missing"); break;
        }

        Assert.NotNull(await Record.ExceptionAsync(handler.ExecuteAsync));
        Assert.Empty(AgentService.GetList());
    }

    [Fact]
    public async Task Set_ShouldReplaceAnExistingAgentOnlyAfterConfirmation()
    {
        using var console = new ConsoleScope(interactive: true);
        AgentService.Install(new Agent { Name = "reviewer", Description = "First", McpServers = ["old-server"] });

        console.Input.PushTextWithEnter("n");
        await new AgentSetHandler { Name = "reviewer", Description = "Second" }.ExecuteAsync();
        Assert.Equal("First", AgentService.GetByName("reviewer")!.Description);
        Assert.Contains("Agent update cancelled.", console.Output);

        console.Input.PushTextWithEnter("y");
        await new AgentSetHandler { Name = "reviewer", Description = "Second", Bookmark = "Ops" }.ExecuteAsync();
        var replaced = AgentService.GetByName("reviewer")!;
        Assert.Equal(("Second", "Ops"), (replaced.Description, replaced.Bookmark));
        Assert.Empty(replaced.McpServers);
        Assert.Contains("Agent updated successfully!", console.Output);
    }

    [Fact]
    public async Task Set_ShouldRefuseToReplaceAnAgentFromAScript()
    {
        using var console = new ConsoleScope();
        AgentService.Install(new Agent { Name = "reviewer", Description = "First" });

        await Assert.ThrowsAsync<InvalidOperationException>(new AgentSetHandler { Name = "reviewer", Description = "Second" }.ExecuteAsync);
        Assert.Equal("First", AgentService.GetByName("reviewer")!.Description);
    }

    [Theory]
    [InlineData("no-name")]
    [InlineData("no-description")]
    [InlineData("both-instructions")]
    [InlineData("args-without-runtime")]
    [InlineData("model-without-runtime")]
    [InlineData("invalid-name")]
    [InlineData("unknown-harness")]
    [InlineData("missing-base")]
    public async Task Set_ShouldRejectInvalidOptionsWithoutInstalling(string scenario)
    {
        using var console = new ConsoleScope();
        var handler = new AgentSetHandler { Name = "agent", Description = "Agent" };
        switch (scenario)
        {
            case "no-name": handler.Name = null; break;
            case "no-description": handler.Description = null; break;
            case "both-instructions": handler.Instructions = "Inline"; handler.File = "unused.md"; break;
            case "args-without-runtime": handler.Args = "[\"--x\"]"; break;
            case "model-without-runtime": handler.Model = "opus"; break;
            case "invalid-name": handler.Name = "Not Valid"; break;
            case "unknown-harness": handler.Harness = "unknown-harness"; break;
            case "missing-base": handler.Extends = "missing"; break;
        }

        Assert.NotNull(await Record.ExceptionAsync(handler.ExecuteAsync));
        Assert.Empty(AgentService.GetList());
    }

    [Fact]
    public async Task List_ShouldGroupAgentsByBookmarkShowPackagesAndFlagAgentsThatCannotRun()
    {
        using var console = new ConsoleScope(width: 300);
        await new AgentListHandler().ExecuteAsync();
        Assert.Contains("No agents found. Use 'byo agents set' to create an agent.", console.Output);

        AgentService.Install(new Agent { Name = "team-base", Description = "Team defaults", Runtime = new AgentRuntime { Tool = "codex", Model = "gpt-fast" } });
        AgentService.Install(new Agent
        {
            Name = "release-reviewer", Description = "Reviews releases", Bookmark = "Release", Extends = "team-base",
            McpServers = ["missing-server"], Instructions = "Line one.\nLine two."
        });
        AgentService.Install(AgentService.ReadPackage(CreatePackage("architect", "Designs agents.", "Hub body.")));

        await new AgentListHandler().ExecuteAsync();

        var output = console.Output;
        Assert.True(output.IndexOf("(root)", StringComparison.Ordinal) < output.IndexOf("Release", StringComparison.Ordinal));
        Assert.Contains("Runtime: codex, model gpt-fast", output);
        Assert.Contains("Runtime: inherited", output);
        Assert.Contains("Instructions: 2 line(s)", output);
        Assert.Contains("Package: Hub-and-Spoke", output);
        Assert.Contains("in the hub", output);
        Assert.Contains("Cannot run:", output);
        Assert.Contains("'missing-server'", output);
        Assert.Contains("Total agents: 3", output);
    }

    [Fact]
    public async Task Delete_ShouldNavigateBookmarksConfirmAndKeepBaseAgentsThatAreStillExtended()
    {
        using var console = new ConsoleScope(interactive: true);
        await new AgentDeleteHandler().ExecuteAsync();
        Assert.Contains("No agents found that can be deleted.", console.Output);

        AgentService.Install(new Agent { Name = "alpha", Description = "Base" });
        AgentService.Install(new Agent { Name = "beta", Description = "Child", Extends = "alpha" });

        console.PushKeys(ConsoleKey.Enter, ConsoleKey.DownArrow, ConsoleKey.Enter);
        await new AgentDeleteHandler().ExecuteAsync();
        Assert.Equal(2, AgentService.GetList().Count);
        Assert.Contains("Deletion cancelled.", console.Output);

        console.PushKeys(ConsoleKey.Enter, ConsoleKey.Enter);
        Assert.Contains("'beta'", (await Assert.ThrowsAsync<InvalidOperationException>(new AgentDeleteHandler().ExecuteAsync)).Message);

        console.PushKeys(ConsoleKey.DownArrow, ConsoleKey.Enter, ConsoleKey.Enter);
        await new AgentDeleteHandler().ExecuteAsync();
        Assert.Equal("alpha", Assert.Single(AgentService.GetList()).Name);
        Assert.Contains("Agent 'beta' deleted successfully.", console.Output);
    }

    [Theory]
    [InlineData("both-prompts")]
    [InlineData("blank-prompt-file")]
    [InlineData("blank-task")]
    [InlineData("no-prompt-in-script")]
    [InlineData("no-name-in-script")]
    [InlineData("no-harness-in-script")]
    [InlineData("no-model-in-script")]
    [InlineData("blank-harness-option")]
    [InlineData("blank-model-option")]
    [InlineData("unknown-harness-option")]
    [InlineData("invalid-policy")]
    [InlineData("prompt-in-script")]
    [InlineData("timeout-zero")]
    [InlineData("timeout-text")]
    [InlineData("timeout-overflow")]
    [InlineData("max-turns-zero")]
    [InlineData("max-turns-text")]
    [InlineData("max-turns-fraction")]
    [InlineData("max-cost-zero")]
    [InlineData("max-cost-negative")]
    [InlineData("max-cost-dollar-sign")]
    [InlineData("missing-file")]
    [InlineData("unknown-agent")]
    public async Task Run_ShouldRejectInvalidSettingsBeforeLaunching(string scenario)
    {
        using var console = new ConsoleScope();
        AgentService.Install(new Agent
        {
            Name = "reviewer", Description = "Reviewer", Runtime = new AgentRuntime { Command = "must-not-launch" }
        });
        AgentService.Install(new Agent { Name = "portable", Description = "No runtime" });
        Set("reviewer", "Prompt", "Hello");
        // Should a scenario get past its checks, the run stops at the missing folder instead of starting the tool.
        SetDefault("Directory", Path.Combine(_storage.Root, "missing"));
        var handler = new RunAgentHandler { Name = "reviewer", Harness = "claude", Model = "sonnet" };
        switch (scenario)
        {
            case "both-prompts": Set("reviewer", "PromptFile", "unused.md"); break;
            case "blank-task": handler.Task = " "; break;
            case "blank-prompt-file": Set("reviewer", "Prompt", " "); File.WriteAllText(Path.Combine(_storage.Root, "blank.md"), " "); Set("reviewer", "PromptFile", Path.Combine(_storage.Root, "blank.md")); break;
            case "no-prompt-in-script": handler.Name = "portable"; break;
            case "no-name-in-script": handler.Name = null; break;
            case "no-harness-in-script": handler.Harness = null; break;
            case "no-model-in-script": handler.Model = null; break;
            case "blank-harness-option": handler.Harness = " "; break;
            case "blank-model-option": handler.Model = ""; break;
            case "unknown-harness-option": handler.Harness = "windsurf"; break;
            case "invalid-policy": SetDefault("Permissions", "always"); break;
            case "prompt-in-script": Set("reviewer", "Permissions", "prompt"); break;
            case "timeout-zero": SetDefault("Timeout", "0"); break;
            case "timeout-text": Set("reviewer", "Timeout", "forever"); break;
            case "timeout-overflow": Set("reviewer", "Timeout", "4294968"); break;
            case "max-turns-zero": SetDefault("MaxTurns", "0"); break;
            case "max-turns-text": Set("reviewer", "MaxTurns", "lots"); break;
            case "max-turns-fraction": Set("reviewer", "MaxTurns", "2.5"); break;
            case "max-cost-zero": Set("reviewer", "MaxCostUsd", "0"); break;
            case "max-cost-negative": SetDefault("MaxCostUsd", "-1"); break;
            case "max-cost-dollar-sign": Set("reviewer", "MaxCostUsd", "$5"); break;
            case "missing-file": Set("reviewer", "Prompt", " "); Set("reviewer", "PromptFile", Path.Combine(_storage.Root, "missing.md")); break;
            case "unknown-agent": handler.Name = "missing"; break;
        }
        var exception = await Record.ExceptionAsync(handler.ExecuteAsync);
        Assert.NotNull(exception);
        Assert.True(exception is ArgumentException or KeyNotFoundException or FileNotFoundException, exception.ToString());
    }

    [Fact]
    public async Task Run_ShouldReadPerAgentSettingsBeforeSharedDefaultsAndNameTheKeyInErrors()
    {
        using var console = new ConsoleScope();
        AgentService.Install(new Agent { Name = "reviewer", Description = "Reviewer", Runtime = new AgentRuntime { Command = "must-not-launch" } });
        SetDefault("Prompt", "Shared prompt");
        SetDefault("Timeout", "forever");
        Set("reviewer", "Timeout", "30");
        var missing = Path.Combine(_storage.Root, "missing");
        SetDefault("Directory", missing);

        // The agent's own Timeout wins over the broken default, so the run gets as far as the working directory.
        await Assert.ThrowsAsync<DirectoryNotFoundException>(new RunAgentHandler { Name = "reviewer", Harness = "claude", Model = "sonnet" }.ExecuteAsync);

        Set("reviewer", "Timeout", " ");
        Assert.Contains("System:Agents:Timeout", (await Assert.ThrowsAsync<ArgumentException>(
            new RunAgentHandler { Name = "reviewer", Harness = "claude", Model = "sonnet" }.ExecuteAsync)).Message);
    }

    [Fact]
    public async Task Run_ShouldWarnAboutTheRetiredToolAndModelSettings()
    {
        using var console = new ConsoleScope(width: 300);
        AgentService.Install(new Agent { Name = "reviewer", Description = "Reviewer", Runtime = new AgentRuntime { Command = "must-not-launch" } });
        Set("reviewer", "Prompt", "Hello");
        Set("reviewer", "Directory", Path.Combine(_storage.Root, "missing"));
        SetDefault("Tool", "copilot");
        Set("reviewer", "Model", "gpt-5");

        // The settings no longer choose anything: the run goes ahead on --harness and --model, and says so.
        await Assert.ThrowsAsync<DirectoryNotFoundException>(new RunAgentHandler { Name = "reviewer", Harness = "claude", Model = "sonnet" }.ExecuteAsync);
        Assert.Contains("Setting 'System:Agents:Tool' is no longer used", console.Output);
        Assert.Contains("Setting 'System:Agents:reviewer:Model' is no longer used", console.Output);
    }

    [Fact]
    public void Budget_ShouldReadMaxTurnsAndMaxCostUsdPerAgentThenSharedAndNameTheirKeys()
    {
        Assert.Equal(new AgentRunBudget(null, null, "System:Agents:reviewer:MaxTurns", "System:Agents:reviewer:MaxCostUsd"),
            RunAgentHandler.ReadBudget(new RunAgentHandler.AgentRunSettings("reviewer")));

        SetDefault("MaxTurns", "40");
        Set("reviewer", "MaxCostUsd", " 2.50 ");
        Assert.Equal(new AgentRunBudget(40, 2.5m, "System:Agents:MaxTurns", "System:Agents:reviewer:MaxCostUsd"),
            RunAgentHandler.ReadBudget(new RunAgentHandler.AgentRunSettings("reviewer")));

        Set("reviewer", "MaxTurns", "12");
        SetDefault("MaxCostUsd", "free");
        // The agent's own value wins, so a broken shared default only fails the agents that use it.
        Assert.Equal(12, RunAgentHandler.ReadBudget(new RunAgentHandler.AgentRunSettings("reviewer")).MaxTurns);
        Assert.Contains("'System:Agents:MaxCostUsd'", Assert.Throws<ArgumentException>(() =>
            RunAgentHandler.ReadBudget(new RunAgentHandler.AgentRunSettings("other"))).Message);
    }

    [Fact]
    public async Task Run_ShouldFindAgentsByNameAloneInAnyBookmark()
    {
        using var console = new ConsoleScope();
        AgentService.Install(new Agent
        {
            Name = "reviewer", Description = "Reviewer", Bookmark = "Ops", Runtime = new AgentRuntime { Command = "must-not-launch" }
        });
        Set("reviewer", "Prompt", "Hello");
        Set("reviewer", "Directory", Path.Combine(_storage.Root, "missing"));

        // A missing working directory fails after the agent is found and before anything launches.
        await Assert.ThrowsAsync<DirectoryNotFoundException>(new RunAgentHandler { Name = "reviewer", Harness = "claude", Model = "sonnet" }.ExecuteAsync);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(new RunAgentHandler { Name = "REVIEWER", Harness = "codex", Model = "default" }.ExecuteAsync);
        Assert.Contains("'other'", (await Assert.ThrowsAsync<KeyNotFoundException>(new RunAgentHandler
        {
            Name = "other", Harness = "claude", Model = "sonnet"
        }.ExecuteAsync)).Message);
    }

    [Fact]
    public async Task Run_ShouldWarnWhenNoAgentsAreInstalled()
    {
        using var console = new ConsoleScope();
        await new RunAgentHandler().ExecuteAsync();
        Assert.Contains("No agents found. Use 'byo agents set' to create an agent.", console.Output);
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
        Assert.Equal(expected, await RunAgentHandler.SelectPermissionAsync(request, policy, CancellationToken.None));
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
        Assert.Null(await RunAgentHandler.SelectPermissionAsync(request, "allow", CancellationToken.None));
        Assert.Contains("denied", console.Output);
    }

    [Fact]
    public async Task Run_ShouldAskTheAgentToDoTheTaskAndFallBackToThePromptSettings()
    {
        using var console = new ConsoleScope();
        var settings = new RunAgentHandler.AgentRunSettings("reviewer");

        // Without a task or a prompt setting, a script explains how to give the agent its request.
        Assert.Contains("--task", (await Assert.ThrowsAsync<ArgumentException>(() => RunAgentHandler.ReadPromptAsync(settings, null))).Message);

        // The Prompt setting gets token replacement like every setting; the --task request wins and is sent as written,
        // so template syntax in a request survives.
        SettingsService.Update("Release:Branch", "release/2.4");
        Set("reviewer", "Prompt", "Review {{Release:Branch}}.");
        Assert.Equal("Review release/2.4.", await RunAgentHandler.ReadPromptAsync(settings, null));
        Assert.Equal("Fix the {{customer.name}} placeholder in {{Release:Branch}}.",
            await RunAgentHandler.ReadPromptAsync(settings, "Fix the {{customer.name}} placeholder in {{Release:Branch}}."));
        await Assert.ThrowsAsync<ArgumentException>(() => RunAgentHandler.ReadPromptAsync(settings, " "));
    }

    [Fact]
    public async Task Run_ShouldNotNeedAPromptSettingWhenATaskIsGiven()
    {
        using var console = new ConsoleScope();
        AgentService.Install(new Agent { Name = "reviewer", Description = "Reviewer", Runtime = new AgentRuntime { Command = "must-not-launch" } });
        Set("reviewer", "Directory", Path.Combine(_storage.Root, "missing"));

        // A missing working directory fails after the task is accepted and before anything launches.
        await Assert.ThrowsAsync<DirectoryNotFoundException>(new RunAgentHandler
        {
            Name = "reviewer", Task = "Review the 2.4 release branch.", Harness = "claude", Model = "sonnet"
        }.ExecuteAsync);
    }

    [Fact]
    public void Run_ShouldLaunchTheNamedToolAndKeepTheAgentsOwnLauncherOnlyForThatTool()
    {
        AgentService.Install(new Agent
        {
            Name = "reviewer", Description = "Reviewer",
            Runtime = new AgentRuntime { Tool = "copilot", Command = "custom-acp", Args = ["--stdio"], Model = "gpt-5" }
        });
        AgentService.Install(new Agent { Name = "portable", Description = "No runtime" });
        var reviewer = AgentService.Compose("reviewer");

        // The agent's runtime is for copilot, so a copilot run keeps its launcher override.
        var own = RunAgentHandler.ResolveLauncher(reviewer, "COPILOT");
        Assert.Equal("custom-acp", own.Command);
        Assert.Equal(["--stdio"], own.Arguments);

        // Any other tool starts that tool's built-in launcher; an agent without a runtime runs on any tool.
        Assert.Equal("claude-agent-acp", RunAgentHandler.ResolveLauncher(reviewer, "claude").Command);
        Assert.Equal("codex-acp", RunAgentHandler.ResolveLauncher(AgentService.Compose("portable"), "codex").Command);
        Assert.Throws<ArgumentException>(() => RunAgentHandler.ResolveLauncher(reviewer, "windsurf"));
    }

    [Theory]
    [InlineData("both")]
    [InlineData("neither-in-script")]
    [InlineData("unknown-agent")]
    [InlineData("unknown-harness")]
    [InlineData("agent-without-runtime")]
    public async Task ModelList_ShouldRejectInvalidInputBeforeLaunching(string scenario)
    {
        using var console = new ConsoleScope();
        AgentService.Install(new Agent { Name = "portable", Description = "No runtime" });
        var handler = new AgentModelListHandler();
        switch (scenario)
        {
            case "both": handler.Harness = "claude"; handler.Name = "portable"; break;
            case "neither-in-script": break;
            case "unknown-agent": handler.Name = "missing"; break;
            case "unknown-harness": handler.Harness = "windsurf"; break;
            case "agent-without-runtime": handler.Name = "portable"; break;
        }

        var exception = await Record.ExceptionAsync(handler.ExecuteAsync);
        Assert.True(exception is ArgumentException or KeyNotFoundException, exception?.ToString());
    }

    private static void Set(string agent, string option, string value) =>
        SettingsService.Update(RunAgentHandler.AgentRunSettings.AgentKey(agent, option), value);

    private static void SetDefault(string option, string value) =>
        SettingsService.Update(RunAgentHandler.AgentRunSettings.DefaultKey(option), value);

    private string CreatePackage(string name, string description, string body)
    {
        var directory = Path.Combine(_storage.Root, "packages", name);
        Directory.CreateDirectory(Path.Combine(directory, "playbooks"));
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\ndescription: {description}\nversion: 1.0.0\n---\n\n{body}\n");
        File.WriteAllText(Path.Combine(directory, "playbooks", "discovery.md"), "Discovery steps.");
        return directory;
    }

    private static void Invoke(params string[] args)
    {
        var parsed = CommandsRouter.BuildRootCommand().Parse(["agents", .. args]);
        Assert.Empty(parsed.Errors);
        parsed.Invoke();
    }

    public void Dispose() => _storage.Dispose();
}
