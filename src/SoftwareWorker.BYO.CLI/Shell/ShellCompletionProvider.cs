using SoftwareWorker.BYO.SDK.Helpers;
using SoftwareWorker.BYO.SDK.Services;
using System.CommandLine;
using System.CommandLine.Completions;

namespace SoftwareWorker.BYO.CLI.Shell
{
    internal enum ShellCompletionKind
    {
        Command,
        Builtin,
        Option,
        Value,
        File,
        Directory
    }

    /// <param name="Label">Text shown in the completion menu.</param>
    /// <param name="InsertText">Text that replaces the word being completed.</param>
    /// <param name="Description">Documentation shown next to the item.</param>
    /// <param name="FilterText">Text matched against the word being completed.</param>
    internal sealed record ShellCompletionItem(
        string Label,
        string InsertText,
        string? Description,
        ShellCompletionKind Kind,
        string FilterText);

    /// <param name="ReplaceStart">Start of the text replaced by an accepted item.</param>
    /// <param name="ReplaceEnd">End of the text replaced by an accepted item.</param>
    /// <param name="WordToComplete">The (unquoted) text between the start of the word and the caret.</param>
    internal sealed record ShellCompletionResult(
        int ReplaceStart,
        int ReplaceEnd,
        string WordToComplete,
        IReadOnlyList<ShellCompletionItem> Items)
    {
        public static ShellCompletionResult Empty(int caret) => new(caret, caret, string.Empty, []);
    }

    /// <summary>
    /// Suggests commands, options, option values and file system paths for the word under the caret.
    /// </summary>
    internal sealed class ShellCompletionProvider
    {
        private const int MaxPathEntries = 500;
        private static readonly string[] PathOptionHints = ["file", "path", "folder", "dir"];

        private readonly RootCommand _rootCommand;
        private readonly IReadOnlyDictionary<string, string> _builtins;
        private readonly HashSet<string> _builtinNames;

        public ShellCompletionProvider(RootCommand rootCommand, IReadOnlyDictionary<string, string> builtins)
        {
            _rootCommand = rootCommand;
            _builtins = builtins;
            _builtinNames = [.. builtins.Keys];
        }

        public ShellCompletionResult GetCompletions(string text, int caret)
        {
            caret = Math.Clamp(caret, 0, text.Length);
            var tokens = ShellTokenizer.Tokenize(text);

            var currentIndex = tokens.FindIndex(t => t.Start <= caret && caret <= t.End);
            var current = currentIndex >= 0 ? tokens[currentIndex] : null;
            var precedingCount = currentIndex >= 0 ? currentIndex : tokens.Count(t => t.End < caret);

            var word = current == null
                ? string.Empty
                : ShellTokenizer.Tokenize(text[current.Start..caret]).FirstOrDefault()?.Value ?? string.Empty;
            var replaceStart = current?.Start ?? caret;
            var replaceEnd = current?.End ?? caret;

            var state = CommandLineAnalyzer.Walk(_rootCommand, _builtinNames, tokens, precedingCount);
            var precedingTokens = tokens.Take(precedingCount).ToList();
            var candidates = GetCandidates(state, word, precedingTokens);

            return new ShellCompletionResult(replaceStart, replaceEnd, word, Filter(candidates, word));
        }

        private IEnumerable<ShellCompletionItem> GetCandidates(
            CommandLineState state,
            string word,
            IReadOnlyList<ShellToken> precedingTokens)
        {
            if (state.PendingOption != null)
            {
                var bookmarkCompletions = GetBookmarkAndNameCandidates(state, precedingTokens);
                return bookmarkCompletions ?? GetValueCandidates(state.PendingOption, word);
            }

            if (state.IsDynamicValuePending && !CommandLineAnalyzer.IsOptionLike(word))
            {
                return LooksLikePath(word) ? GetPathCandidates(word) : [];
            }

            if (word.StartsWith('-'))
            {
                return GetOptionCandidates(state);
            }

            var command = state.CurrentCommand;
            var candidates = command.Subcommands
                .Where(c => !c.Hidden)
                .Select(c => new ShellCompletionItem(c.Name, c.Name, c.Description, ShellCompletionKind.Command, c.Name))
                .ToList();

            if (state.WordCount == 0)
            {
                candidates.AddRange(_builtins.Select(b =>
                    new ShellCompletionItem(b.Key, b.Key, b.Value, ShellCompletionKind.Builtin, b.Key)));
            }

            // Executable commands also offer their options once the user starts a new word.
            if (word.Length == 0 && state.WordCount > 0 && (command.Subcommands.Count == 0 || command.Action != null))
            {
                candidates.AddRange(GetOptionCandidates(state));
            }

            if (LooksLikePath(word))
            {
                candidates.AddRange(GetPathCandidates(word));
            }

            return candidates;
        }

