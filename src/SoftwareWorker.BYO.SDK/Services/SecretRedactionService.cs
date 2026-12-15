using Spectre.Console;
using System.Text.Encodings.Web;

namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Remembers the secret values decrypted during this process and masks them in anything the CLI shows or logs, so
    /// a token such as <c>{{Factory:API_KEY}}</c>, or a secret a plugin command used, never reaches the terminal or
    /// <c>logs.txt</c> in clear text. The command that is actually executed is never redacted.
    /// </summary>
    public static class SecretRedactionService
    {
        /// <summary>Hides the middle of a secret. Fixed length so it does not leak the secret's length.</summary>
        public const string Mask = "********";

        /// <summary>
        /// Secrets shorter than this are not masked inside larger text, because replacing a one or two
        /// character value everywhere would garble unrelated output.
        /// </summary>
        internal const int MinimumLength = 4;

        /// <summary>
        /// Secrets shorter than this are masked completely, because showing their first and last
        /// character would give away too much of them.
        /// </summary>
        internal const int MinimumLengthToShowEnds = 8;

        /// <summary>
        /// A secret that a command merely used is masked only from this length. Short values that are kept as secrets
        /// are often ordinary words, such as a user name, and masking those everywhere would garble output that never
        /// held the secret. A secret put into a command through a token is masked from <see cref="MinimumLength"/>.
        /// </summary>
        internal const int MinimumLengthWhenUsed = 12;

        private static readonly object Gate = new();
        private static readonly HashSet<string> Known = new(StringComparer.Ordinal);
        private static volatile (string Secret, string Masked)[] _longestFirst = [];

        /// <summary>True once a secret value has been registered in this process.</summary>
        internal static bool HasSecrets => _longestFirst.Length > 0;

        /// <summary>
        /// Masks a secret, keeping only its first and last character (for example <c>i********A</c>) so
        /// people can tell which secret was used. Short secrets are masked completely.
        /// </summary>
        public static string MaskValue(string? secretValue)
        {
            if (string.IsNullOrEmpty(secretValue) || secretValue.Length < MinimumLengthToShowEnds)
            {
                return Mask;
            }

            return $"{secretValue[0]}{Mask}{secretValue[^1]}";
        }

        /// <summary>Marks a resolved secret value so <see cref="Redact"/> masks it from now on.</summary>
        public static void Register(string? secretValue)
        {
            if (string.IsNullOrWhiteSpace(secretValue) || secretValue.Length < MinimumLength)
            {
                return;
            }

            lock (Gate)
            {
                if (Known.Add(secretValue))
                {
                    // Longest first, so a secret that contains another one is masked as a whole.
                    _longestFirst = Known
                        .SelectMany(Forms)
                        .DistinctBy(item => item.Secret)
                        .OrderByDescending(item => item.Secret.Length)
                        .ToArray();
                }
            }
        }

        /// <summary>
        /// Marks a secret that a command decrypted to use, so it is masked if the command's output ever contains it.
        /// Values shorter than <see cref="MinimumLengthWhenUsed"/> are left alone.
        /// </summary>
        internal static void RegisterUsed(string? secretValue)
        {
            if (secretValue != null && secretValue.Length >= MinimumLengthWhenUsed)
            {
                Register(secretValue);
            }
        }

        /// <summary>Returns <paramref name="text"/> with every registered secret replaced by its <see cref="MaskValue"/>.</summary>
        public static string Redact(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text ?? string.Empty;
            }

            foreach (var (secret, masked) in _longestFirst)
            {
                text = text.Replace(secret, masked, StringComparison.Ordinal);
            }

            return text;
        }

        /// <summary>
        /// The ways a secret can be written in BYO's output, each with its mask written the same way: as it is, escaped
        /// inside JSON (for example <c>+</c> as <c>+</c>), and escaped inside console markup. The mask is escaped
        /// too, so masking a secret inside a JSON document leaves the document valid.
        /// </summary>
        private static IEnumerable<(string Secret, string Masked)> Forms(string secret)
        {
            var masked = MaskValue(secret);
            yield return (secret, masked);
            yield return (JavaScriptEncoder.Default.Encode(secret), JavaScriptEncoder.Default.Encode(masked));
            yield return (JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(secret), JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(masked));
            yield return (Markup.Escape(secret), Markup.Escape(masked));
        }
    }
}
