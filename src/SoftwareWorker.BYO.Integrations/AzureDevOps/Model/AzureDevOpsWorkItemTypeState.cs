using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    /// <summary>A state a work item of some type can be in: New, Active, Closed.</summary>
    public class AzureDevOpsWorkItemTypeState
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("color")]
        public string Color { get; set; } = string.Empty;

        /// <summary>The state category: Proposed, InProgress, Resolved, Completed or Removed.</summary>
        [JsonPropertyName("category")]
        public string Category { get; set; } = string.Empty;
    }
}
