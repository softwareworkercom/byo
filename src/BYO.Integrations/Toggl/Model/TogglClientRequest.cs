using System.Text.Json.Serialization;

namespace BYO.Integrations.Toggl.Model
{
    public class TogglClientRequest
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("notes")]
        public string? Notes { get; set; }
    }
}
