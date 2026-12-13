namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Remembers the secret values resolved during this process and masks them in anything the CLI
    /// shows or logs, so a token such as <c>{{Factory:API_KEY}}</c> never reaches the terminal or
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

        private static readonly object Gate = new();
        private static readonly HashSet<string> Known = new(StringComparer.Ordinal);
        private static volatile (string Secret, string Masked)[] _longestFirst = [];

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
                        .OrderByDescending(s => s.Length)
                        .Select(s => (s, MaskValue(s)))
                        .ToArray();
                }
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
    }
}
