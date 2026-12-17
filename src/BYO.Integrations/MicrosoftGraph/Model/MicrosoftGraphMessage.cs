using System.Text.Json.Serialization;

namespace BYO.Integrations.MicrosoftGraph.Model
{
    public class MicrosoftGraphMessage
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("subject")]
        public string? Subject { get; set; }

        [JsonPropertyName("body")]
        public MicrosoftGraphMessageBody? Body { get; set; }

        [JsonPropertyName("from")]
        public MicrosoftGraphRecipient? From { get; set; }

        [JsonPropertyName("createdDateTime")]
        public DateTime? CreatedDateTime { get; set; }
    }
}
