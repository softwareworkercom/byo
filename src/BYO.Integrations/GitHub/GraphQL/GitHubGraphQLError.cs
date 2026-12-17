using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.GraphQL
{
    public class GitHubGraphQLError
    {
        /// <summary>The kind of error, when GitHub names one: NOT_FOUND, FORBIDDEN, INSUFFICIENT_SCOPES.</summary>
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("message")]
        public string? Message { get; set; }
    }
}
