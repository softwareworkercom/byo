using Spectre.Console;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Helpers;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SoftwareWorker.BYO.SDK.Services
{
    public static class TokenService
    {
        private const string TokenPattern = @"\{\{([\w:\.]+)\}\}";

        // A {{File:<path>}} token, whose path may contain {{Name}} tokens, or a {{Name}} token.
        private static readonly Regex AnyTokenRegex = new(
            @"\{\{(?:File:(?<path>(?:[^{}]|\{\{[\w:\.]+\}\})+)|(?<token>[\w:\.]+))\}\}",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex NameTokenRegex = new(TokenPattern, RegexOptions.CultureInvariant);

        /// <summary>
        /// The folder a relative <c>{{File:path}}</c> path is resolved against: BYO's storage location, <c>~/byo</c>, so
        /// the token reads the same file whichever folder a command, workflow or schedule runs from.
        /// </summary>
        internal static string FileTokenDirectoryPath { get; set; } = SystemConstants.USER_PROFILE_FOLDER;

        /// <summary>
        /// Detects and replaces all tokens in the given text.
        /// Automatically extracts tokens, resolves their values, and performs replacement.
        /// A <c>{{File:path}}</c> token is replaced with the contents of that file.
        /// Values are inserted as they are: they are not searched for further tokens.
        /// </summary>
        /// <param name="text">Text containing tokens to replace.</param>
        /// <returns>Text with all tokens replaced by their resolved values.</returns>
        /// <exception cref="SecretAccessDeniedException">
        /// A token names a secret, and no person approved <paramref name="text"/> to receive secrets. See
        /// <c>byo configuration secrets approve</c>.
        /// </exception>
        public static string ResolveTokens(string text, object obj = null, IReadOnlyDictionary<string, string>? tokenOverrides = null)
        {
            return ResolveTokensFor("A command or setting", text, obj, tokenOverrides);
        }

        /// <summary>
        /// <see cref="ResolveTokens"/>, saying what the text is (for example "Command 'Deploy'") so that a refusal to
        /// put a secret into it names it.
        /// </summary>
        internal static string ResolveTokensFor(string label, string text, object? obj = null, IReadOnlyDictionary<string, string>? tokenOverrides = null)
        {
            var effectiveTokenOverrides = GetEffectiveTokenOverrides(tokenOverrides);
            var resolvedTokens = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

            // Each token is resolved once per text, however often it appears, so a token that asks the user to choose asks once.
            string? Resolve(string token)
            {
                if (resolvedTokens.TryGetValue(token, out var resolved))
                {
                    return resolved;
                }

                var value = ResolveToken(token, text, label, obj, effectiveTokenOverrides, out var kind);

                // A saved file is reported, with its path, when it is read.
                if (value != null && kind != TokenValueKind.SavedFile)
                {
                    var displayValue = kind == TokenValueKind.Secret
                        ? SecretRedactionService.MaskValue(value)
                        : SecretRedactionService.Redact(value);
                    UserInterfaceService.ShowGrey($"Token {{{{{token}}}}} resolved with {displayValue}");
                }

                resolvedTokens[token] = value;
                return value;
            }

            return AnyTokenRegex.Replace(text, match => match.Groups["path"].Success
                ? ResolveFileToken(match.Value, match.Groups["path"].Value, Resolve)
                : Resolve(match.Groups["token"].Value) ?? match.Value);
        }

        /// <summary>
        /// Reads the file that a <c>{{File:path}}</c> token names, after resolving the <c>{{Name}}</c> tokens in its path,
        /// following the path rules of <see cref="FilesService.TryReadTextFile"/>. A relative path is resolved against
        /// BYO's storage location, <see cref="FileTokenDirectoryPath"/>, not the current directory.
        /// A file that cannot be read is reported and replaced with an empty string, like any other unresolved token.
        /// </summary>
        private static string ResolveFileToken(string tokenText, string pathText, Func<string, string?> resolveToken)
        {
            var path = NameTokenRegex.Replace(pathText, match => resolveToken(match.Groups[1].Value) ?? match.Value);

            if (!FilesService.TryReadTextFile(path, out var fullPath, out var contents, out var error, FileTokenDirectoryPath))
            {
                UserInterfaceService.ShowWarning(SecretRedactionService.Redact($"Token {tokenText} could not be resolved and has been replaced with an empty string: {error}"));
                return string.Empty;
            }

            contents = TrimTrailingLineBreaks(contents);
            UserInterfaceService.ShowGrey(SecretRedactionService.Redact($"Token {tokenText} resolved with the contents of {fullPath} ({contents.Length} characters)"));
            return contents;
        }

        /// <summary>
        /// Removes the line breaks at the end of a file's contents, as shell command substitution does, so a one-line
        /// file fits inside a command.
        /// </summary>
        private static string TrimTrailingLineBreaks(string contents)
        {
            return contents.TrimEnd('\r', '\n');
        }

        private static IReadOnlyDictionary<string, string>? GetEffectiveTokenOverrides(IReadOnlyDictionary<string, string>? tokenOverrides)
        {
            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (key, value) in ParseOverridesFromCommandLine(Environment.GetCommandLineArgs()))
            {
                merged[key] = value;
            }

            if (tokenOverrides != null)
            {
                foreach (var (key, value) in tokenOverrides)
                {
                    merged[key] = value;
                }
            }

            return merged.Count == 0 ? tokenOverrides : merged;
        }


        public static Dictionary<string, string> ParseOverridesFromCommandLine(IEnumerable<string> commandLineArgs)
        {
            var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var args = commandLineArgs.Skip(1).ToList();

            for (var index = 0; index < args.Count; index++)
            {
                var arg = args[index];
                if (!arg.StartsWith("--", StringComparison.Ordinal))
                {
                    continue;
                }

                var optionText = arg[2..].Trim();
                if (string.IsNullOrWhiteSpace(optionText) || optionText.Contains('='))
                {
                    continue;
                }

                if (index + 1 >= args.Count)
                {
                    continue;
                }

                var value = args[index + 1];
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
                {
                    continue;
                }

                overrides[optionText] = value;
                index++;
            }

            return overrides;
        }
        /// <summary>Where a resolved value came from, which decides how it is shown.</summary>
        private enum TokenValueKind
        {
            Value,
            Secret,
            SavedFile
        }

        private static string? ResolveToken(string token, string text, string label, object? obj, IReadOnlyDictionary<string, string>? tokenOverrides, out TokenValueKind kind)
        {
            string? value;
            kind = TokenValueKind.Value;

            if (TryResolveTokenFromOverrides(token, tokenOverrides, out value))
            {
                return value;
            }

            if (TryResolveTokenFromSystem(token, out value))
            {
                return value;
            }

            if (TryResolveTokenValueFromConfiguration(token, text, label, out value, out kind))
            {
                return value;
            }

            if (TryResolveTokensFromObject(token, out value, obj))
            {
                return value;
            }

            if (TryResolveTokensFromJsonElement(token, out value, obj))
            {
                return value;
            }

            UserInterfaceService.ShowWarning($"Token {{{{{token}}}}} could not be resolved and has been replaced with an empty string");
            return string.Empty;
        }

        /// <summary>
        /// Attempts to resolve a token value from the provided override dictionary.
        /// </summary>
        /// <remarks>
        /// This method handles special processing for the "DateTimeWindow" and "UtcDateTimeWindow" keys.
        /// Relative time expressions are converted into absolute datetimes using local or UTC time respectively.
        /// For all other tokens, the override value is returned as-is.
        /// </remarks>
        /// <param name="token">The token name to resolve (case-insensitive comparison).</param>
        /// <param name="tokenOverrides">The dictionary of token overrides to search. Can be null or empty.</param>
        /// <param name="value">
        /// When successful, contains the resolved token value formatted as "yyyy-MM-dd HH:mm" for date-time window tokens,
        /// or the raw override value for other tokens. Null if resolution fails.
        /// </param>
        /// <returns>
        /// True if the token was found in the overrides and successfully resolved; otherwise false.
        /// For date-time window tokens, returns true only if the corresponding DateTimeHelper conversion succeeds.
        /// </returns>
        private static bool TryResolveTokenFromOverrides(string token, IReadOnlyDictionary<string, string>? tokenOverrides, out string? value)
        {
            value = null;

            if (tokenOverrides == null || tokenOverrides.Count == 0)
            {
                return false;
            }

            foreach (var overrideItem in tokenOverrides)
            {
                if (!string.Equals(overrideItem.Key, token, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(overrideItem.Key, "DateTimeWindow", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(overrideItem.Key, "UtcDateTimeWindow", StringComparison.OrdinalIgnoreCase))
                {
                    var resolved = string.Equals(overrideItem.Key, "UtcDateTimeWindow", StringComparison.OrdinalIgnoreCase)
                        ? DateTimeHelper.TryResolveUtcRangeStart(overrideItem.Value, out value)
                        : DateTimeHelper.TryResolveRangeStart(overrideItem.Value, out value);

                    if (resolved)
                    {
                        return true;
                    }
                }

                value = overrideItem.Value;
                return true;
            }

            return false;
        }

        private static bool TryResolveTokenFromSystem(string token, out string? value)
        {
            value = null;
            switch (token)
            {
                case "DateNow":
                    value = $"{DateTime.Now:yyyy-MM-dd}";
                    break;
                case "DateTimeNow":
                    value = $"{DateTime.Now:yyyy-MM-dd HH:mm}";
                    break;
                case "UtcDateNow":
                    value = $"{DateTime.UtcNow:yyyy-MM-dd}";
                    break;
                case "UtcDateTimeNow":
                    value = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm}";
                    break;
                case "Guid":
                    value = Guid.NewGuid().ToString();
                    break;
            }

            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            return true;
        }

        /// <param name="text">
        /// The whole text the token is in. A secret is put only into text a person approved, so the text is what is
        /// checked: see <see cref="SecretsService.GetForInjection"/>.
        /// </param>
        /// <exception cref="SecretAccessDeniedException">The token names a secret, and no person approved <paramref name="text"/>.</exception>
        private static bool TryResolveTokenValueFromConfiguration(string token, string text, string label, out string? value, out TokenValueKind kind)
        {
            value = null;
            kind = TokenValueKind.Value;
            var settings = SettingsService.GetList(token);
            var secretKeys = SecretsService.GetKeys(token);
            var files = FilesService.GetList(token);

            // Merge settings, secrets and saved files. Secrets are known by key only: none is decrypted before one is chosen.
            var allKeys = (settings?.Keys ?? Enumerable.Empty<string>())
                .Concat(secretKeys)
                .Concat(files?.Keys ?? Enumerable.Empty<string>())
                .Distinct()
                .ToList();

            if (allKeys.Count == 0)
            {
                return false;
            }

            //If multiple settings found, ask user to select one
            var selectedKey = allKeys.Count > 1
                ? UserInterfaceService.SelectSingleItem("token", allKeys)
                : allKeys[0];

            if (files?.ContainsKey(selectedKey) == true)
            {
                // Only the path is saved: the file is read now, so the token gets its current contents. A file that
                // cannot be read is reported and replaced with an empty string, as a {{File:path}} token's is.
                kind = TokenValueKind.SavedFile;
                if (!FilesService.TryReadSavedFile(selectedKey, out var fullPath, out var contents, out var error))
                {
                    UserInterfaceService.ShowWarning(SecretRedactionService.Redact($"Token {{{{{token}}}}} could not be resolved and has been replaced with an empty string: {error}"));
                    value = string.Empty;
                    return true;
                }

                // A saved file is inserted whole: a '|' in it is content, not a list of choices.
                value = TrimTrailingLineBreaks(contents);
                UserInterfaceService.ShowGrey(SecretRedactionService.Redact($"Token {{{{{token}}}}} resolved with the contents of {fullPath} ({value.Length} characters)"));
                return true;
            }

            var isSecret = secretKeys.Contains(selectedKey);
            value = isSecret
                ? SecretsService.GetForInjection(selectedKey, text, label)
                : settings![selectedKey];

            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            if (value.Contains("|"))
            {
                var items = value.Split('|').Select(v => v.Trim()).ToList();
                value = UserInterfaceService.SelectSingleItem("token", items);
            }

            if (isSecret)
            {
                kind = TokenValueKind.Secret;
                SecretRedactionService.Register(value);
            }

            return true;
        }

        private static bool TryResolveTokensFromObject(string token, out string? value, object obj)
        {
            value = null;

            if (obj == null)
                return false;

            // Skip JsonElement objects - they are handled by TryResolveTokensFromJsonElement
            if (obj is JsonElement)
                return false;

            // Split token by '.' to handle nested properties (e.g., "Component.Repository.Name")
            var tokenParts = token.Split('.');

            // Single-part tokens (no class prefix) are not resolved from object
            if (tokenParts.Length < 2)
                return false;

            object? currentObj = obj;
            bool propertyResolved = false;

            foreach (var part in tokenParts)
            {
                if (currentObj == null)
                    return false;

                var type = currentObj.GetType();
                var property = type.GetProperty(part, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);

                if (property == null)
                    continue; // skip class-name prefix parts

                propertyResolved = true;
                currentObj = property.GetValue(currentObj);
            }

            if (!propertyResolved)
                return false;

            value = currentObj?.ToString() ?? string.Empty;

            return true;
        }

        /// <summary>
        /// Resolves token values from a JsonElement object by traversing nested properties.
        /// Supports dot-notation for nested JSON objects (e.g., "Item.Address.City").
        /// </summary>
        private static bool TryResolveTokensFromJsonElement(string token, out string? value, object obj)
        {
            value = null;

            if (obj is not JsonElement element)
                return false;

            if (element.ValueKind != JsonValueKind.Object)
                return false;

            var tokenParts = token.Split('.');
            var currentElement = element;

            foreach (var part in tokenParts)
            {
                if (currentElement.ValueKind != JsonValueKind.Object)
                    return false;

                // Case-insensitive property lookup
                var found = false;
                foreach (var property in currentElement.EnumerateObject())
                {
                    if (string.Equals(property.Name, part, StringComparison.OrdinalIgnoreCase))
                    {
                        currentElement = property.Value;
                        found = true;
                        break;
                    }
                }

                if (!found)
                    return false;
            }

            value = currentElement.ValueKind switch
            {
                JsonValueKind.String => currentElement.GetString(),
                JsonValueKind.Number => currentElement.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => null,
                _ => currentElement.GetRawText()
            };

            return !string.IsNullOrEmpty(value);
        }
    }
}
