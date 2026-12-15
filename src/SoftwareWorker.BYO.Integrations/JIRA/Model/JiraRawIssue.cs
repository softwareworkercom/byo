using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.JIRA.Model
{
    /// <summary>
    /// An issue with its fields as Jira sent them, by their Jira field ids (<c>summary</c>, <c>status</c>,
    /// <c>customfield_10016</c>). Unlike <see cref="JiraIssue"/>, it assumes nothing about a field's shape, so it reads
    /// any field of any site, the custom ones included.
    /// </summary>
    public class JiraRawIssue
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("key")]
        public string Key { get; set; } = string.Empty;

        [JsonPropertyName("fields")]
        public Dictionary<string, JsonElement> Fields { get; set; } = [];
    }
}
