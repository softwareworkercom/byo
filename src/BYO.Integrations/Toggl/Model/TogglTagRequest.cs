using System.Text.Json.Serialization;

namespace BYO.Integrations.Toggl.Model
{
    public class TogglTagRequest
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }
}
