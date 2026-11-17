using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;

namespace SoftwareWorker.BYO.Tests;

public sealed class SkillServiceTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new();

    [Fact]
    public void Skills_ShouldLiveAlongsideOtherByoFiles()
    {
        Assert.Equal(Path.Combine(SystemConstants.USER_PROFILE_FOLDER, "skills"), SystemConstants.STORAGE_SKILLS_DIRECTORY);
        Assert.Equal(Path.Combine(_storage.Root, "skills"), SkillService.SkillsDirectoryPath);
        Assert.Empty(SkillService.GetList());
    }

    [Fact]
    public void CreateAndUpdate_ShouldRoundTripStandardSkillAndPreserveSupportingFiles()
    {
        const string instructions = "# Guidance\n\nRun the safe operation.";
        const string description = "Use a \"quoted\" value: safely.";
        var created = SkillService.Create("safe-operation", description, instructions);
        var skillFilePath = Path.Combine(created.DirectoryPath, "SKILL.md");

        Assert.Equal("safe-operation", created.Name);
        Assert.Equal(description, created.Description);
        Assert.Equal(instructions, created.Instructions);
        Assert.Equal(created.Name, SkillService.GetByName("safe-operation")!.Name);
        Assert.Single(SkillService.GetList());
        Assert.Contains("name: safe-operation", File.ReadAllText(skillFilePath));

        var referencePath = Path.Combine(created.DirectoryPath, "references", "guide.md");
        Directory.CreateDirectory(Path.GetDirectoryName(referencePath)!);
        File.WriteAllText(referencePath, "Keep this supporting file.");
        var updated = SkillService.Update("safe-operation", "Updated description", "Updated instructions.");

        Assert.Equal("Updated description", updated.Description);
        Assert.Equal("Updated instructions.", updated.Instructions);
        Assert.Equal("Keep this supporting file.", File.ReadAllText(referencePath));
    }

    [Fact]
    public void Delete_ShouldRemoveSkillAndSupportingFiles()
    {
        var skill = SkillService.Create("remove-me", "A skill to remove.", "Instructions.");
        Directory.CreateDirectory(Path.Combine(skill.DirectoryPath, "scripts"));
        File.WriteAllText(Path.Combine(skill.DirectoryPath, "scripts", "run.ps1"), "Write-Output ok");

        SkillService.Delete("remove-me");

        Assert.Empty(SkillService.GetList());
        Assert.Null(SkillService.GetByName("remove-me"));
        Assert.Throws<KeyNotFoundException>(() => SkillService.Delete("remove-me"));
    }

    [Theory]
    [InlineData("Uppercase")]
    [InlineData("two--hyphens")]
    [InlineData("-starts-with-hyphen")]
    [InlineData("has_underscore")]
    [InlineData("../outside")]
    public void Create_ShouldRejectInvalidSkillNames(string name)
    {
        Assert.Throws<ArgumentException>(() => SkillService.Create(name, "Description.", "Instructions."));
        Assert.Empty(SkillService.GetList());
    }

    [Fact]
    public void Create_ShouldRejectOverlongDescription()
    {
        Assert.Throws<ArgumentException>(() => SkillService.Create("long-description", new string('a', 1025), "Instructions."));
        Assert.Empty(SkillService.GetList());
    }

    [Fact]
    public void GetList_ShouldRejectDirectoriesWithoutAValidSkillFile()
    {
        var skillDirectory = Path.Combine(SkillService.SkillsDirectoryPath, "invalid-skill");
        Directory.CreateDirectory(skillDirectory);
        File.WriteAllText(Path.Combine(skillDirectory, "SKILL.md"), "Not a skill file.");

        Assert.Throws<InvalidDataException>(() => SkillService.GetList());
    }

    public void Dispose() => _storage.Dispose();
}
