using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    /// <summary>A work item query in WIQL (the Work Item Query Language).</summary>
    public class AzureDevOpsWorkItemQuery
    {
        [JsonPropertyName("query")]
        public string Query { get; set; } = string.Empty;
    }
}
