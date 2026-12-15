using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.JIRA.Model.Request
{
    /// <summary>A new comment, in the Atlassian Document Format the REST API v3 takes.</summary>
    public class JiraCommentCreateRequest
    {
        [JsonPropertyName("body")]
        public AtlassianDocument Body { get; set; } = new AtlassianDocument();
    }
}
