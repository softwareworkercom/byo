using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.CLI.Service
{
    /// <summary>
    /// Packs secrets into a transfer file for another computer, and unpacks one.
    /// <para>
    /// The file is encrypted with AES-256-GCM under a key derived from a one-time transfer code. The code is random, with
    /// 150 bits of entropy, so it cannot be guessed and needs no slow key derivation. Names and values are encrypted
    /// together; the header (format, version, dates and salt) is authenticated, so a changed file does not decrypt.
    /// There is no public key, which makes the file as safe against a future quantum computer as AES-256 is.
    /// </para>
    /// </summary>
    public static class SecretsTransferService
    {
        public const string FileFormat = "byo-secrets-transfer";
        public const int FileVersion = 1;

        /// <summary>How long a transfer file can be imported for, unless the export says otherwise.</summary>
        public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);

        /// <summary>The longest a transfer file can be importable for.</summary>
        public static readonly TimeSpan MaximumLifetime = TimeSpan.FromDays(30);

        // Crockford base32: no I, L, O or U, so a code read aloud or copied by hand is not misread.
        private const string CodeAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        private const int CodeLength = 30;          // 30 characters of 5 bits: 150 bits
        private const int CodeGroupLength = 5;

        private const int SaltSize = 32;
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int KeySize = 32;
        private const string TimestampFormat = "yyyy-MM-ddTHH:mm:ssZ";

        private static readonly byte[] KeyDerivationInfo = Encoding.ASCII.GetBytes($"{FileFormat} v{FileVersion}");
        private static readonly JsonSerializerOptions FileJsonOptions = new() { WriteIndented = true };

        /// <summary>
        /// Creates a transfer code: 30 random letters and digits in groups of five, such as
        /// <c>7KQ2M-9XWTP-4HJ6R-BCN8D-V3YZA-5EFGS</c>.
        /// </summary>
        public static string GenerateCode()
        {
            var characters = RandomNumberGenerator.GetItems<char>(CodeAlphabet, CodeLength);
            return string.Join('-', characters.Chunk(CodeGroupLength).Select(group => new string(group)));
        }

        /// <summary>
        /// The secrets <paramref name="keys"/> selects: a comma-separated list of keys or key prefixes, or <c>*</c> for
        /// every secret.
        /// </summary>
        public static Dictionary<string, string> Select(IReadOnlyDictionary<string, string> secrets, string keys)
        {
            var entries = keys.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

            return secrets
                .Where(secret => entries.Any(entry => entry == "*" || secret.Key.StartsWith(entry, StringComparison.Ordinal)))
                .ToDictionary(secret => secret.Key, secret => secret.Value);
        }

        /// <summary>
        /// Encrypts <paramref name="secrets"/> under <paramref name="code"/> and returns the content of the transfer file,
        /// which <see cref="Import"/> accepts until <paramref name="lifetime"/> has passed.
        /// </summary>
        /// <exception cref="SecretsTransferException">There is nothing to export, or the code or lifetime is invalid.</exception>
        public static string Export(IReadOnlyDictionary<string, string> secrets, string code, TimeSpan lifetime, DateTimeOffset? now = null)
        {
            if (secrets.Count == 0)
            {
                throw new SecretsTransferException("There are no secrets to export.");
            }

            if (lifetime <= TimeSpan.Zero || lifetime > MaximumLifetime)
            {
                throw new SecretsTransferException(
                    $"A transfer file can be importable for up to {MaximumLifetime.TotalHours:0} hours ({MaximumLifetime.TotalDays:0} days).");
            }

            var created = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
            var file = new TransferFile
            {
                Format = FileFormat,
                Version = FileVersion,
                Created = FormatTimestamp(created),
                Expires = FormatTimestamp(created + lifetime),
                Salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltSize))
            };

            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var tag = new byte[TagSize];
            byte[] ciphertext;

            // The key comes first: an invalid code stops here, before the secrets are laid out in memory.
            var key = DeriveKey(code, Convert.FromBase64String(file.Salt));
            var plaintext = Array.Empty<byte>();

            try
            {
                plaintext = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>(secrets));
                ciphertext = new byte[plaintext.Length];

                using var aes = new AesGcm(key, TagSize);
                aes.Encrypt(nonce, plaintext, ciphertext, tag, GetAuthenticatedHeader(file));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plaintext);
            }

            file.Nonce = Convert.ToBase64String(nonce);
            file.Tag = Convert.ToBase64String(tag);
            file.Data = Convert.ToBase64String(ciphertext);

            return JsonSerializer.Serialize(file, FileJsonOptions);
        }

        /// <summary>
        /// Decrypts the content of a transfer file with <paramref name="code"/> and returns its secrets.
        /// </summary>
        /// <exception cref="SecretsTransferException">
        /// The content is not a transfer file this version reads, the code is wrong, the file was changed, or it expired.
        /// </exception>
        public static Dictionary<string, string> Import(string fileContent, string code, DateTimeOffset? now = null)
        {
            var file = ReadFile(fileContent);

            byte[] salt, nonce, tag, ciphertext;
            try
            {
                salt = Convert.FromBase64String(file.Salt ?? string.Empty);
                nonce = Convert.FromBase64String(file.Nonce ?? string.Empty);
                tag = Convert.FromBase64String(file.Tag ?? string.Empty);
                ciphertext = Convert.FromBase64String(file.Data ?? string.Empty);
            }
            catch (FormatException)
            {
                throw NotATransferFile();
            }

            if (salt.Length != SaltSize || nonce.Length != NonceSize || tag.Length != TagSize || ciphertext.Length == 0)
            {
                throw NotATransferFile();
            }

            var key = DeriveKey(code, salt);
            var plaintext = new byte[ciphertext.Length];

            try
            {
                try
                {
                    using var aes = new AesGcm(key, TagSize);
                    aes.Decrypt(nonce, ciphertext, tag, plaintext, GetAuthenticatedHeader(file));
                }
                catch (CryptographicException)
                {
                    throw new SecretsTransferException("The transfer code is wrong, or the file was changed after it was exported.");
                }

                // The dates are trusted only now: they are part of what the code authenticates.
                if (!TryParseTimestamp(file.Expires, out var expires))
                {
                    throw NotATransferFile();
                }

                if ((now ?? DateTimeOffset.UtcNow) > expires)
                {
                    throw new SecretsTransferException(
                        $"This transfer file expired on {expires.ToLocalTime():yyyy-MM-dd HH:mm}. Export the secrets again.");
                }

                return JsonSerializer.Deserialize<Dictionary<string, string>>(plaintext) ?? throw NotATransferFile();
            }
            catch (JsonException)
            {
                throw NotATransferFile();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }

        private static TransferFile ReadFile(string fileContent)
        {
            TransferFile? file;
            try
            {
                file = JsonSerializer.Deserialize<TransferFile>(fileContent);
            }
            catch (JsonException)
            {
                throw NotATransferFile();
            }

            if (file == null || file.Format != FileFormat)
            {
                throw NotATransferFile();
            }

            if (file.Version != FileVersion)
            {
                throw new SecretsTransferException(
                    $"This transfer file uses format version {file.Version}, and this version of BYO reads version {FileVersion}. Update BYO to import it.");
            }

            return file;
        }

        /// <summary>
        /// Derives the file's AES key from the code. The code is random, so HKDF is enough; a slow password hash would add
        /// nothing.
        /// </summary>
        private static byte[] DeriveKey(string code, byte[] salt)
        {
            var normalizedCode = Encoding.ASCII.GetBytes(NormalizeCode(code));
            try
            {
                return HKDF.DeriveKey(HashAlgorithmName.SHA256, normalizedCode, KeySize, salt, KeyDerivationInfo);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(normalizedCode);
            }
        }

        /// <summary>
        /// Reduces a typed code to its 30 characters: upper case, without the dashes and spaces, and with the letters
        /// people type for a digit (O for 0, I or L for 1) put right.
        /// </summary>
        private static string NormalizeCode(string code)
        {
            var normalized = new StringBuilder(CodeLength);
            foreach (var character in code ?? string.Empty)
            {
                if (character == '-' || char.IsWhiteSpace(character))
                {
                    continue;
                }

                normalized.Append(char.ToUpperInvariant(character) switch
                {
                    'O' => '0',
                    'I' or 'L' => '1',
                    var other => other
                });
            }

            if (normalized.Length != CodeLength || normalized.ToString().Any(character => !CodeAlphabet.Contains(character)))
            {
                throw new SecretsTransferException(
                    $"A transfer code has {CodeLength} letters and digits, such as 7KQ2M-9XWTP-4HJ6R-BCN8D-V3YZA-5EFGS. Check it and try again.");
            }

            return normalized.ToString();
        }

        /// <summary>The header fields exactly as the file holds them, so a change to any of them fails decryption.</summary>
        private static byte[] GetAuthenticatedHeader(TransferFile file)
        {
            return Encoding.UTF8.GetBytes(string.Join('\n', file.Format, file.Version, file.Created, file.Expires, file.Salt));
        }

        private static string FormatTimestamp(DateTimeOffset value)
        {
            return value.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture);
        }

        private static bool TryParseTimestamp(string? value, out DateTimeOffset timestamp)
        {
            return DateTimeOffset.TryParseExact(
                value,
                TimestampFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out timestamp);
        }

        private static SecretsTransferException NotATransferFile()
        {
            return new SecretsTransferException("This is not a secrets transfer file made by 'byo configuration secrets export'.");
        }

        private sealed class TransferFile
        {
            [JsonPropertyName("format")]
            public string? Format { get; set; }

            [JsonPropertyName("version")]
            public int Version { get; set; }

            [JsonPropertyName("created")]
            public string? Created { get; set; }

            [JsonPropertyName("expires")]
            public string? Expires { get; set; }

            [JsonPropertyName("salt")]
            public string? Salt { get; set; }

            [JsonPropertyName("nonce")]
            public string? Nonce { get; set; }

            [JsonPropertyName("tag")]
            public string? Tag { get; set; }

            [JsonPropertyName("data")]
            public string? Data { get; set; }
        }
    }

    /// <summary>A secrets transfer that cannot go ahead; the message says why, in terms the user can act on.</summary>
    public sealed class SecretsTransferException(string message) : Exception(message);
}
