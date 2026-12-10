using SoftwareWorker.BYO.SDK.Vault;
using System.Security.Cryptography;

namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Keeps the key that encrypts secrets in the operating system vault, and nowhere else. When the vault cannot be read
    /// or written, every member throws a <see cref="CryptographicException"/>: the key is never stored in a file.
    /// </summary>
    public static class KeyManagementService
    {
        private const int RsaKeySize = 4096;
        private const string Pkcs8Prefix = "pkcs8:";
        private const string DefaultSecretKeyName = "byo-key";

        public static string SecretKeyName { get; set; } = DefaultSecretKeyName;

        public static string CreateEncryptionKey()
        {
            using var rsa = RSA.Create(RsaKeySize);
            var privateKey = rsa.ExportPkcs8PrivateKey();
            return $"{Pkcs8Prefix}{Convert.ToBase64String(privateKey)}";
        }

        /// <summary>
        /// Gets the RSA key pair from the operating system vault, creating and storing one when the vault holds none.
        /// </summary>
        /// <exception cref="CryptographicException">The vault could not be read, or could not store the new key.</exception>
        public static string Get()
        {
            var key = ReadFromVault();
            if (!string.IsNullOrWhiteSpace(key))
            {
                return key;
            }

            Initialize();

            key = ReadFromVault();
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new CryptographicException(
                    $"{VaultName} accepted the BYO encryption key '{SecretKeyName}' but did not return it. " +
                    "Secrets are unavailable until the vault keeps the key.");
            }

            return key;
        }

        /// <summary>
        /// Saves the RSA key pair to the operating system vault.
        /// </summary>
        /// <exception cref="CryptographicException">The vault could not store the key.</exception>
        public static void Save(string keyPair)
        {
            try
            {
                VaultProvider.Instance.SetSecret(SecretKeyName, keyPair);
            }
            catch (Exception exception)
            {
                throw VaultFailure("store", "in", exception);
            }
        }

        /// <summary>
        /// Creates a new RSA key pair and stores it in the operating system vault, replacing the one it holds.
        /// </summary>
        /// <exception cref="CryptographicException">The vault could not store the key.</exception>
        public static void Initialize()
        {
            var rsaKeyPair = CreateEncryptionKey();
            Save(rsaKeyPair);
        }

        private static string? ReadFromVault()
        {
            try
            {
                return VaultProvider.Instance.GetSecret(SecretKeyName);
            }
            catch (Exception exception)
            {
                throw VaultFailure("read", "from", exception);
            }
        }

        private static CryptographicException VaultFailure(string action, string preposition, Exception exception)
        {
            var reason = string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message.Trim();

            return new CryptographicException(
                $"Could not {action} the BYO encryption key '{SecretKeyName}' {preposition} {VaultName}: {reason} " +
                "BYO keeps this key only in the operating system vault, so secrets are unavailable until the vault works.",
                exception);
        }

        private static string VaultName
        {
            get
            {
                if (OperatingSystem.IsWindows())
                {
                    return "the Windows Credential Manager";
                }

                if (OperatingSystem.IsMacOS())
                {
                    return "the macOS Keychain";
                }

                return "the Linux keyring (secret-tool from libsecret-tools, with a running Secret Service such as GNOME Keyring)";
            }
        }
    }
}
