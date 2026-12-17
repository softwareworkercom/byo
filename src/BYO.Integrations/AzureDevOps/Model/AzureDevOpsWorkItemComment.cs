using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    /// <summary>A comment in a work item's discussion.</summary>
    public class AzureDevOpsWorkItemComment
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("workItemId")]
        public int WorkItemId { get; set; }

        [JsonPropertyName("version")]
        public int Version { get; set; }

        /// <summary>The comment, as HTML.</summary>
        [JsonPropertyName("text")]
        public string Text { get; set; } = string.Empty;

        [JsonPropertyName("createdBy")]
        public AzureDevOpsUser? CreatedBy { get; set; }

        [JsonPropertyName("createdDate")]
        public DateTime? CreatedDate { get; set; }
    }
}
