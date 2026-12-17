using System.Text.Json.Serialization;

namespace BYO.Integrations.MicrosoftGraph.Model
{
    public class MicrosoftGraphMeetingTranscript
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("createdDateTime")]
        public DateTimeOffset? CreatedDateTime { get; set; }

        [JsonPropertyName("transcriptContentUrl")]
        public string? TranscriptContentUrl { get; set; }
    }
}
