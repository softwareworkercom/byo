using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    public class AzureDevOpsWorkItemTypeStates
    {
        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("value")]
        public List<AzureDevOpsWorkItemTypeState> Value { get; set; } = new List<AzureDevOpsWorkItemTypeState>();
    }
}
