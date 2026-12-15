using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.Model
{
    public class GitHubIssueCreateRequest
    {
        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        /// <summary>The description, as Markdown; null leaves it out of the request.</summary>
        [JsonPropertyName("body")]
        public string? Body { get; set; } = string.Empty;

        [JsonPropertyName("assignees")]
        public string[]? Assignees { get; set; }

        [JsonPropertyName("labels")]
        public string[]? Labels { get; set; }

        /// <summary>The name of the issue type (Bug, Feature, Task), where the organization has issue types.</summary>
        [JsonPropertyName("type")]
        public string? Type { get; set; }
    }
}
