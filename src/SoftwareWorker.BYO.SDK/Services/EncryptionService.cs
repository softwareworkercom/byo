using SoftwareWorker.BYO.SDK.Secrets;
using System.Security.Cryptography;
using System.Text;

namespace SoftwareWorker.BYO.SDK.Services
{
    public class EncryptionService
    {
        private const string Pkcs8Prefix = "pkcs8:";

        // AES-GCM constants
        private const int NonceSize = 12;       // 96-bit nonce for AES-GCM (recommended size)
        private const int TagSize = 16;         // 128-bit authentication tag
        private const int KeySize = 32;         // 256-bit key for AES-256

        /// <summary>
        /// Encrypts a vault entry using RSA-OAEP with SHA-256.
        /// For larger data, uses hybrid encryption (AES-GCM + RSA).
        /// Without <paramref name="newRSAKeyPair"/> it uses the key secrets are stored under: the one in the operating
        /// system vault, or the sealed key through BYO's secrets broker.
        /// </summary>
        public static string EncryptVaultEntry(string vaultEntryValue, string? newRSAKeyPair = null)
        {
            if (string.IsNullOrEmpty(vaultEntryValue))
                throw new ArgumentNullException(nameof(vaultEntryValue));

            if (newRSAKeyPair == null)
            {
                return SecretKeyring.Current.Encrypt(vaultEntryValue);
            }

            var rsaKeyPair = newRSAKeyPair;

            byte[] plaintext = Encoding.UTF8.GetBytes(vaultEntryValue);

            using (RSA rsa = RSA.Create())
            {
                ImportPrivateKey(rsa, rsaKeyPair);

                // RSA-OAEP with SHA-256 has a maximum payload size of: KeySize/8 - 2*HashSize - 2
                // For 4096-bit key with SHA-256: 512 - 64 - 2 = 446 bytes
                int maxRsaPayload = (rsa.KeySize / 8) - (2 * 32) - 2;

                if (plaintext.Length <= maxRsaPayload)
                {
                    // Direct RSA encryption for small data
                    var encryptedData = rsa.Encrypt(plaintext, RSAEncryptionPadding.OaepSHA256);
                    // Prefix with 0x00 to indicate direct RSA encryption
                    byte[] result = new byte[1 + encryptedData.Length];
                    result[0] = 0x00;
                    Buffer.BlockCopy(encryptedData, 0, result, 1, encryptedData.Length);
                    return Convert.ToBase64String(result);
                }
                else
                {
                    // Hybrid encryption for larger data
                    // Generate random AES key and encrypt data with AES-GCM
                    byte[] aesKey = RandomNumberGenerator.GetBytes(KeySize);
                    byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
                    byte[] ciphertext = new byte[plaintext.Length];
                    byte[] tag = new byte[TagSize];

                    try
                    {
                        using (AesGcm aesGcm = new AesGcm(aesKey, TagSize))
                        {
                            aesGcm.Encrypt(nonce, plaintext, ciphertext, tag);
                        }

                        // Encrypt the AES key with RSA
                        byte[] encryptedAesKey = rsa.Encrypt(aesKey, RSAEncryptionPadding.OaepSHA256);

                        // Format: [0x01][EncryptedKeyLength (2 bytes)][EncryptedKey][Nonce][Tag][Ciphertext]
                        int totalLength = 1 + 2 + encryptedAesKey.Length + NonceSize + TagSize + ciphertext.Length;
                        byte[] result = new byte[totalLength];
                        int offset = 0;

                        result[offset++] = 0x01; // Hybrid encryption marker

                        // Store encrypted key length (big-endian)
                        result[offset++] = (byte)(encryptedAesKey.Length >> 8);
                        result[offset++] = (byte)(encryptedAesKey.Length & 0xFF);

                        Buffer.BlockCopy(encryptedAesKey, 0, result, offset, encryptedAesKey.Length);
                        offset += encryptedAesKey.Length;

                        Buffer.BlockCopy(nonce, 0, result, offset, NonceSize);
                        offset += NonceSize;

                        Buffer.BlockCopy(tag, 0, result, offset, TagSize);
                        offset += TagSize;

                        Buffer.BlockCopy(ciphertext, 0, result, offset, ciphertext.Length);

                        return Convert.ToBase64String(result);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(aesKey);
                        CryptographicOperations.ZeroMemory(plaintext);
                    }
                }
            }
        }

        /// <summary>
        /// Decrypts a vault entry. Automatically detects direct RSA or hybrid encryption.
        /// It uses the key secrets are stored under: the one in the operating system vault, or the sealed key through
        /// BYO's secrets broker, which answers only while a person has unlocked it.
        /// </summary>
        /// <exception cref="SecretAccessDeniedException">Secrets are sealed and locked.</exception>
        public static string DecryptVaultEntry(string vaultEntryValue)
        {
            if (string.IsNullOrEmpty(vaultEntryValue))
                throw new ArgumentNullException(nameof(vaultEntryValue));

            return SecretKeyring.Current.Decrypt(vaultEntryValue);
        }

