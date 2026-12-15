using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Run
{
    /// <summary>
    /// <c>byo run command</c>: finds a saved command by <c>--bookmark</c> and <c>--name</c>, or lets the user browse to
    /// it, resolves its tokens and runs it in its shell. Any other <c>--key value</c> pair is a token value.
    /// </summary>
    [AllowDynamicParameters]
    [Command("run", "Run a saved command, workflow, or AI agent")]
    [Command("command", "Run a saved command", Level = 2)]
    [Parameter("bookmark", "Bookmark hierarchy path to locate the command", false, null)]
    [Parameter("name", "Name of the command to run", false, null)]
    internal sealed class RunCommandHandler : BaseCommandHandler
    {
        public string? Name { get; set; }
        public string? Bookmark { get; set; }

        public override async Task ExecuteAsync()
        {
            var commands = CommandService.GetList().ToList();
            if (commands.Count == 0)
            {
                UserInterfaceService.ShowWarning("No commands found. Use 'byo commands create' first.");
                return;
            }

            var selectedCommand = FindCommand(commands, Name, Bookmark);
            if (selectedCommand == null)
            {
                return;
            }

            var label = $"Command '{selectedCommand.Name}'";
            var resolvedExecutable = TokenService.ResolveTokensFor(label, selectedCommand.Executable);
            var resolvedDirectory = string.IsNullOrWhiteSpace(selectedCommand.Directory)
                ? null
                : TokenService.ResolveTokensFor($"The directory of command '{selectedCommand.Name}'", selectedCommand.Directory);

            TerminalService.Run(
                resolvedExecutable,
                resolvedDirectory,
                shell: selectedCommand.Shell);

            await Task.CompletedTask;
        }

        private static SoftwareWorker.BYO.SDK.Model.ShellCommand? FindCommand(
            List<SoftwareWorker.BYO.SDK.Model.ShellCommand> commands, string? name, string? bookmark)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                var chosen = RunSelection.SelectItemInBookmark(
                    commands,
                    bookmark,
                    c => c.Bookmark,
                    c => string.IsNullOrWhiteSpace(c.Name)
                        ? c.Executable
                        : $"{c.Name} ({c.Executable})",
                    "command to run",
                    "commands");
                if (chosen == null)
                {
                    UserInterfaceService.ShowWarning("No command selected.");
                }

                return chosen;
            }

            var normalizedBookmark = FolderNavigationService.NormalizePath(bookmark);
            var selected = commands.FirstOrDefault(c =>
                string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    FolderNavigationService.NormalizePath(c.Bookmark),
                    normalizedBookmark,
                    StringComparison.OrdinalIgnoreCase));
            if (selected == null)
            {
                var bookmarkLabel = string.IsNullOrWhiteSpace(bookmark) ? "/" : bookmark;
                UserInterfaceService.ShowWarning($"Command '{name}' was not found in bookmark '{bookmarkLabel}'.");
            }

            return selected;
        }
    }
}
