using System.Text.Json.Serialization;

namespace BYO.Integrations.Confluence.Model
{
    public class ConfluencePageSpace
    {
        [JsonPropertyName("key")]
        public string Key { get; set; } = string.Empty;
    }
}
