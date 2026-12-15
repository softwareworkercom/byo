using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    /// <summary>What a flat WIQL query answers: references to the work items it found, in the order of the query.</summary>
    public class AzureDevOpsWorkItemQueryResult
    {
        [JsonPropertyName("workItems")]
        public List<AzureDevOpsWorkItemReference> WorkItems { get; set; } = new List<AzureDevOpsWorkItemReference>();
    }
}
