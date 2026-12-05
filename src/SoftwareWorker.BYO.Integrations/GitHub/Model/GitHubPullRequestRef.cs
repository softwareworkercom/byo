using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.Model
{
    /// <summary>
    /// One side of a pull request: the <c>head</c> (source) or <c>base</c> (target) branch.
    /// </summary>
    public class GitHubPullRequestRef
    {
        /// <summary>Owner-qualified branch name, e.g. <c>acme:feature/login</c>.</summary>
        [JsonPropertyName("label")]
        public string? Label { get; set; }

        /// <summary>Branch name, e.g. <c>feature/login</c>.</summary>
        [JsonPropertyName("ref")]
        public string? Ref { get; set; }

        [JsonPropertyName("sha")]
        public string? Sha { get; set; }
    }
}
