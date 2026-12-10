using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Run
{
    /// <summary>
    /// How <c>byo run command</c>, <c>byo run workflow</c> and <c>byo run agent</c> let the user browse to an item when
    /// <c>--name</c> is not given: pick a bookmark (unless <c>--bookmark</c> was), then pick one of the items in it.
    /// </summary>
    internal static class RunSelection
    {
        public static T? SelectItemInBookmark<T>(
            List<T> items,
            string? bookmark,
            Func<T, string?> getBookmark,
            Func<T, string> getDisplayName,
            string selectionTitle,
            string itemType) where T : class
        {
            if (string.IsNullOrWhiteSpace(bookmark))
            {
                var bookmarks = items
                    .Select(item => FolderNavigationService.NormalizePath(getBookmark(item)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .Select(path => new BookmarkOption(path, string.IsNullOrEmpty(path) ? "(root)" : path))
                    .ToList();

                bookmark = UserInterfaceService.SelectSingleItem(
                    "bookmark",
                    bookmarks,
                    option => Markup.Escape(option.DisplayName)).Path;
            }

            var normalizedBookmark = FolderNavigationService.NormalizePath(bookmark);
            var itemsInBookmark = items
                .Where(item => string.Equals(
                    FolderNavigationService.NormalizePath(getBookmark(item)),
                    normalizedBookmark,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (itemsInBookmark.Count == 0)
            {
                var bookmarkLabel = string.IsNullOrEmpty(normalizedBookmark) ? "/" : normalizedBookmark;
                UserInterfaceService.ShowWarning($"No {itemType} found in bookmark '{bookmarkLabel}'.");
                return null;
            }

            return UserInterfaceService.SelectSingleItem(
                selectionTitle,
                itemsInBookmark,
                item => Markup.Escape(getDisplayName(item)));
        }

        private sealed record BookmarkOption(string Path, string DisplayName);
    }
}
