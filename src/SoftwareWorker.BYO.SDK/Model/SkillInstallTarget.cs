namespace SoftwareWorker.BYO.SDK.Model
{
    /// <summary>Resolved skill directories for an AI tool. Custom targets can use any compatible directory.</summary>
    public sealed record SkillInstallTarget(
        string Id,
        string DisplayName,
        string? UserSkillsDirectoryPath,
        string? ProjectSkillsDirectoryPath);
}
