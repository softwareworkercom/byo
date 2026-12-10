using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.SDK.Model.Enums;

namespace SoftwareWorker.BYO.CLI.Handlers.Commands
{
    [Command("commands", "Saved command management")]
    [Command("set", "Create a new saved command", Level = 2)]
    [Parameter("bookmark", "Bookmark hierarchy path (e.g. DevOps/Deploy)", false, null)]
    [Parameter("name", "Command name", true, null)]
    [Parameter("executable", "Command executable (use {{tokenName}} for tokens resolved from configuration)", true, null)]
    [Parameter("shell", "Shell type (defaults to WindowsPowerShell on Windows)", false, "WindowsPowerShell|CrossPlatformPowerShell|Cmd|Wsl|Mxc")]
    [Parameter("directory", "Working directory", false, null)]
    internal class CommandSetHandler : BaseCommandHandler
    {
        public string? Name { get; set; }
        public string? Executable { get; set; }
        public string? Directory { get; set; }
        public string? Shell { get; set; }
        public string? Bookmark { get; set; }

        public override async Task ExecuteAsync()
        {
            if (string.IsNullOrEmpty(Name))
            {
                UserInterfaceService.ShowError("Command name is required");
                return;
            }

            if (string.IsNullOrEmpty(Executable))
            {
                UserInterfaceService.ShowError("Command executable is required");
                return;
            }

            var shell = ParseShell(Shell);

            var existingCommand = CommandService.GetList().FirstOrDefault(c =>
                c.Name.Equals(Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    FolderNavigationService.NormalizePath(c.Bookmark),
                    FolderNavigationService.NormalizePath(Bookmark),
                    StringComparison.OrdinalIgnoreCase));

            if (existingCommand != null)
            {
                if (!UserInterfaceService.Confirm($"A command named '{Name}' already exists in bookmark '{(string.IsNullOrWhiteSpace(Bookmark) ? "/" : Bookmark)}'. Do you want to update all other properties?"))
                {
                    UserInterfaceService.ShowWarning("Command update cancelled.");
                    return;
                }

                CommandService.UpdateByNameAndBookmark(Name, Bookmark, Executable, Directory, shell);
                UserInterfaceService.ShowGreen("Command updated successfully!");
                await Task.CompletedTask;
                return;
            }

            CommandService.Create(Name, Executable, Directory, shell, Bookmark);
            UserInterfaceService.ShowGreen("Command added successfully!");
            await Task.CompletedTask;
        }

        /// <summary>
        /// Parses a --shell value case-insensitively. "PowerShell" was the name of Windows PowerShell before PowerShell 7
        /// was supported, so it keeps that meaning for existing scripts.
        /// </summary>
        internal static ShellTypeEnum? ParseShell(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            if (value.Equals("PowerShell", StringComparison.OrdinalIgnoreCase))
            {
                return ShellTypeEnum.WindowsPowerShell;
            }

            return Enum.TryParse<ShellTypeEnum>(value, true, out var shell) ? shell : null;
        }
    }
}
