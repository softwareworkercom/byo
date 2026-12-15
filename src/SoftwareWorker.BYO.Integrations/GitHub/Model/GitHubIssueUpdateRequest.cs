using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.Model
{
    /// <summary>What to change on an issue; whatever is left null stays as it is.</summary>
    public class GitHubIssueUpdateRequest
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        /// <summary>The logins to assign instead of the current ones.</summary>
        [JsonPropertyName("assignees")]
        public string[]? Assignees { get; set; }

        /// <summary>The labels to carry instead of the current ones.</summary>
        [JsonPropertyName("labels")]
        public string[]? Labels { get; set; }

        /// <summary><c>open</c> or <c>closed</c>.</summary>
        [JsonPropertyName("state")]
        public string? State { get; set; }

        /// <summary>The name of the issue type (Bug, Feature, Task), where the organization has issue types.</summary>
        [JsonPropertyName("type")]
        public string? Type { get; set; }
    }
}
