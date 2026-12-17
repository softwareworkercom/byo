using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SoftwareWorker.BYO.SDK.Secrets
{
    /// <summary>
    /// The texts a person has approved to receive secrets, in <c>~/byo/approvals.json</c>: a saved command, a workflow
    /// step, a setting value or an MCP server definition. An approval is for the exact text, so changing the text
    /// withdraws it. Without this, anything that can save a command could save <c>echo {{Key}}</c> and run it.
    /// </summary>
    /// <remarks>
    /// Each approval is signed with a key derived from the private key that decrypts secrets. A program that can only
    /// write the file cannot forge one, and once secrets are sealed nothing but a person with the passphrase can sign.
    /// </remarks>
    internal static class SecretApprovals
    {
        private static readonly Regex TokenRegex = new(@"\{\{([\w:\.]+)\}\}", RegexOptions.CultureInvariant);

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public static string FilePath { get; set; } = Path.Combine(SystemConstants.USER_PROFILE_FOLDER, "approvals.json");

        internal sealed class Approval
        {
            /// <summary>SHA-256 of the approved text, in hexadecimal.</summary>
            public string Hash { get; set; } = string.Empty;

            public string Signature { get; set; } = string.Empty;

            /// <summary>What the text was when it was approved, such as "Command 'Deploy'". For people; not checked.</summary>
            public string Label { get; set; } = string.Empty;

            /// <summary>The secrets the text could receive when it was approved. For people; not checked.</summary>
            public List<string> Secrets { get; set; } = [];

            public DateTime ApprovedAt { get; set; }
        }

        public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        /// <summary>True when a person approved exactly <paramref name="text"/>.</summary>
        /// <exception cref="SecretAccessDeniedException">An approval is on file, but secrets are locked, so it cannot be checked.</exception>
        public static bool IsApproved(string text, SecretKeyring keyring)
        {
            var hash = Hash(text);
            var approval = GetList().FirstOrDefault(item => item.Hash == hash);
            return approval != null && keyring.VerifyApproval(SignedContent(hash), approval.Signature);
        }

        /// <summary>Records that a person approved <paramref name="text"/>, signed by the keyring that person opened.</summary>
        public static void Add(string text, string label, IEnumerable<string> secrets, SecretKeyring signer)
        {
            var hash = Hash(text);
            var signature = signer.SignApproval(SignedContent(hash))
                ?? throw new InvalidOperationException("Only a keyring a person opened can sign an approval.");
            var approvals = GetList().Where(item => item.Hash != hash).ToList();
            approvals.Add(new Approval
            {
                Hash = hash,
                Signature = signature,
                Label = label,
                Secrets = secrets.Order(StringComparer.Ordinal).ToList(),
                ApprovedAt = DateTime.UtcNow
            });

            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(FilePath, JsonSerializer.Serialize(approvals, JsonOptions));
        }

        public static List<Approval> GetList()
        {
            if (!File.Exists(FilePath))
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<List<Approval>>(File.ReadAllText(FilePath), JsonOptions) ?? [];
            }
            catch (JsonException)
            {
                // A damaged file approves nothing.
                return [];
            }
        }

        /// <summary>
        /// The secrets a text's <c>{{Key}}</c> tokens can resolve to: every secret whose key starts with a token's name,
        /// which is how token replacement finds them.
        /// </summary>
        public static IReadOnlyList<string> FindSecrets(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return [];
            }

            return TokenRegex.Matches(text)
                .SelectMany(match => SecretsService.GetKeys(match.Groups[1].Value))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }

        /// <summary>What is signed: the hash, bound to this use and version so a signature means nothing elsewhere.</summary>
        private static string SignedContent(string hash) => $"byo-approval-v1|{hash}";
    }
}
