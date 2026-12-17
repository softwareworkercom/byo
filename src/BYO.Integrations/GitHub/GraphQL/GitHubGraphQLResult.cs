using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.GraphQL
{
    /// <summary>
    /// What the GraphQL API answers a query with: its data, in the shape the query asked for, and the errors of the
    /// parts it could not answer. A query can come back with both.
    /// </summary>
    public class GitHubGraphQLResult
    {
        [JsonPropertyName("data")]
        public JsonElement? Data { get; set; }

        [JsonPropertyName("errors")]
        public List<GitHubGraphQLError>? Errors { get; set; }
    }
}
