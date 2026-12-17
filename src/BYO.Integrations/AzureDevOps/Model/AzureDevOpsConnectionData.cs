using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    /// <summary>What an organization says about the connection: here, who the token belongs to.</summary>
    public class AzureDevOpsConnectionData
    {
        [JsonPropertyName("authenticatedUser")]
        public AzureDevOpsIdentity? AuthenticatedUser { get; set; }
    }
}
