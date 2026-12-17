using SoftwareWorker.BYO.SDK.Services;
using System.Security.Cryptography;
using System.Text;

namespace SoftwareWorker.BYO.SDK.Secrets
{
    /// <summary>
    /// What can encrypt and decrypt secrets, and check that a person approved a text. Which one is in use decides where
    /// the private key is: in this process, or only in BYO's secrets broker.
    /// </summary>
    internal abstract class SecretKeyring
    {
        /// <summary>Test seam: replaces <see cref="Current"/> when set.</summary>
        internal static SecretKeyring? Override { get; set; }

        /// <summary>
        /// The keyring secrets are stored under. Sealed secrets go through the broker, so the private key never enters
        /// this process; otherwise the key comes from the operating system vault.
        /// </summary>
        public static SecretKeyring Current => Override ?? (SecretSeal.Exists ? BrokerKeyring.Instance : VaultKeyring.Instance);

        public abstract IReadOnlyList<string> Decrypt(IReadOnlyList<string> entries);

        public string Decrypt(string entry) => Decrypt([entry])[0];

        public abstract string Encrypt(string value);

        /// <summary>True when <paramref name="signature"/> is this key's signature of <paramref name="content"/>.</summary>
        public abstract bool VerifyApproval(string content, string signature);

        /// <summary>
        /// Signs <paramref name="content"/>, or returns null when this keyring may not sign. Only a keyring a person
        /// just opened signs approvals; the broker never does, so a process that can reach it cannot approve anything.
        /// </summary>
        public virtual string? SignApproval(string content) => null;
    }

    /// <summary>A keyring that holds the private key in this process.</summary>
    internal sealed class PrivateKeyKeyring(string keyPair) : SecretKeyring
    {
        private const string ApprovalContext = "byo secret approvals v1";

        public string KeyPair => keyPair;

        public override IReadOnlyList<string> Decrypt(IReadOnlyList<string> entries) =>
            entries.Select(entry => EncryptionService.DecryptWithKey(entry, keyPair)).ToArray();

        public override string Encrypt(string value) => EncryptionService.EncryptVaultEntry(value, keyPair);

        public override string? SignApproval(string content) => Convert.ToBase64String(Sign(content));

        public override bool VerifyApproval(string content, string signature)
        {
            byte[] given;
            try
            {
                given = Convert.FromBase64String(signature);
            }
            catch (FormatException)
            {
                return false;
            }

            return CryptographicOperations.FixedTimeEquals(Sign(content), given);
        }

        private byte[] Sign(string content)
        {
            var material = EncryptionService.ExportKeyMaterial(keyPair);
            var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, material, 32, info: Encoding.UTF8.GetBytes(ApprovalContext));
            try
            {
                return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(content));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(material);
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    /// <summary>
    /// The keyring of secrets that are not sealed: the private key is read from the operating system vault each time.
    /// Any program running as the same user can read that vault, so this keyring is no boundary against one.
    /// </summary>
    internal sealed class VaultKeyring : SecretKeyring
    {
        public static VaultKeyring Instance { get; } = new();

        private static PrivateKeyKeyring Open() =>
            new(KeyManagementService.Get() ?? throw new CryptographicException("RSA private key not found."));

        public override IReadOnlyList<string> Decrypt(IReadOnlyList<string> entries) => Open().Decrypt(entries);

        public override string Encrypt(string value) => Open().Encrypt(value);

        public override bool VerifyApproval(string content, string signature) => Open().VerifyApproval(content, signature);

        public override string? SignApproval(string content) => Open().SignApproval(content);
    }

    /// <summary>
    /// The keyring of sealed secrets: every operation is a request to BYO's secrets broker, which holds the private key
    /// while a person has it unlocked.
    /// </summary>
    internal sealed class BrokerKeyring : SecretKeyring
    {
        public static BrokerKeyring Instance { get; } = new();

        public override IReadOnlyList<string> Decrypt(IReadOnlyList<string> entries) => SecretBroker.Decrypt(entries);

        public override string Encrypt(string value) => SecretBroker.Encrypt(value);

        public override bool VerifyApproval(string content, string signature) => SecretBroker.Verify(content, signature);
    }
}
