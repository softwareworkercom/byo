using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Handlers.Skills;
using SoftwareWorker.BYO.CLI.Shell;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.CommandLine;
using System.CommandLine.Completions;

namespace SoftwareWorker.BYO.Tests;

public sealed class SkillCommandTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new();

    [Fact]
    public void Set_ShouldCreateAndUpdateSkillWithoutRemovingSupportingFiles()
    {
        using var console = new ConsoleScope();
        Invoke("set", "--name", "release", "--description", "Release [guide]", "--instructions", "# Release\nUse [safe] mode.");
        var skill = SkillService.GetByName("release")!;
        Assert.Equal("Release [guide]", skill.Description);
        Assert.Equal("# Release\nUse [safe] mode.", skill.Instructions);
        var supportingFile = Path.Combine(skill.DirectoryPath, "guide.md");
        File.WriteAllText(supportingFile, "Keep me.");

        Invoke("set", "--name", "release", "--description", "Updated", "--instructions", "New instructions.");

        Assert.Equal("Updated", SkillService.GetByName("release")!.Description);
        Assert.Equal("New instructions.", SkillService.GetByName("release")!.Instructions);
        Assert.Equal("Keep me.", File.ReadAllText(supportingFile));
        Assert.Contains("saved to the BYO library", console.Output);
    }

    [Fact]
    public void Set_ShouldReadMarkdownBodyFromFile()
    {
        using var console = new ConsoleScope();
        var file = Path.Combine(_storage.Root, "instructions with spaces.md");
        const string instructions = "# File instructions\n\nUse references/guide.md.\n";
        File.WriteAllText(file, instructions);

        Invoke("set", "--name", "from-file", "--description", "File skill", "--file", file);

        Assert.Equal(instructions, SkillService.GetByName("from-file")!.Instructions);
        Assert.Contains("saved to the BYO library", console.Output);
    }

    [Theory]
    [InlineData("neither")]
    [InlineData("both")]
    [InlineData("missing-file")]
    [InlineData("invalid-name")]
    [InlineData("long-description")]
    public void Set_ShouldReportInvalidInputWithoutSaving(string scenario)
    {
        using var console = new ConsoleScope();
        var args = new List<string>
        {
            "set", "--name", scenario == "invalid-name" ? "../outside" : "invalid",
            "--description", scenario == "long-description" ? new string('a', 1025) : "Description"
        };
        if (scenario != "neither" && scenario != "missing-file")
        {
            args.AddRange(["--instructions", "Instructions."]);
        }
        if (scenario is "both" or "missing-file")
        {
            args.AddRange(["--file", Path.Combine(_storage.Root, "missing.md")]);
        }

        Invoke([.. args]);

        Assert.Empty(SkillService.GetList());
        Assert.Contains("Failed after", console.Output);
        Assert.DoesNotContain("saved to the BYO library", console.Output);
    }

    [Fact]
    public void ListAndShow_ShouldDisplayLibraryDataWithoutInterpretingMarkup()
    {
        using var console = new ConsoleScope();
        SkillService.Create("visible", "Use [safe] mode.", "# Instructions\n[red]literal markup[/]");

        Invoke("list");
        Invoke("show", "--name", "visible");

        Assert.Contains("visible", console.Output);
        Assert.Contains("Use [safe] mode.", console.Output);
        Assert.Contains("[red]literal markup[/]", console.Output);
        Assert.Contains("Directory:", console.Output);
    }

    [Fact]
    public void List_ShouldExplainEmptyLibrary()
    {
        using var console = new ConsoleScope();
        Invoke("list");
        Assert.Contains("No AI skills found", console.Output);
        Assert.Contains("byo skills set", console.Output);
    }

    [Fact]
    public void Delete_ShouldRequireConfirmationAndLeaveInstalledCopiesUnchanged()
    {
        using var console = new ConsoleScope();
        SkillService.Create("remove", "Description", "Instructions.");
        var project = Path.Combine(_storage.Root, "project");
        var target = SkillService.GetInstallTargets(project).Single(target => target.Id == "copilot");
        SkillService.Install("remove", target, SDK.Model.Enums.SkillInstallScopeEnum.Project);

        Invoke("delete", "--name", "remove");
        Assert.NotNull(SkillService.GetByName("remove"));
        Assert.Contains("--yes true", console.Output);

        Invoke("delete", "--name", "remove", "--yes", "true");

        Assert.Null(SkillService.GetByName("remove"));
        Assert.True(File.Exists(Path.Combine(project, ".github", "skills", "remove", "SKILL.md")));
        Assert.Contains("Installed copies are unchanged", console.Output);
    }

    [Fact]
    public async Task Delete_ShouldAllowInteractiveCancellation()
    {
        using var console = new ConsoleScope(interactive: true);
        SkillService.Create("keep", "Description", "Instructions.");
        console.PushKeys(ConsoleKey.N, ConsoleKey.Enter);

        await new SkillDeleteHandler { Name = "keep" }.ExecuteAsync();

        Assert.NotNull(SkillService.GetByName("keep"));
        Assert.Contains("cancelled", console.Output);
    }

    [Fact]
    public void Targets_ShouldShowIdsAndProjectDirectoriesWithoutCreatingThem()
    {
        using var console = new ConsoleScope(width: 500);
        var project = Path.Combine(_storage.Root, "project");

        Invoke("targets", "--directory", project);

        Assert.Contains("claude", console.Output);
        Assert.Contains("codex", console.Output);
        Assert.Contains("copilot", console.Output);
        Assert.Contains("antigravity", console.Output);
        Assert.Contains(Path.Combine(project, ".github", "skills"), console.Output);
        Assert.False(Directory.Exists(project));
    }

    [Fact]
    public void Install_ShouldCopySelectedProjectTargetsAndRequireExplicitOverwrite()
    {
        using var console = new ConsoleScope(width: 500);
        var skill = SkillService.Create("deploy", "Deploy", "Original instructions.");
        File.WriteAllText(Path.Combine(skill.DirectoryPath, "reference.txt"), "Supporting resource.");
        var project = Path.Combine(_storage.Root, "project with spaces");
        string[] args = ["install", "--name", "deploy", "--targets", "CLAUDE, codex,copilot,antigravity", "--scope", "PROJECT", "--directory", project];

        Invoke(args);

        foreach (var folder in new[] { ".claude", ".agents", ".github" })
        {
            Assert.Equal("Supporting resource.", File.ReadAllText(Path.Combine(project, folder, "skills", "deploy", "reference.txt")));
        }
        Assert.Contains("Installed to 3 unique directories", console.Output);
        var destination = Path.Combine(project, ".claude", "skills", "deploy", "SKILL.md");
        var original = File.ReadAllText(destination);
        SkillService.Update("deploy", "New description", "New instructions.");

        Invoke(args);
        Assert.Equal(original, File.ReadAllText(destination));
        Assert.Contains("Failed after", console.Output);

        Invoke([.. args, "--overwrite", "true"]);
        Assert.Contains("New instructions.", File.ReadAllText(destination));
    }

    [Fact]
    public void Install_ShouldSupportEveryTargetInProjectScope()
    {
        using var console = new ConsoleScope(width: 500);
        SkillService.Create("every-tool", "Description", "Instructions.");
        var project = Path.Combine(_storage.Root, "project");

        Invoke("install", "--name", "every-tool", "--targets", "all", "--scope", "project", "--directory", project);

        foreach (var target in SkillService.GetInstallTargets(project))
        {
            Assert.True(File.Exists(Path.Combine(target.ProjectSkillsDirectoryPath!, "every-tool", "SKILL.md")), target.Id);
        }
        Assert.DoesNotContain("Failed after", console.Output);
    }

    [Fact]
    public void Install_ShouldDefaultToUserScopeAndHonorVendorConfiguration()
    {
        using var console = new ConsoleScope(width: 500);
        SkillService.Create("personal", "Description", "Instructions.");
        var home = Path.Combine(_storage.Root, "claude-home");
        var original = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", home);

            Invoke("install", "--name", "personal", "--targets", "claude");

            Assert.True(File.Exists(Path.Combine(home, "skills", "personal", "SKILL.md")));
            Assert.DoesNotContain("Failed after", console.Output);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", original);
        }
    }

    [Theory]
    [InlineData("--scope", "invalid")]
    [InlineData("--scope", "1")]
    [InlineData("--scope", "project")]
    [InlineData("--directory", "some-project")]
    [InlineData("--overwrite", "yes")]
    [InlineData("--targets", "claude,unknown")]
    [InlineData("--targets", "all,claude")]
    [InlineData("--targets", "claude,")]
    public void Install_ShouldRejectInvalidOptionsWithoutCopying(string option, string value)
    {
        using var console = new ConsoleScope();
        SkillService.Create("invalid", "Description", "Instructions.");
        var claudeHome = Path.Combine(_storage.Root, "claude-home");
        var original = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", claudeHome);
            var args = new List<string> { "install", "--name", "invalid" };
            if (option != "--targets")
            {
                args.AddRange(["--targets", "claude"]);
            }
            args.AddRange([option, value]);

            Invoke([.. args]);

            Assert.False(Directory.Exists(claudeHome));
            Assert.Contains("Failed after", console.Output);
            Assert.DoesNotContain("Installed AI skill", console.Output);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", original);
        }
    }

    [Theory]
    [InlineData("show")]
    [InlineData("delete")]
    [InlineData("install")]
    public void Commands_ShouldReportMissingSkill(string command)
    {
        using var console = new ConsoleScope();
        string[] args = command == "install" ? [command, "--name", "missing", "--targets", "claude"] : [command, "--name", "missing"];

        Invoke(args);

        Assert.Contains("was not found", console.Output);
        Assert.Contains("Failed after", console.Output);
    }

    [Fact]
    public void Delete_ShouldRejectInvalidConfirmationWithoutDeleting()
    {
        using var console = new ConsoleScope();
        SkillService.Create("keep", "Description", "Instructions.");

        Invoke("delete", "--name", "keep", "--yes", "yes");

        Assert.NotNull(SkillService.GetByName("keep"));
        Assert.Contains("--yes must be true or false", console.Output);
    }

    [Fact]
    public void Commands_ShouldRequireParametersWithoutPrompting()
    {
        using var console = new ConsoleScope();
        Invoke("set");
        Invoke("install", "--name", "test");
        Invoke("show");
        Invoke("delete");

        Assert.Contains("--name, --description", console.Output);
        Assert.Contains("--targets", console.Output);
        Assert.False(Directory.Exists(SkillService.SkillsDirectoryPath));
    }

    [Fact]
    public void Commands_ShouldBeDiscoverableInHelpAndShellCompletion()
    {
        var root = CommandsRouter.BuildRootCommand();
        var skills = Assert.Single(root.Subcommands, command => command.Name == "skills");
        Assert.Equal(["delete", "install", "list", "set", "show", "targets"], skills.Subcommands.Select(command => command.Name).Order());
        foreach (var command in skills.Subcommands)
        {
            Assert.Empty(root.Parse(["skills", command.Name, "--help"]).Errors);
        }
        var install = skills.Subcommands.Single(command => command.Name == "install");
        Assert.Equal(["project", "user"], install.Options.Single(option => option.Name == "--scope")
            .GetCompletions(CompletionContext.Empty).Select(item => item.Label).Order());
        var completion = new ShellCompletionProvider(root, new Dictionary<string, string>());
        Assert.Contains(completion.GetCompletions("skills ", 7).Items, item => item.Label == "install");
        const string scopeInput = "skills install --scope ";
        Assert.Contains(completion.GetCompletions(scopeInput, scopeInput.Length).Items, item => item.Label == "project");
    }

    private static void Invoke(params string[] args)
    {
        var parsed = CommandsRouter.BuildRootCommand().Parse(["skills", .. args]);
        Assert.Empty(parsed.Errors);
        parsed.Invoke();
    }

    public void Dispose() => _storage.Dispose();
}
