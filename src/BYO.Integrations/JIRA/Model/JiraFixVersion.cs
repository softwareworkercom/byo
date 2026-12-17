using System.Text.Json.Serialization;

namespace BYO.Integrations.JIRA.Model
{
    public class JiraFixVersion
    {
        [JsonPropertyName("id")]
        public string Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; }
    }
}