using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    /// <summary>One answer of a work item's comments: the comments it holds and how many the discussion has in all.</summary>
    public class AzureDevOpsWorkItemComments
    {
        [JsonPropertyName("totalCount")]
        public int TotalCount { get; set; }

        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("comments")]
        public List<AzureDevOpsWorkItemComment> Comments { get; set; } = new List<AzureDevOpsWorkItemComment>();
    }
}
