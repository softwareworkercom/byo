using System.Text.Json.Serialization;

namespace BYO.Integrations.MicrosoftGraph.Model
{
    public class MicrosoftGraphCalendarsResponse
    {
        [JsonPropertyName("@odata.context")]
        public string? ODataContext { get; set; }

        [JsonPropertyName("value")]
        public List<MicrosoftGraphCalendar>? Value { get; set; }
    }
}
