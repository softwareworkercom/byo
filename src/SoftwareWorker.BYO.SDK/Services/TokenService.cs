using Spectre.Console;
using SoftwareWorker.BYO.SDK.Helpers;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SoftwareWorker.BYO.SDK.Services
{
    public static class TokenService
    {
        private const string TokenPattern = @"\{\{([\w:\.]+)\}\}";

        /// <summary>
        /// Detects and replaces all tokens in the given text.
        /// Automatically extracts tokens, resolves their values, and performs replacement.
        /// </summary>
        /// <param name="text">Text containing tokens to replace.</param>
        /// <returns>Text with all tokens replaced by their resolved values.</returns>
        public static string ResolveTokens(string text, object obj = null, IReadOnlyDictionary<string, string>? tokenOverrides = null)
        {
            var effectiveTokenOverrides = GetEffectiveTokenOverrides(tokenOverrides);
            var tokenMatches = Regex.Matches(text, TokenPattern);
            var tokens = tokenMatches.Select(m => m.Groups[1].Value).Distinct().ToList();

            foreach (var token in tokens)
            {
                string? value = ResolveToken(token, obj, effectiveTokenOverrides, out var isSecret);
                if (value != null)
                {
                    text = Regex.Replace(text, $@"\{{\{{{token}\}}\}}", value, RegexOptions.IgnoreCase);
                    var displayValue = isSecret ? SecretRedactionService.MaskValue(value) : SecretRedactionService.Redact(value);
                    UserInterfaceService.ShowGrey($"Token {{{{{token}}}}} resolved with {displayValue}");
                }
            }

            return text;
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
        private static string? ResolveToken(string token, object obj, IReadOnlyDictionary<string, string>? tokenOverrides, out bool isSecret)
        {
            string? value;
            isSecret = false;

            if (TryResolveTokenFromOverrides(token, tokenOverrides, out value))
            {
                return value;
            }

            if (TryResolveTokenFromSystem(token, out value))
            {
                return value;
            }

            if (TryResolveTokenValueFromConfiguration(token, out value, out isSecret))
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

        private static bool TryResolveTokenValueFromConfiguration(string token, out string? value, out bool isSecret)
        {
            value = null;
            isSecret = false;
            var settings = SettingsService.GetList(token);
            var secrets = SecretsService.GetList(token);

            // Merge settings and secrets
            var allConfigurations = (settings ?? new Dictionary<string, string>())
                .Concat(secrets ?? new Dictionary<string, string>())
                .GroupBy(kvp => kvp.Key)
                .ToDictionary(g => g.Key, g => g.Last().Value);

            if (allConfigurations.Count > 0)
            {
                //If multiple settings found, ask user to select one
                if (allConfigurations.Count > 1)
                {
                    var selectedToken = UserInterfaceService.SelectSingleItem("token", allConfigurations.Keys.ToList());
                    value = allConfigurations[selectedToken];
                    isSecret = secrets?.ContainsKey(selectedToken) == true;
                }
                else if (allConfigurations.Count == 1)
                {
                    value = allConfigurations.Values.First();
                    isSecret = secrets?.ContainsKey(allConfigurations.Keys.First()) == true;
                }
            }

            if (string.IsNullOrEmpty(value))
            {
                isSecret = false;
                return false;
            }

            if (value.Contains("|"))
            {
                var items = value.Split('|').Select(v => v.Trim()).ToList();
                value = UserInterfaceService.SelectSingleItem("token", items);
            }

            if (isSecret)
            {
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
