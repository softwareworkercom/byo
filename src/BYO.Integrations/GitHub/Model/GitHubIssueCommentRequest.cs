using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.Model
{
    public class GitHubIssueCommentRequest
    {
        /// <summary>The comment, as Markdown.</summary>
        [JsonPropertyName("body")]
        public string Body { get; set; } = string.Empty;
    }
}
