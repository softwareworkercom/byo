namespace SoftwareWorker.BYO.SDK.Model
{
    /// <summary>
    /// Represents an Agent Skill stored as a directory containing a SKILL.md file.
    /// </summary>
    public sealed class AiSkill
    {
        public string Name { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string Instructions { get; set; } = string.Empty;

        public string DirectoryPath { get; set; } = string.Empty;
    }
}