        private static IEnumerable<ShellCompletionItem> GetOptionCandidates(CommandLineState state)
        {
            return CommandLineAnalyzer.GetOptionsInScope(state)
                .Where(o => !o.Hidden && !state.UsedOptions.Contains(o))
                .Select(o => new ShellCompletionItem(o.Name, o.Name, o.Description, ShellCompletionKind.Option, o.Name));
        }

        private static IEnumerable<ShellCompletionItem>? GetBookmarkAndNameCandidates(
            CommandLineState state,
            IReadOnlyList<ShellToken> precedingTokens)
        {
            if (state.PendingOption == null)
            {
                return null;
            }

            var commandPath = state.CommandPath.Select(command => command.Name).ToList();
            var isRun = commandPath.Count == 3 && string.Equals(commandPath[1], "run", StringComparison.OrdinalIgnoreCase);
            var isCommandSet = commandPath.Count == 3 &&
                string.Equals(commandPath[1], "bookmarks", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(commandPath[2], "set", StringComparison.OrdinalIgnoreCase);
            var isPipelineSet = commandPath.Count == 3 &&
                string.Equals(commandPath[1], "pipelines", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(commandPath[2], "set", StringComparison.OrdinalIgnoreCase);
            var isAgentSet = commandPath.Count == 3 &&
                string.Equals(commandPath[1], "agents", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(commandPath[2], "set", StringComparison.OrdinalIgnoreCase);
            if (!isRun && !isCommandSet && !isPipelineSet && !isAgentSet)
            {
                return null;
            }

            // The kind of item the command works on: the last word of "run <kind>", or what "bookmarks set", "pipelines set" or "agents set" saves.
            var target = isRun ? commandPath[2] : isCommandSet ? "bookmark" : isPipelineSet ? "pipeline" : "agent";
            var isAgent = string.Equals(target, "agent", StringComparison.OrdinalIgnoreCase);

            // Agents are found by name alone, so only 'agents set' takes a --folder for them.
            var bookmark = isAgent && isRun ? null : GetOptionValue(precedingTokens, "--folder");
            IEnumerable<ShellCompletionItem> Complete(IEnumerable<string> values) => values
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .Select(value => new ShellCompletionItem(
                    value,
                    ShellTokenizer.Quote(value),
                    null,
                    ShellCompletionKind.Value,
                    value));

            if (string.Equals(state.PendingOption.Name, "--folder", StringComparison.Ordinal))
            {
                var bookmarks = new List<string>();
                if (string.Equals(target, "bookmark", StringComparison.OrdinalIgnoreCase))
                {
                    bookmarks.AddRange(CommandService.GetList().Select(command => command.Bookmark ?? string.Empty));
                }
                if (string.Equals(target, "pipeline", StringComparison.OrdinalIgnoreCase))
                {
                    bookmarks.AddRange(WorkflowService.GetList().Select(workflow => workflow.Bookmark ?? string.Empty));
                }
                if (isAgent && isAgentSet)
                {
                    bookmarks.AddRange(GetAgentsForCompletion().Select(agent => agent.Bookmark ?? string.Empty));
                }

                return Complete(bookmarks.Select(value =>
                {
                    var normalized = FolderNavigationService.NormalizePath(value);
                    return string.IsNullOrEmpty(normalized) ? "/" : normalized;
                }));
            }

            if (isAgent && string.Equals(state.PendingOption.Name, "--harness", StringComparison.Ordinal))
            {
                return Complete(AgentService.GetTools().Select(tool => tool.Id));
            }

            if (!string.Equals(state.PendingOption.Name, "--name", StringComparison.Ordinal))
            {
                return null;
            }

            var normalizedBookmark = FolderNavigationService.NormalizePath(bookmark);
            if (isAgent)
            {
                // Agent names are unique, so every agent is offered until a bookmark given to 'agents set' narrows the list.
                return Complete(GetAgentsForCompletion()
                    .Where(agent => bookmark == null || string.Equals(
                        FolderNavigationService.NormalizePath(agent.Bookmark),
                        normalizedBookmark,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(agent => agent.Name));
            }

            var names = new List<string>();
            if (string.Equals(target, "bookmark", StringComparison.OrdinalIgnoreCase))
            {
                names.AddRange(CommandService.GetList()
                    .Where(command => string.Equals(
                        FolderNavigationService.NormalizePath(command.Bookmark),
                        normalizedBookmark,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(command => command.Name ?? command.Executable));
            }
            if (string.Equals(target, "pipeline", StringComparison.OrdinalIgnoreCase))
            {
                names.AddRange(WorkflowService.GetList()
                    .Where(workflow => string.Equals(
                        FolderNavigationService.NormalizePath(workflow.Bookmark),
                        normalizedBookmark,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(workflow => workflow.Name));
            }

            return Complete(names);
        }

        private static IReadOnlyList<SoftwareWorker.BYO.SDK.Model.Agent> GetAgentsForCompletion()
        {
            try
            {
                return AgentService.GetList();
            }
            catch (Exception exception) when (exception is InvalidDataException or System.Text.Json.JsonException or IOException)
            {
                // A malformed agents.json is reported by the agents commands, not while completing.
                return [];
            }
        }

        private static string? GetOptionValue(IReadOnlyList<ShellToken> tokens, string optionName)
        {
            for (var index = 0; index < tokens.Count; index++)
            {
                var token = tokens[index].Value;
                if (token.StartsWith(optionName + "=", StringComparison.OrdinalIgnoreCase) ||
                    token.StartsWith(optionName + ":", StringComparison.OrdinalIgnoreCase))
                {
                    return token[(optionName.Length + 1)..];
                }

                if (string.Equals(token, optionName, StringComparison.OrdinalIgnoreCase) && index + 1 < tokens.Count)
                {
                    return tokens[index + 1].Value;
                }
            }

            return null;
        }

        private static IEnumerable<ShellCompletionItem> GetValueCandidates(Option option, string word)
        {
            var candidates = new List<ShellCompletionItem>();

            try
            {
                candidates.AddRange(option.GetCompletions(CompletionContext.Empty).Select(c =>
                {
                    var value = c.InsertText ?? c.Label;
                    return new ShellCompletionItem(
                        c.Label,
                        ShellTokenizer.Quote(value),
                        c.Documentation ?? c.Detail,
                        ShellCompletionKind.Value,
                        value);
                }));
            }
            catch
            {
                // A faulty completion source must never break typing.
            }

            var isPathOption = PathOptionHints.Any(hint => option.Name.Contains(hint, StringComparison.OrdinalIgnoreCase));
            if (isPathOption || LooksLikePath(word))
            {
                candidates.AddRange(GetPathCandidates(word));
            }

            return candidates;
        }

        private static IEnumerable<ShellCompletionItem> GetPathCandidates(string word)
        {
            var separatorIndex = word.LastIndexOfAny(['/', '\\']);
            var typedDirectory = separatorIndex >= 0 ? word[..(separatorIndex + 1)] : string.Empty;
            var namePrefix = word[(separatorIndex + 1)..];
            var separator = separatorIndex >= 0 ? word[separatorIndex] : Path.DirectorySeparatorChar;

            string searchDirectory;
            try
            {
                var expandedDirectory = typedDirectory.StartsWith('~')
                    ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + typedDirectory[1..]
                    : typedDirectory;
                searchDirectory = expandedDirectory.Length == 0
                    ? Environment.CurrentDirectory
                    : Path.GetFullPath(expandedDirectory, Environment.CurrentDirectory);
            }
            catch
            {
                return [];
            }

            if (!Directory.Exists(searchDirectory))
            {
                return [];
            }

            var includeHidden = namePrefix.StartsWith('.');
            var items = new List<ShellCompletionItem>();

            try
            {
                foreach (var entry in new DirectoryInfo(searchDirectory).EnumerateFileSystemInfos().Take(MaxPathEntries))
                {
                    if (!includeHidden && entry.Name.StartsWith('.'))
                    {
                        continue;
                    }

                    if (!entry.Name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var isDirectory = entry is DirectoryInfo;
                    var label = isDirectory ? entry.Name + separator : entry.Name;
                    var path = typedDirectory + label;

                    items.Add(new ShellCompletionItem(
                        label,
                        ShellTokenizer.Quote(path),
                        isDirectory ? "Directory" : "File",
                        isDirectory ? ShellCompletionKind.Directory : ShellCompletionKind.File,
                        path));
                }
            }
            catch
            {
                // Unreadable directories simply produce no suggestions.
            }

            return items
                .OrderBy(i => i.Kind == ShellCompletionKind.Directory ? 0 : 1)
                .ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase);
        }

        private static List<ShellCompletionItem> Filter(IEnumerable<ShellCompletionItem> candidates, string word)
        {
            var distinct = candidates.DistinctBy(c => (c.InsertText, c.Kind)).ToList();
            if (word.Length == 0)
            {
                return distinct;
            }

            // Prefix matches first, then matches anywhere in the text.
            var prefixMatches = distinct.Where(c => c.FilterText.StartsWith(word, StringComparison.OrdinalIgnoreCase));
            var containsMatches = distinct.Where(c =>
                !c.FilterText.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
                c.FilterText.Contains(word, StringComparison.OrdinalIgnoreCase));

            return prefixMatches.Concat(containsMatches).ToList();
        }

        private static bool LooksLikePath(string word)
        {
            return word.Contains('/') ||
                   word.Contains('\\') ||
                   word.StartsWith('.') ||
                   word.StartsWith('~') ||
                   (word.Length >= 2 && char.IsLetter(word[0]) && word[1] == ':');
        }
    }
}
