using System.Text.Json.Serialization;

namespace BYO.Integrations.AzureDevOps.Model
{
    public class AzureDevOpsIdentityProperty
    {
        [JsonPropertyName("$value")]
        public object? Value { get; set; }
    }
}
