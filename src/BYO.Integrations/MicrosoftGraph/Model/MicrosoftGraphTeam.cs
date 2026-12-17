using System.Text.Json.Serialization;

namespace BYO.Integrations.MicrosoftGraph.Model
{
    public class MicrosoftGraphTeam
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("displayName")]
        public string? DisplayName { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("webUrl")]
        public string? WebUrl { get; set; }
    }
}
