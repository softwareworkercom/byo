using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.Model
{
    public class GitHubSubIssueRequest
    {
        /// <summary>The id of the issue to put under the parent: <see cref="GitHubIssue.Id"/>, not its number.</summary>
        [JsonPropertyName("sub_issue_id")]
        public long SubIssueId { get; set; }
    }
}
