namespace SoftwareWorker.BYO.SDK.Helpers
{
    /// <summary>The agent name format: a lowercase slug, the same rule Claude Code subagents and Agent Skills use.</summary>
    internal static class AgentNameHelper
    {
        private const int MaximumLength = 64;

        public const string Rule = "1-64 lowercase letters, digits, or single hyphens, and start and end with a letter or digit";

        public static bool IsValid(string? name) =>
            !string.IsNullOrEmpty(name)
            && name.Length <= MaximumLength
            && char.IsAsciiLetterOrDigit(name[0])
            && char.IsAsciiLetterOrDigit(name[^1])
            && name.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-')
            && !name.Contains("--", StringComparison.Ordinal);
    }
}
