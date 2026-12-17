using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Secrets;

namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Encrypted secrets. A caller can have a secret used without being able to show it: every read states what the
    /// value is wanted for (<see cref="SecretPurpose"/>), and that decides whether it is given.
    /// </summary>
    public static class SecretsService
    {
        public static string SecretsFilePath { get; set; } = SystemConstants.STORAGE_SECRETS_FILE;
        public static string SettingsFilePath { get; set; } = SystemConstants.STORAGE_SETTINGS_FILE;

        /// <summary>
        /// Gets a secret for use inside this process, for example to sign a request. Do not print the value: output
        /// that contains it is masked, and showing a secret is a different request, <see cref="SecretPurpose.Reveal"/>.
        /// </summary>
        /// <exception cref="SecretAccessDeniedException">Secrets are sealed and locked.</exception>
        public static string? Get(string key) => Get(key, SecretPurpose.Use);

        /// <summary>Gets a secret for <paramref name="purpose"/>.</summary>
        /// <exception cref="SecretAccessDeniedException">The value may not be given for that purpose to this caller.</exception>
        public static string? Get(string key, SecretPurpose purpose)
        {
            if (!ContainsKey(key))
            {
                UserInterfaceService.ShowError($"Error: Key '{key}' was not found in Secrets.");
                return null;
            }

            var keyring = Authorize(purpose, $"show the secret '{key}'");
            return Decrypt([key], keyring, register: purpose != SecretPurpose.Reveal).GetValueOrDefault(key);
        }

        /// <summary>
        /// Gets the secrets whose key starts with <paramref name="startsWithKey"/> for use inside this process. Do not
        /// print the values; see <see cref="Get(string)"/>.
        /// </summary>
        /// <exception cref="SecretAccessDeniedException">Secrets are sealed and locked.</exception>
        public static Dictionary<string, string>? GetList(string startsWithKey = "") => GetList(startsWithKey, SecretPurpose.Use);

        /// <summary>Gets the secrets whose key starts with <paramref name="startsWithKey"/> for <paramref name="purpose"/>.</summary>
        /// <exception cref="SecretAccessDeniedException">The values may not be given for that purpose to this caller.</exception>
        public static Dictionary<string, string>? GetList(string startsWithKey, SecretPurpose purpose)
        {
            var keys = GetKeys(startsWithKey);
            if (keys.Count == 0)
            {
                return null;
            }

            var keyring = Authorize(purpose, keys.Count == 1 ? $"show the secret '{keys[0]}'" : $"show {keys.Count} secrets");
            return Decrypt(keys, keyring, register: purpose != SecretPurpose.Reveal);
        }

        /// <summary>
        /// The keys of the secrets whose key starts with <paramref name="startsWithKey"/>, without decrypting anything.
        /// Anyone may list them, and it works while sealed secrets are locked.
        /// </summary>
        public static IReadOnlyList<string> GetKeys(string startsWithKey = "")
        {
            return StorageService.LoadDictionary(SecretsFilePath).Keys
                .Where(key => key.StartsWith(startsWithKey ?? string.Empty))
                .ToList();
        }

        /// <summary>True when a secret has exactly this key.</summary>
        public static bool ContainsKey(string key) => StorageService.LoadDictionary(SecretsFilePath).ContainsKey(key);

        /// <summary>
        /// Gets a secret to put into <paramref name="text"/>, which a person must have approved, or returns null when
        /// there is no such secret.
        /// </summary>
        /// <param name="label">What the text is, such as "Command 'Deploy'", for messages.</param>
        /// <param name="secrets">The secrets the text can receive; found from its tokens when null.</param>
        /// <exception cref="SecretAccessDeniedException">No person approved the text, or secrets are sealed and locked.</exception>
        internal static string? GetForInjection(string key, string text, string label, IReadOnlyCollection<string>? secrets = null)
        {
            if (!ContainsKey(key))
            {
                return null;
            }

            var keyring = SecretAccessPolicy.ForInjection(text, label, secrets);
            var value = Decrypt([key], keyring, register: false).GetValueOrDefault(key);

            // Whatever receives the value may echo it, so it is masked in everything BYO shows or logs from now on.
            SecretRedactionService.Register(value);
            return value;
        }

        /// <summary>
        /// Decrypts the secrets with these exact keys using a keyring <see cref="SecretAccessPolicy"/> returned.
        /// </summary>
        /// <param name="register">Mask the values in BYO's output from now on. False only when the point is to show them.</param>
        internal static Dictionary<string, string> Decrypt(IReadOnlyCollection<string> keys, SecretKeyring keyring, bool register)
        {
            var stored = StorageService.LoadDictionary(SecretsFilePath);
            var found = keys.Where(stored.ContainsKey).ToList();
            var result = new Dictionary<string, string>();
            if (found.Count == 0)
            {
                return result;
            }

            var values = keyring.Decrypt(found.Select(key => stored[key]).ToArray());
            for (var index = 0; index < found.Count; index++)
            {
                result[found[index]] = values[index];
                if (register)
                {
                    SecretRedactionService.RegisterUsed(values[index]);
                }
            }

            return result;
        }

        public static string? Update(string key, string value)
        {
            var settings = SettingsService.GetList() ?? new Dictionary<string, string>();

            // Validate mutual exclusivity between Settings and Secrets
            if (settings.ContainsKey(key))
            {
                UserInterfaceService.ShowError($"Error: Cannot add key '{key}' to Secrets because it already exists in Settings. Delete the existing entry first.");
                return null;
            }

            if (FilesService.ContainsKey(key))
            {
                UserInterfaceService.ShowError($"Error: Cannot add key '{key}' to Secrets because it already exists in Files. Delete the existing entry first.");
                return null;
            }

            var encryptedValue = EncryptionService.EncryptVaultEntry(value);
            var secrets = StorageService.LoadDictionary(SecretsFilePath);
            secrets[key] = encryptedValue;
            StorageService.SaveDictionary(SecretsFilePath, secrets);

            return encryptedValue;
        }

        public static void Delete(string key)
        {
            var secrets = StorageService.LoadDictionary(SecretsFilePath);

            if (secrets.ContainsKey(key))
            {
                secrets.Remove(key);
                StorageService.SaveDictionary(SecretsFilePath, secrets);
            }
            else
            {
                UserInterfaceService.ShowError($"Error: Key '{key}' was not found in Secrets.");
            }
        }

        private static SecretKeyring Authorize(SecretPurpose purpose, string revealAction) => purpose switch
        {
            SecretPurpose.Use => SecretAccessPolicy.ForUse(),
            SecretPurpose.Reveal => SecretAccessPolicy.ForReveal(revealAction),
            SecretPurpose.Inject => throw new ArgumentException(
                "BYO puts secrets into commands and MCP servers itself, after checking that a person approved the text they go into: use a {{Key}} token, or an MCP server's EnvSecrets or HeaderSecrets.",
                nameof(purpose)),
            _ => throw new ArgumentOutOfRangeException(nameof(purpose))
        };
    }
}
