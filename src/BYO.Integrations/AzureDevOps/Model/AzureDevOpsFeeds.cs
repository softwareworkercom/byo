using System.Text.Json.Serialization;

namespace BYO.Integrations.AzureDevOps.Model
{
    public class AzureDevOpsFeeds
    {
        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("value")]
        public AzureDevOpsFeed[] Value { get; set; } = Array.Empty<AzureDevOpsFeed>();
    }
}
