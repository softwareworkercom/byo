using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.JIRA.Model.Response
{
    /// <summary>One page of a JQL search read as <see cref="JiraRawIssue"/>s.</summary>
    public class JiraRawIssuePage
    {
        [JsonPropertyName("issues")]
        public List<JiraRawIssue> Issues { get; set; } = [];

        /// <summary>The token that reads the next page; <c>null</c> on the last one.</summary>
        [JsonPropertyName("nextPageToken")]
        public string? NextPageToken { get; set; }

        [JsonPropertyName("isLast")]
        public bool IsLast { get; set; }
    }
}
