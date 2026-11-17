using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Model.Enums;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;

namespace SoftwareWorker.BYO.Tests;

public sealed class SkillInstallationTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new();

    private string Home => Path.Combine(_storage.Root, "home");
    private string Project => Path.Combine(_storage.Root, "project");

    public static TheoryData<string, string[], string[]> VendorPaths => new()
    {
        { "claude", [".claude", "skills"], [".claude", "skills"] },
        { "codex", [".agents", "skills"], [".agents", "skills"] },
        { "copilot", [".copilot", "skills"], [".github", "skills"] },
        { "antigravity", [".gemini", "config", "skills"], [".agents", "skills"] },
        { "gemini", [".gemini", "skills"], [".gemini", "skills"] },
        { "cursor", [".cursor", "skills"], [".cursor", "skills"] },
        { "windsurf", [".codeium", "windsurf", "skills"], [".windsurf", "skills"] },
        { "opencode", [".config", "opencode", "skills"], [".opencode", "skills"] },
        { "openclaw", [".openclaw", "skills"], ["skills"] },
        { "tabnine", [".tabnine", "agent", "skills"], [".tabnine", "agent", "skills"] }
    };

    [Theory]
    [MemberData(nameof(VendorPaths))]
    public void GetInstallTargets_ShouldResolveVendorSpecificDirectories(string vendor, string[] userParts, string[] projectParts)
    {
        var target = GetTarget(vendor);

        Assert.Equal(Path.Combine([Home, .. userParts]), target.UserSkillsDirectoryPath);
        Assert.Equal(Path.Combine([Project, .. projectParts]), target.ProjectSkillsDirectoryPath);
        Assert.False(Directory.Exists(Home));
        Assert.False(Directory.Exists(Project));
    }

    [Fact]
    public void GetInstallTargets_ShouldExposeUniqueIdsAndRequireExplicitProjectDirectory()
    {
        var targets = SkillService.GetInstallTargets(userProfileDirectoryPath: Home);

        Assert.Equal(39, targets.Count);
        Assert.Equal(targets.Count, targets.Select(target => target.Id).Distinct().Count());
        Assert.All(targets, target =>
        {
            Assert.False(string.IsNullOrWhiteSpace(target.DisplayName));
            Assert.True(Path.IsPathFullyQualified(target.UserSkillsDirectoryPath!));
            Assert.Null(target.ProjectSkillsDirectoryPath);
        });
        Assert.Throws<ArgumentException>(() => SkillService.GetInstallTargets(projectDirectoryPath: "relative"));
        Assert.Throws<ArgumentException>(() => SkillService.GetInstallTargets(userProfileDirectoryPath: "relative"));
    }

    [Fact]
    public void GetInstallTargets_ShouldHonorEnvironmentOverridesUnlessHomeIsExplicit()
    {
        string[] variables = ["CLAUDE_CONFIG_DIR", "XDG_CONFIG_HOME", "VIBE_HOME"];
        var originalValues = variables.ToDictionary(variable => variable, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var variable in variables)
            {
                Environment.SetEnvironmentVariable(variable, Path.Combine(_storage.Root, variable));
            }

            var targets = SkillService.GetInstallTargets();
            Assert.Equal(Path.Combine(_storage.Root, "CLAUDE_CONFIG_DIR", "skills"), targets.Single(target => target.Id == "claude").UserSkillsDirectoryPath);
            Assert.Equal(Path.Combine(_storage.Root, "XDG_CONFIG_HOME", "opencode", "skills"), targets.Single(target => target.Id == "opencode").UserSkillsDirectoryPath);
            Assert.Equal(Path.Combine(_storage.Root, "VIBE_HOME", "skills"), targets.Single(target => target.Id == "mistral-vibe").UserSkillsDirectoryPath);
            Assert.Equal(Path.Combine(Home, ".claude", "skills"), GetTarget("claude").UserSkillsDirectoryPath);
            Assert.False(Directory.Exists(Home));
        }
        finally
        {
            foreach (var (variable, value) in originalValues)
            {
                Environment.SetEnvironmentVariable(variable, value);
            }
        }
    }

    [Theory]
    [InlineData(SkillInstallScopeEnum.User)]
    [InlineData(SkillInstallScopeEnum.Project)]
    public void Install_ShouldCopyCompleteBundleForEveryKnownVendor(SkillInstallScopeEnum scope)
    {
        var source = SkillService.Create("bundle", "Install this bundle.", "# Use the bundled resources.");
        var skillPath = Path.Combine(source.DirectoryPath, "SKILL.md");
        File.AppendAllText(skillPath, "\nKeep all Markdown verbatim.\n");
        var scriptPath = Path.Combine(source.DirectoryPath, "scripts", "run.ps1");
        Directory.CreateDirectory(Path.GetDirectoryName(scriptPath)!);
        File.WriteAllText(scriptPath, "Write-Output 'bundle'");
        Directory.CreateDirectory(Path.Combine(source.DirectoryPath, "empty-assets"));
        byte[] binary = [0, 1, 128, 255];
        File.WriteAllBytes(Path.Combine(source.DirectoryPath, "asset.bin"), binary);
        var targets = SkillService.GetInstallTargets(Project, Home);

        var installed = SkillService.Install("bundle", targets, scope);

        var expectedDirectories = targets.Select(target => Path.Combine(
            (scope == SkillInstallScopeEnum.User ? target.UserSkillsDirectoryPath : target.ProjectSkillsDirectoryPath)!, "bundle"))
            .Distinct().ToArray();
        Assert.Equal(expectedDirectories.Length, installed.Count);
        foreach (var expected in expectedDirectories)
        {
            var skill = Assert.Single(installed, skill => skill.DirectoryPath == expected);
            Assert.Equal("bundle", skill.Name);
            Assert.Equal(File.ReadAllBytes(skillPath), File.ReadAllBytes(Path.Combine(expected, "SKILL.md")));
            Assert.Equal("Write-Output 'bundle'", File.ReadAllText(Path.Combine(expected, "scripts", "run.ps1")));
            Assert.Equal(binary, File.ReadAllBytes(Path.Combine(expected, "asset.bin")));
            Assert.True(Directory.Exists(Path.Combine(expected, "empty-assets")));
        }

        Assert.True(File.Exists(skillPath));
        Assert.Empty(Directory.GetDirectories(scope == SkillInstallScopeEnum.User ? Home : Project, ".byo-*", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(scope == SkillInstallScopeEnum.User ? Project : Home));
    }

    [Fact]
    public void Install_ShouldRejectConflictsBeforeInstallingAnyTarget()
    {
        SkillService.Create("conflict", "Description.", "Original instructions.");
        var claude = GetTarget("claude");
        var copilot = GetTarget("copilot");
        var installed = SkillService.Install("conflict", copilot);
        var existingPath = Path.Combine(installed.DirectoryPath, "SKILL.md");
        var original = File.ReadAllBytes(existingPath);
        SkillService.Update("conflict", "Updated description.", "Updated instructions.");

        Assert.Throws<IOException>(() => SkillService.Install("conflict", new[] { claude, copilot }));

        Assert.Equal(original, File.ReadAllBytes(existingPath));
        Assert.False(Directory.Exists(claude.UserSkillsDirectoryPath));
    }

    [Fact]
    public void Install_WithOverwrite_ShouldReplaceOnlyNamedSkillAndRemoveObsoleteResources()
    {
        SkillService.Create("replace", "Description.", "Original instructions.");
        var target = GetTarget("claude");
        var installed = SkillService.Install("replace", target);
        var obsoleteFile = Path.Combine(installed.DirectoryPath, "obsolete.ps1");
        File.WriteAllText(obsoleteFile, "obsolete");
        var sibling = Path.Combine(target.UserSkillsDirectoryPath!, "other-skill", "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(sibling)!);
        File.WriteAllText(sibling, "Unrelated skill.");
        SkillService.Update("replace", "New description.", "New instructions.");

        var replacement = SkillService.Install("replace", target, overwrite: true);

        Assert.Equal("New description.", replacement.Description);
        Assert.Equal("New instructions.", replacement.Instructions);
        Assert.False(File.Exists(obsoleteFile));
        Assert.Equal("Unrelated skill.", File.ReadAllText(sibling));
        Assert.Equal("New instructions.", SkillService.GetByName("replace")!.Instructions);
        Assert.Empty(Directory.GetDirectories(target.UserSkillsDirectoryPath!, ".byo-*"));
    }

    [Fact]
    public void Install_ShouldSupportCustomTargetsAndDeduplicateSharedPaths()
    {
        SkillService.Create("custom", "Description.", "Instructions.");
        var directory = Path.Combine(Home, "custom-vendor", "skills");
        var targets = new[]
        {
            new SkillInstallTarget("custom-a", "Custom A", directory, null),
            new SkillInstallTarget("custom-b", "Custom B", directory, null)
        };

        var installed = Assert.Single(SkillService.Install("custom", targets));

        Assert.Equal(Path.Combine(directory, "custom"), installed.DirectoryPath);
        Assert.True(File.Exists(Path.Combine(installed.DirectoryPath, "SKILL.md")));
    }

    [Fact]
    public void Install_ShouldRejectMissingSkillsInvalidScopesAndUnsupportedLocations()
    {
        var target = SkillService.GetInstallTargets(userProfileDirectoryPath: Home)[0];
        Assert.Throws<KeyNotFoundException>(() => SkillService.Install("missing", target));
        SkillService.Create("valid", "Description.", "Instructions.");

        Assert.Throws<ArgumentException>(() => SkillService.Install("valid", Array.Empty<SkillInstallTarget>()));
        Assert.Throws<ArgumentOutOfRangeException>(() => SkillService.Install("valid", target, (SkillInstallScopeEnum)99));
        Assert.Throws<ArgumentException>(() => SkillService.Install("valid", target, SkillInstallScopeEnum.Project));
        Assert.Throws<ArgumentException>(() => SkillService.Install("valid", new SkillInstallTarget("relative", "Relative", "relative", null)));
        Assert.False(Directory.Exists(Home));
    }

    [Fact]
    public void Install_ShouldRejectSourceAndDestinationOverlap()
    {
        var source = SkillService.Create("overlap", "Description.", "Instructions.");
        var same = new SkillInstallTarget("same", "Same", SkillService.SkillsDirectoryPath, null);
        var nested = new SkillInstallTarget("nested", "Nested", Path.Combine(source.DirectoryPath, "nested"), null);

        Assert.Throws<InvalidOperationException>(() => SkillService.Install("overlap", same, overwrite: true));
        Assert.Throws<InvalidOperationException>(() => SkillService.Install("overlap", nested));
        Assert.Equal("Instructions.", SkillService.GetByName("overlap")!.Instructions);
        Assert.False(Directory.Exists(Path.Combine(source.DirectoryPath, "nested")));
    }

    [Fact]
    public void Install_ShouldRejectOverlappingCustomDestinations()
    {
        SkillService.Create("overlap", "Description.", "Instructions.");
        var targets = new[]
        {
            new SkillInstallTarget("parent", "Parent", Home, null),
            new SkillInstallTarget("child", "Child", Path.Combine(Home, "overlap", "nested"), null)
        };

        Assert.Throws<ArgumentException>(() => SkillService.Install("overlap", targets));
        Assert.False(Directory.Exists(Home));
    }

    [Fact]
    public void Install_ShouldRejectFileAtDestinationEvenWhenOverwriting()
    {
        SkillService.Create("blocked", "Description.", "Instructions.");
        var target = GetTarget("claude");
        Directory.CreateDirectory(target.UserSkillsDirectoryPath!);
        var blocker = Path.Combine(target.UserSkillsDirectoryPath!, "blocked");
        File.WriteAllText(blocker, "Keep me.");

        Assert.Throws<IOException>(() => SkillService.Install("blocked", target, overwrite: true));
        Assert.Equal("Keep me.", File.ReadAllText(blocker));
    }

    [Fact]
    public void Install_WhenCopyFails_ShouldPreserveExistingSkillAndCleanStaging()
    {
        var source = SkillService.Create("copy-failure", "Description.", "Original instructions.");
        var target = GetTarget("claude");
        var installed = SkillService.Install("copy-failure", target);
        var original = File.ReadAllBytes(Path.Combine(installed.DirectoryPath, "SKILL.md"));
        SkillService.Update("copy-failure", "New description.", "New instructions.");
        var resource = Path.Combine(source.DirectoryPath, "locked.bin");
        File.WriteAllBytes(resource, [1, 2, 3]);
        using var locked = new FileStream(resource, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.ThrowsAny<IOException>(() => SkillService.Install("copy-failure", target, overwrite: true));

        Assert.Equal(original, File.ReadAllBytes(Path.Combine(installed.DirectoryPath, "SKILL.md")));
        Assert.Empty(Directory.GetDirectories(target.UserSkillsDirectoryPath!, ".byo-*"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Install_ShouldRejectLinkedResourcesAndDestinations(bool linkSource)
    {
        var source = SkillService.Create("linked", "Description.", "Instructions.");
        var target = GetTarget("claude");
        var outside = Path.Combine(_storage.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "Keep me.");
        var link = linkSource ? Path.Combine(source.DirectoryPath, "linked-assets") : target.UserSkillsDirectoryPath!;
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        CreateDirectoryLink(link, outside);
        try
        {
            Assert.Throws<IOException>(() => SkillService.Install("linked", target, overwrite: true));
            Assert.Equal("Keep me.", File.ReadAllText(Path.Combine(outside, "keep.txt")));
            Assert.False(Directory.Exists(Path.Combine(outside, "linked")));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    private static void CreateDirectoryLink(string link, string destination)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, destination);
            return;
        }

        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            Arguments = $"/d /c mklink /J \"{link}\" \"{destination}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output + error);
    }

    private SkillInstallTarget GetTarget(string id) => SkillService.GetInstallTargets(Project, Home).Single(target => target.Id == id);

    public void Dispose() => _storage.Dispose();
}
