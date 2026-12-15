using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    public class AzureDevOpsIdentityProperty
    {
        [JsonPropertyName("$value")]
        public object? Value { get; set; }
    }
}
