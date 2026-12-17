using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps.Model
{
    public class AzureDevOpsIdentity
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("providerDisplayName")]
        public string? ProviderDisplayName { get; set; }

        [JsonPropertyName("customDisplayName")]
        public string? CustomDisplayName { get; set; }

        /// <summary>The identity's properties by name; <c>Account</c> holds the sign-in name, usually an email.</summary>
        [JsonPropertyName("properties")]
        public Dictionary<string, AzureDevOpsIdentityProperty>? Properties { get; set; }

        /// <summary>The name the identity signs in with (its <c>Account</c> property), or null when it has none.</summary>
        [JsonIgnore]
        public string? Account => Properties != null && Properties.TryGetValue("Account", out var account) ? account.Value?.ToString() : null;
    }
}
