using System.Text.Json.Serialization;

namespace BYO.Integrations.GitHub.Model
{
    public class GitHubIssueLabelsRequest
    {
        [JsonPropertyName("labels")]
        public string[] Labels { get; set; } = Array.Empty<string>();
    }
}
