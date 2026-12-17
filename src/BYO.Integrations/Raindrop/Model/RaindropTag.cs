using System.Text.Json.Serialization;

namespace BYO.Integrations.Raindrop.Model
{
    public class RaindropTag
    {
        [JsonPropertyName("_id")]
        public string? Name { get; set; }

        [JsonPropertyName("count")]
        public int Count { get; set; }
    }
}