        /// <summary>Decrypts a vault entry with the given key pair instead of the one secrets are stored under.</summary>
        internal static string DecryptWithKey(string vaultEntryValue, string rsaKeyPair)
        {
            if (string.IsNullOrEmpty(vaultEntryValue))
                throw new ArgumentNullException(nameof(vaultEntryValue));

            byte[] encryptedData = Convert.FromBase64String(vaultEntryValue);

            if (encryptedData.Length < 1)
                throw new CryptographicException("Invalid encrypted data.");

            using (RSA rsa = RSA.Create())
            {
                ImportPrivateKey(rsa, rsaKeyPair);

                byte encryptionType = encryptedData[0];

                if (encryptionType == 0x00)
                {
                    // Direct RSA decryption
                    byte[] rsaCiphertext = new byte[encryptedData.Length - 1];
                    Buffer.BlockCopy(encryptedData, 1, rsaCiphertext, 0, rsaCiphertext.Length);

                    var decryptedData = rsa.Decrypt(rsaCiphertext, RSAEncryptionPadding.OaepSHA256);
                    return Encoding.UTF8.GetString(decryptedData);
                }
                else if (encryptionType == 0x01)
                {
                    // Hybrid decryption
                    int offset = 1;

                    // Read encrypted key length
                    int encryptedKeyLength = (encryptedData[offset] << 8) | encryptedData[offset + 1];
                    offset += 2;

                    // Extract encrypted AES key
                    byte[] encryptedAesKey = new byte[encryptedKeyLength];
                    Buffer.BlockCopy(encryptedData, offset, encryptedAesKey, 0, encryptedKeyLength);
                    offset += encryptedKeyLength;

                    // Decrypt AES key using RSA
                    byte[] aesKey = rsa.Decrypt(encryptedAesKey, RSAEncryptionPadding.OaepSHA256);

                    try
                    {
                        // Extract nonce
                        byte[] nonce = new byte[NonceSize];
                        Buffer.BlockCopy(encryptedData, offset, nonce, 0, NonceSize);
                        offset += NonceSize;

                        // Extract tag
                        byte[] tag = new byte[TagSize];
                        Buffer.BlockCopy(encryptedData, offset, tag, 0, TagSize);
                        offset += TagSize;

                        // Extract ciphertext
                        byte[] ciphertext = new byte[encryptedData.Length - offset];
                        Buffer.BlockCopy(encryptedData, offset, ciphertext, 0, ciphertext.Length);

                        // Decrypt with AES-GCM
                        byte[] plaintext = new byte[ciphertext.Length];
                        using (AesGcm aesGcm = new AesGcm(aesKey, TagSize))
                        {
                            aesGcm.Decrypt(nonce, ciphertext, tag, plaintext);
                        }

                        return Encoding.UTF8.GetString(plaintext);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(aesKey);
                    }
                }
                else
                {
                    throw new CryptographicException($"Unknown encryption type: {encryptionType}");
                }
            }
        }


        /// <summary>
        /// Securely compares two byte arrays in constant time to prevent timing attacks.
        /// </summary>
        public static bool SecureCompare(byte[] a, byte[] b)
        {
            return CryptographicOperations.FixedTimeEquals(a, b);
        }

        /// <summary>
        /// Generates a cryptographically secure random string of the specified length.
        /// </summary>
        public static string GenerateSecureRandomString(int length)
        {
            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789!@#$%^&*";
            byte[] randomBytes = RandomNumberGenerator.GetBytes(length);
            char[] result = new char[length];

            for (int i = 0; i < length; i++)
            {
                result[i] = chars[randomBytes[i] % chars.Length];
            }

            return new string(result);
        }

        /// <summary>The key pair in the PKCS#8 form BYO stores, whatever form it came in.</summary>
        internal static string NormalizeKeyPair(string keyPair)
        {
            using var rsa = RSA.Create();
            ImportPrivateKey(rsa, keyPair);
            var privateKey = rsa.ExportPkcs8PrivateKey();
            try
            {
                return $"{Pkcs8Prefix}{Convert.ToBase64String(privateKey)}";
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        /// <summary>The public half of a key pair, as Base64 SubjectPublicKeyInfo. It identifies the key without giving it away.</summary>
        internal static string ExportPublicKey(string keyPair)
        {
            using var rsa = RSA.Create();
            ImportPrivateKey(rsa, keyPair);
            return Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
        }

        /// <summary>
        /// Bytes only the holder of the private key can compute, the same for every form the key pair is stored in.
        /// Keys for other uses, such as signing approvals, are derived from them.
        /// </summary>
        internal static byte[] ExportKeyMaterial(string keyPair)
        {
            using var rsa = RSA.Create();
            ImportPrivateKey(rsa, keyPair);
            var parameters = rsa.ExportParameters(includePrivateParameters: true);
            try
            {
                return SHA256.HashData([.. parameters.Modulus!, .. parameters.D!]);
            }
            finally
            {
                foreach (var part in new[] { parameters.D, parameters.P, parameters.Q, parameters.DP, parameters.DQ, parameters.InverseQ })
                {
                    if (part != null)
                    {
                        CryptographicOperations.ZeroMemory(part);
                    }
                }
            }
        }

        private static void ImportPrivateKey(RSA rsa, string privateKey)
        {
            if (string.IsNullOrWhiteSpace(privateKey))
                throw new CryptographicException("RSA private key is empty.");

            if (privateKey.StartsWith(Pkcs8Prefix, StringComparison.Ordinal))
            {
                var payload = privateKey[Pkcs8Prefix.Length..];
                var keyBytes = Convert.FromBase64String(payload);
                rsa.ImportPkcs8PrivateKey(keyBytes, out _);
                return;
            }

            // Backward compatibility with legacy XML keys.
            rsa.FromXmlString(privateKey);
        }
    }
}
