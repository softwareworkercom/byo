using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    /// <summary>
    /// Several work items read in one call. With the error policy <c>omit</c>, an id that does not exist (or that the
    /// token cannot read) is a <c>null</c> entry.
    /// </summary>
    public class AzureDevOpsWorkItems
    {
        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("value")]
        public List<AzureDevOpsWorkItem?> Value { get; set; } = new List<AzureDevOpsWorkItem?>();
    }
}
