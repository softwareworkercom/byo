using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

public sealed class AgentServiceTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new();

    [Fact]
    public void Agents_ShouldLiveAlongsideOtherByoFiles()
    {
        Assert.Equal(Path.Combine(SystemConstants.USER_PROFILE_FOLDER, "agents.json"), SystemConstants.STORAGE_AGENTS_FILE);
        Assert.Equal(Path.Combine(SystemConstants.USER_PROFILE_FOLDER, "agents"), SystemConstants.STORAGE_AGENTS_DIRECTORY);
        Assert.Equal(Path.Combine(_storage.Root, "agents.json"), AgentService.AgentsFilePath);
        Assert.Empty(AgentService.GetList());
        Assert.Null(AgentService.GetByName("missing"));
        Assert.False(File.Exists(AgentService.AgentsFilePath));
    }

    [Fact]
    public void Tools_ShouldListEveryAcpLauncherOnce()
    {
        var tools = AgentService.GetTools();
        Assert.Equal(18, tools.Count);
        Assert.Equal(tools.Count, tools.Select(tool => tool.Id).Distinct().Count());
        Assert.Equal(("Claude Code", "claude-agent-acp"), (tools[0].DisplayName, tools[0].Command));
        Assert.All(tools, tool => Assert.False(string.IsNullOrWhiteSpace(tool.Command)));
    }

    [Fact]
    public void Install_ShouldRoundTripAReadableDefinitionKeyedByName()
    {
        var installed = AgentService.Install(new Agent
        {
            Name = "release-reviewer",
            Description = "Reviews a release candidate.",
            Bookmark = "Release",
            Runtime = new AgentRuntime { Tool = "claude", Model = "opus" },
            McpServers = ["github"],
            Instructions = "# Role\n\nReview the release."
        });

        Assert.Equal("release-reviewer", installed.Name);
        Assert.Equal("Release", installed.Bookmark);
        Assert.Equal("claude", installed.Runtime!.Tool);
        Assert.Equal("opus", AgentService.GetByName("release-reviewer")!.Runtime!.Model);
        Assert.Null(installed.Runtime.Command);
        Assert.Null(installed.DirectoryPath);
        Assert.Equal("# Role\n\nReview the release.", AgentService.GetByName("RELEASE-REVIEWER")!.Instructions);

        using var document = JsonDocument.Parse(File.ReadAllText(AgentService.AgentsFilePath));
        var stored = document.RootElement.GetProperty("agents").GetProperty("release-reviewer");
        Assert.False(stored.TryGetProperty("name", out _));
        Assert.False(stored.TryGetProperty("extends", out _));
        Assert.False(stored.TryGetProperty("package", out _));
        Assert.Equal("claude", stored.GetProperty("runtime").GetProperty("tool").GetString());
        Assert.Equal("github", stored.GetProperty("mcpServers")[0].GetString());
    }

    [Fact]
    public void Install_ShouldReplaceOnlyWhenOverwriteIsRequested()
    {
        AgentService.Install(new Agent { Name = "helper", Description = "First" });

        Assert.Throws<InvalidOperationException>(() => AgentService.Install(new Agent { Name = "helper", Description = "Second" }));
        Assert.Equal("First", AgentService.GetByName("helper")!.Description);

        AgentService.Install(new Agent { Name = "helper", Description = "Second" }, overwrite: true);
        Assert.Equal("Second", Assert.Single(AgentService.GetList()).Description);
    }

    [Theory]
    [InlineData("name-uppercase")]
    [InlineData("name-double-hyphen")]
    [InlineData("description-missing")]
    [InlineData("description-too-long")]
    [InlineData("instructions-null")]
    [InlineData("extends-self")]
    [InlineData("extends-invalid")]
    [InlineData("runtime-empty")]
    [InlineData("runtime-blank-command")]
    [InlineData("runtime-unknown-tool")]
    [InlineData("runtime-null-argument")]
    [InlineData("runtime-blank-model")]
    [InlineData("mcp-blank")]
    [InlineData("mcp-duplicate")]
    [InlineData("mcp-null")]
    public void Install_ShouldRejectInvalidDefinitionsWithoutSaving(string scenario)
    {
        var agent = new Agent { Name = "valid-agent", Description = "Valid" };
        switch (scenario)
        {
            case "name-uppercase": agent.Name = "Valid-Agent"; break;
            case "name-double-hyphen": agent.Name = "valid--agent"; break;
            case "description-missing": agent.Description = " "; break;
            case "description-too-long": agent.Description = new string('x', 1025); break;
            case "instructions-null": agent.Instructions = null!; break;
            case "extends-self": agent.Extends = "valid-agent"; break;
            case "extends-invalid": agent.Extends = "Not Valid"; break;
            case "runtime-empty": agent.Runtime = new AgentRuntime(); break;
            case "runtime-blank-command": agent.Runtime = new AgentRuntime { Command = " " }; break;
            case "runtime-unknown-tool": agent.Runtime = new AgentRuntime { Tool = "windsurf" }; break;
            case "runtime-null-argument": agent.Runtime = new AgentRuntime { Command = "adapter", Args = [null!] }; break;
            case "runtime-blank-model": agent.Runtime = new AgentRuntime { Tool = "claude", Model = " " }; break;
            case "mcp-blank": agent.McpServers = [" "]; break;
            case "mcp-duplicate": agent.McpServers = ["GitHub", "github"]; break;
            case "mcp-null": agent.McpServers = null!; break;
        }

        Assert.Throws<ArgumentException>(() => AgentService.Install(agent));
        Assert.False(File.Exists(AgentService.AgentsFilePath));
    }

    [Fact]
    public void Install_ShouldRequireAnInstalledBaseAndRejectExtendsCycles()
    {
        Assert.Throws<KeyNotFoundException>(() => AgentService.Install(new Agent { Name = "child", Description = "Child", Extends = "base" }));

        AgentService.Install(new Agent { Name = "base", Description = "Base" });
        AgentService.Install(new Agent { Name = "middle", Description = "Middle", Extends = "base" });
        AgentService.Install(new Agent { Name = "child", Description = "Child", Extends = "middle" });

        var exception = Assert.Throws<ArgumentException>(() =>
            AgentService.Install(new Agent { Name = "base", Description = "Base", Extends = "child" }, overwrite: true));
        Assert.Contains("already extends", exception.Message);
        Assert.Null(AgentService.GetByName("base")!.Extends);
    }

    [Fact]
    public void Delete_ShouldRemoveAnAgentOnlyWhenNoOtherAgentExtendsIt()
    {
        AgentService.Install(new Agent { Name = "base", Description = "Base" });
        AgentService.Install(new Agent { Name = "child", Description = "Child", Extends = "base" });

        Assert.Contains("'child'", Assert.Throws<InvalidOperationException>(() => AgentService.Delete("base")).Message);
        Assert.Equal(2, AgentService.GetList().Count);

        AgentService.Delete("child");
        AgentService.Delete("BASE");
        Assert.Empty(AgentService.GetList());
        Assert.Throws<KeyNotFoundException>(() => AgentService.Delete("base"));
    }

    [Fact]
    public void Compose_ShouldInheritTheNearestRuntimeAndCombineMcpServersBaseFirstWithoutDuplicates()
    {
        McpService.Update("github", new McpServerConfiguration { Type = McpTransportType.Http, Url = "https://example.com/github" });
        McpService.Update("Jira", new McpServerConfiguration { Type = McpTransportType.Http, Url = "https://example.com/jira" });
        McpService.Update("unused", new McpServerConfiguration { Type = McpTransportType.Http, Url = "https://example.com/unused" });
        AgentService.Install(new Agent
        {
            Name = "team-base", Description = "Team defaults", Runtime = new AgentRuntime { Tool = "copilot" },
            McpServers = ["github"], Instructions = "Base instructions."
        });
        AgentService.Install(new Agent { Name = "reviewer", Description = "Reviewer", Extends = "team-base", McpServers = ["jira", "github"] });
        AgentService.Install(new Agent
        {
            Name = "release-reviewer", Description = "Release reviewer", Extends = "reviewer",
            Runtime = new AgentRuntime { Tool = "claude" }, Instructions = "Leaf instructions."
        });

        var reviewer = AgentService.Compose("reviewer");
        Assert.Equal(["team-base", "reviewer"], reviewer.Lineage.Select(agent => agent.Name));
        Assert.Equal("copilot", reviewer.Runtime!.Tool);
        Assert.Equal(["github", "Jira"], reviewer.McpServers.Keys);
        Assert.Equal("https://example.com/jira", reviewer.McpServers["jira"].Url);

        var leaf = AgentService.Compose("release-reviewer");
        Assert.Equal(("release-reviewer", "Release reviewer"), (leaf.Name, leaf.Description));
        Assert.Equal(["team-base", "reviewer", "release-reviewer"], leaf.Lineage.Select(agent => agent.Name));
        Assert.Equal("claude", leaf.Runtime!.Tool);
        Assert.DoesNotContain("unused", leaf.McpServers.Keys);
    }

    [Fact]
    public void Compose_ShouldExpandTheMcpWildcardAtRunTimeAndFailOnMissingServers()
    {
        AgentService.Install(new Agent { Name = "everything", Description = "All", McpServers = [Agent.All] });
        AgentService.Install(new Agent { Name = "connected", Description = "Connected", McpServers = ["missing-server"] });
        Assert.Null(AgentService.Compose("everything").Runtime);
        Assert.Empty(AgentService.Compose("everything").McpServers);

        McpService.Update("local", new McpServerConfiguration { Command = "server" });

        Assert.Equal(["local"], AgentService.Compose("everything").McpServers.Keys);
        Assert.Contains("'missing-server'", Assert.Throws<KeyNotFoundException>(() => AgentService.Compose("connected")).Message);
        Assert.Throws<KeyNotFoundException>(() => AgentService.Compose("not-installed"));
    }

    [Fact]
    public void Load_ShouldRejectHandEditedCyclesMissingBasesAndInvalidEntries()
    {
        File.WriteAllText(AgentService.AgentsFilePath, """
            { "agents": {
                "one": { "description": "One", "extends": "two" },
                "two": { "description": "Two", "extends": "one" },
                "orphan": { "description": "Orphan", "extends": "gone" }
            } }
            """);
        Assert.Contains("circular", Assert.Throws<InvalidDataException>(() => AgentService.Compose("one")).Message);
        Assert.Contains("'gone'", Assert.Throws<KeyNotFoundException>(() => AgentService.Compose("orphan")).Message);

        File.WriteAllText(AgentService.AgentsFilePath, """{ "agents": { "BadName": { "description": "Bad" } } }""");
        Assert.Throws<InvalidDataException>(AgentService.GetList);
        File.WriteAllText(AgentService.AgentsFilePath, """{ "agents": { "typo": { "description": "Typo", "skills": [] } } }""");
        Assert.Throws<JsonException>(AgentService.GetList);
        File.WriteAllText(AgentService.AgentsFilePath, """{ "agents": { "empty": null } }""");
        Assert.Throws<InvalidDataException>(AgentService.GetList);
    }

    [Fact]
    public void ReadPackage_ShouldTakeTheNameDescriptionAndInstructionsFromTheHub()
    {
        var package = CreatePackage("agent-architect", """
            ---
            name: agent-architect
            description: "Designs agents: hub, spokes, and a CLI."
            version: 5.0.0
            tools: Read, Glob, Grep, Bash
            skills:
              - skill-creator
            ---

            # Agent Architect

            Load `playbooks/discovery_interview.md` in Phase 1.
            """);

        var fromFolder = AgentService.ReadPackage(package);
        var fromHub = AgentService.ReadPackage(Path.Combine(package, "agent-architect.md"));

        Assert.Equal("agent-architect", fromFolder.Name);
        Assert.Equal("Designs agents: hub, spokes, and a CLI.", fromFolder.Description);
        Assert.Equal("# Agent Architect\n\nLoad `playbooks/discovery_interview.md` in Phase 1.", fromFolder.Instructions.TrimEnd());
        Assert.Equal(package, fromFolder.DirectoryPath);
        Assert.Equal(fromFolder.Instructions, fromHub.Instructions);
        Assert.Equal(package, fromHub.DirectoryPath);
    }

    [Fact]
    public void ReadPackage_ShouldReadBlockScalarsAndRejectHubsThatAreMissingOrMalformed()
    {
        var folded = CreatePackage("folded", "---\nname: folded\ndescription: >\n  Reviews pull requests\n  against the rubric.\n---\nBody.");
        Assert.Equal("Reviews pull requests against the rubric.", AgentService.ReadPackage(folded).Description);

        Assert.Throws<FileNotFoundException>(() => AgentService.ReadPackage(Path.Combine(_storage.Root, "missing")));
        var noHub = Path.Combine(_storage.Root, "packages", "no-hub");
        Directory.CreateDirectory(noHub);
        File.WriteAllText(Path.Combine(noHub, "README.md"), "# Not a hub");
        Assert.Throws<FileNotFoundException>(() => AgentService.ReadPackage(noHub));
        Assert.Throws<InvalidDataException>(() => AgentService.ReadPackage(CreatePackage("plain", "# No frontmatter")));
        Assert.Throws<InvalidDataException>(() => AgentService.ReadPackage(CreatePackage("open", "---\nname: open\ndescription: Open")));
        Assert.Throws<InvalidDataException>(() => AgentService.ReadPackage(CreatePackage("nameless", "---\ndescription: No name\n---\nBody")));
        Assert.Throws<InvalidDataException>(() => AgentService.ReadPackage(CreatePackage("renamed", "---\nname: other\ndescription: Mismatch\n---\nBody")));
    }

    [Fact]
    public void InstallPackage_ShouldCopyTheWholePackageAndKeepTheHubAsTheSingleSource()
    {
        var source = CreatePackage("agent-architect", "---\nname: agent-architect\ndescription: Designs agents.\n---\n# Hub\n\nLoad playbooks/build.md.");
        File.WriteAllText(Path.Combine(source, "playbooks", "build.md"), "Build steps.");
        Directory.CreateDirectory(Path.Combine(source, "scripts"));
        File.WriteAllText(Path.Combine(source, "scripts", "aa_cli.cs"), "// CLI");
        var package = AgentService.ReadPackage(source);
        package.Runtime = new AgentRuntime { Tool = "claude" };
        package.Bookmark = "Factory";

        var installed = AgentService.Install(package);

        var library = Path.Combine(AgentService.AgentsDirectoryPath, "agent-architect");
        Assert.Equal(Path.GetFullPath(library), installed.DirectoryPath);
        Assert.Equal("Build steps.", File.ReadAllText(Path.Combine(library, "playbooks", "build.md")));
        Assert.Equal("// CLI", File.ReadAllText(Path.Combine(library, "scripts", "aa_cli.cs")));
        Assert.Equal(("Designs agents.", "Factory"), (installed.Description, installed.Bookmark));
        Assert.StartsWith("# Hub", installed.Instructions);
        using (var document = JsonDocument.Parse(File.ReadAllText(AgentService.AgentsFilePath)))
        {
            var stored = document.RootElement.GetProperty("agents").GetProperty("agent-architect");
            Assert.True(stored.GetProperty("package").GetBoolean());
            Assert.Equal(string.Empty, stored.GetProperty("instructions").GetString());
        }

        // Editing the installed hub changes the agent, because the hub is read every time.
        File.WriteAllText(Path.Combine(library, "agent-architect.md"), "---\nname: agent-architect\ndescription: Edited.\n---\nEdited hub.");
        var edited = AgentService.Compose("agent-architect").Lineage[0];
        Assert.Equal(("Edited.", "Edited hub."), (edited.Description, edited.Instructions));

        // Reinstalling from the library keeps the package; it is not copied onto itself.
        var reloaded = AgentService.GetByName("agent-architect")!;
        reloaded.Runtime = new AgentRuntime { Tool = "copilot" };
        Assert.Equal("copilot", AgentService.Install(reloaded, overwrite: true).Runtime!.Tool);
        Assert.True(File.Exists(Path.Combine(library, "scripts", "aa_cli.cs")));
    }

    [Fact]
    public void InstallPackage_ShouldRefuseHubOverridesAndRemoveThePackageWhenReplacedOrDeleted()
    {
        var source = CreatePackage("hubbed", "---\nname: hubbed\ndescription: From the hub.\n---\nHub body.");
        var overridden = AgentService.ReadPackage(source);
        overridden.Instructions = "Not the hub.";
        Assert.Throws<ArgumentException>(() => AgentService.Install(overridden));
        Assert.False(Directory.Exists(Path.Combine(AgentService.AgentsDirectoryPath, "hubbed")));

        AgentService.Install(AgentService.ReadPackage(source));
        var library = Path.Combine(AgentService.AgentsDirectoryPath, "hubbed");
        Assert.True(Directory.Exists(library));

        AgentService.Install(new Agent { Name = "hubbed", Description = "Plain now", Instructions = "Plain." }, overwrite: true);
        Assert.False(Directory.Exists(library));
        Assert.Null(AgentService.GetByName("hubbed")!.DirectoryPath);

        AgentService.Install(AgentService.ReadPackage(source), overwrite: true);
        AgentService.Delete("hubbed");
        Assert.False(Directory.Exists(library));
        Assert.True(File.Exists(Path.Combine(source, "hubbed.md")));
    }

    [Fact]
    public void Compose_ShouldReportAPackageWhoseHubWentMissing()
    {
        AgentService.Install(AgentService.ReadPackage(CreatePackage("fragile", "---\nname: fragile\ndescription: Fragile.\n---\nBody.")));
        Directory.Delete(Path.Combine(AgentService.AgentsDirectoryPath, "fragile"), recursive: true);

        Assert.Single(AgentService.GetList());
        Assert.Contains("Install the package again", Assert.Throws<KeyNotFoundException>(() => AgentService.Compose("fragile")).Message);
    }

    private string CreatePackage(string name, string hub)
    {
        var directory = Path.Combine(_storage.Root, "packages", name);
        Directory.CreateDirectory(Path.Combine(directory, "playbooks"));
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), hub.Replace("\r\n", "\n"));
        return directory;
    }

    public void Dispose() => _storage.Dispose();
}
