using System.Text.Json.Serialization;

namespace BYO.Integrations.Raindrop.Model.Response
{
    public class RaindropSingleResponse
    {
        [JsonPropertyName("result")]
        public bool Result { get; set; }

        [JsonPropertyName("item")]
        public RaindropItem? Item { get; set; }
    }
}
