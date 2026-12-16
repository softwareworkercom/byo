using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Commands
{
    [Command("bookmarks", "Saved commands, organised in bookmarks")]
    [Command("delete", "Delete a saved command", Level = 2)]
    internal class CommandDeleteHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            var commands = CommandService.GetList().ToList();

            if (commands.Count == 0)
            {
                UserInterfaceService.ShowWarning("No saved commands found. Use 'byo bookmarks set' to add a command.");
                return;
            }

            var selectedCommand = FolderNavigationService.NavigateAndSelect(
                commands,
                c => c.Bookmark,
                c => string.IsNullOrWhiteSpace(c.Name) ? c.Executable : c.Name,
                "command to delete");

            if (selectedCommand == null)
            {
                UserInterfaceService.ShowWarning("No command selected.");
                return;
            }

            // Confirm deletion
            var selectedCommandName = string.IsNullOrWhiteSpace(selectedCommand.Name)
                ? selectedCommand.Executable
                : selectedCommand.Name;

            if (!UserInterfaceService.Confirm($"Are you sure you want to delete '{selectedCommandName}'?"))
            {
                UserInterfaceService.ShowWarning("Deletion cancelled.");
                return;
            }

            // Remove the command
            CommandService.Delete(selectedCommand);

            UserInterfaceService.ShowGreen($"Command '{selectedCommandName}' deleted successfully.");

            await Task.CompletedTask;
        }
    }
}
