using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SoftwareWorker.BYO.SDK.Secrets
{
    /// <summary>
    /// The seal file, <c>~/byo/seal.json</c>. While it exists, the key that decrypts secrets is no longer in the
    /// operating system vault, where any program running as the user can read it. It is in this file, encrypted under
    /// a passphrase only a person knows, so nothing can decrypt secrets until that person unlocks them.
    /// </summary>
    /// <remarks>
    /// The private key is encrypted with a random master key (AES-256-GCM), and the master key with a key derived from
    /// the passphrase (PBKDF2-HMAC-SHA256). Keeping the two apart lets another way to unlock, such as a platform
    /// authenticator, be added later as a second copy of the master key without rewriting the private key.
    /// </remarks>
    internal sealed class SecretSeal
    {
        public const int CurrentVersion = 1;
        public const int MinimumPassphraseLength = 8;

        private const int KeySize = 32;
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int SaltSize = 32;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        /// <summary>PBKDF2 rounds for a new seal. A seal is opened with the rounds it was made with.</summary>
        internal static int Iterations { get; set; } = 600_000;

        public static string FilePath { get; set; } = Path.Combine(SystemConstants.USER_PROFILE_FOLDER, "seal.json");

        /// <summary>True when secrets are sealed.</summary>
        public static bool Exists => File.Exists(FilePath);

        public int Version { get; set; } = CurrentVersion;

        public DateTime Created { get; set; }

        /// <summary>The public half of the sealed key, as Base64 SubjectPublicKeyInfo.</summary>
        public string PublicKey { get; set; } = string.Empty;

        /// <summary>The private key, encrypted with the master key.</summary>
        public Box Key { get; set; } = new();

        /// <summary>The master key, encrypted with a key derived from the passphrase.</summary>
        public PassphraseSlot Passphrase { get; set; } = new();

        public class Box
        {
            public string Nonce { get; set; } = string.Empty;

            public string Tag { get; set; } = string.Empty;

            public string Data { get; set; } = string.Empty;
        }

        public sealed class PassphraseSlot : Box
        {
            public string Salt { get; set; } = string.Empty;

            public int Iterations { get; set; }
        }

        /// <summary>Seals <paramref name="keyPair"/> under <paramref name="passphrase"/>. Nothing is written until <see cref="Save"/>.</summary>
        /// <exception cref="ArgumentException">The passphrase is too short.</exception>
        public static SecretSeal Create(string keyPair, string passphrase)
        {
            if (passphrase == null || passphrase.Length < MinimumPassphraseLength)
            {
                throw new ArgumentException($"The passphrase must be at least {MinimumPassphraseLength} characters.");
            }

            var normalized = EncryptionService.NormalizeKeyPair(keyPair);
            var seal = new SecretSeal
            {
                Created = DateTime.UtcNow,
                PublicKey = EncryptionService.ExportPublicKey(normalized)
            };

            var master = RandomNumberGenerator.GetBytes(KeySize);
            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var wrapping = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
            var privateKey = Encoding.UTF8.GetBytes(normalized);
            try
            {
                seal.Key = Encrypt(master, privateKey, seal.AssociatedData, new Box());
                seal.Passphrase = Encrypt(wrapping, master, seal.AssociatedData, new PassphraseSlot
                {
                    Salt = Convert.ToBase64String(salt),
                    Iterations = Iterations
                });
            }
            finally
            {
                CryptographicOperations.ZeroMemory(master);
                CryptographicOperations.ZeroMemory(wrapping);
                CryptographicOperations.ZeroMemory(privateKey);
            }

            return seal;
        }

        /// <summary>Returns the sealed key pair.</summary>
        /// <exception cref="SecretAccessDeniedException">The passphrase is not correct, or the seal file was changed.</exception>
        public string Open(string passphrase)
        {
            byte[]? master = null;
            byte[]? privateKey = null;
            var wrapping = Rfc2898DeriveBytes.Pbkdf2(passphrase ?? string.Empty, Convert.FromBase64String(Passphrase.Salt),
                Passphrase.Iterations, HashAlgorithmName.SHA256, KeySize);
            try
            {
                master = Decrypt(wrapping, Passphrase, AssociatedData);
                privateKey = Decrypt(master, Key, AssociatedData);
                var keyPair = Encoding.UTF8.GetString(privateKey);
                if (EncryptionService.ExportPublicKey(keyPair) != PublicKey)
                {
                    throw new CryptographicException("The sealed key does not match the seal's public key.");
                }

                return keyPair;
            }
            catch (Exception exception) when (exception is CryptographicException or FormatException)
            {
                throw new SecretAccessDeniedException("The passphrase is not correct.", exception);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(wrapping);
                if (master != null)
                {
                    CryptographicOperations.ZeroMemory(master);
                }

                if (privateKey != null)
                {
                    CryptographicOperations.ZeroMemory(privateKey);
                }
            }
        }

        /// <exception cref="InvalidDataException">The seal file is not one this version of BYO can read.</exception>
        public static SecretSeal Load()
        {
            SecretSeal? seal;
            try
            {
                seal = JsonSerializer.Deserialize<SecretSeal>(File.ReadAllText(FilePath), JsonOptions);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException($"The seal file '{FilePath}' is not valid JSON, so secrets cannot be unlocked. Restore it from a backup.", exception);
            }

            if (seal == null || seal.Version != CurrentVersion || string.IsNullOrWhiteSpace(seal.PublicKey)
                || string.IsNullOrWhiteSpace(seal.Key.Data) || string.IsNullOrWhiteSpace(seal.Passphrase.Data)
                || string.IsNullOrWhiteSpace(seal.Passphrase.Salt) || seal.Passphrase.Iterations <= 0)
            {
                throw new InvalidDataException($"The seal file '{FilePath}' is incomplete or was made by another version of BYO, so secrets cannot be unlocked. Restore it from a backup.");
            }

            return seal;
        }

        public void Save()
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Written beside the file and moved over it, so a crash never leaves half a seal.
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, JsonOptions));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporary, FilePath, overwrite: true);
        }

        public static void Delete() => File.Delete(FilePath);

        /// <summary>Authenticated with every encrypted part, so a part cannot be moved into another seal.</summary>
        private byte[] AssociatedData => Encoding.UTF8.GetBytes($"byo-seal|{Version}|{PublicKey}");

        private static T Encrypt<T>(byte[] key, byte[] plaintext, byte[] associatedData, T box) where T : Box
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[TagSize];
            using (var aes = new AesGcm(key, TagSize))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
            }

            box.Nonce = Convert.ToBase64String(nonce);
            box.Tag = Convert.ToBase64String(tag);
            box.Data = Convert.ToBase64String(ciphertext);
            return box;
        }

        private static byte[] Decrypt(byte[] key, Box box, byte[] associatedData)
        {
            var ciphertext = Convert.FromBase64String(box.Data);
            var plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(Convert.FromBase64String(box.Nonce), ciphertext, Convert.FromBase64String(box.Tag), plaintext, associatedData);
            return plaintext;
        }
    }
}
