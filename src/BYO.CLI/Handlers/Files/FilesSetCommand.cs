using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Files
{
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("files", "Saved text files operations", Level = 2)]
    [Command("set", "Save the path of a text file under a key; the file is read each time the key is used", Level = 3)]
    [Parameter("key", "The key to save the file's path under", true, null)]
    [Parameter("file", "Path of the text file. Only the path is saved, not the contents", true, null)]
    public class FilesSetCommand : BaseCommandHandler
    {
        public string? Key { get; set; }
        public string? File { get; set; }

        public override async Task ExecuteAsync()
        {
            var files = FilesService.GetList() ?? new Dictionary<string, string>();

            if (string.IsNullOrWhiteSpace(Key))
            {
                if (files.Count == 0)
                {
                    UserInterfaceService.ShowWarning("No files found. Use 'byo configuration files set --key <key> --file <path>' to add one.");
                    return;
                }

                Key = UserInterfaceService.SelectSingleItem("file to update", files.Keys.OrderBy(k => k).ToList());
            }

            if (string.IsNullOrWhiteSpace(File))
            {
                File = UserInterfaceService.Ask<string>($"Path of the file to save under [cyan]{Markup.Escape(Key)}[/]:");
            }

            // The file is read only to check that the path names a text file. Its contents are not saved.
            if (!FilesService.TryReadTextFile(File, out var fullPath, out _, out var error))
            {
                UserInterfaceService.ShowError($"Error: Cannot save file '{File}': {error}");
                ExitCode = 1;
                return;
            }

            if (files.ContainsKey(Key))
            {
                if (!UserInterfaceService.IsInteractive)
                {
                    UserInterfaceService.ShowError($"Error: File '{Key}' already exists. Delete it first with 'byo configuration files delete --key {Key}', or run the command in a terminal to replace it.");
                    ExitCode = 1;
                    return;
                }

                if (!UserInterfaceService.Confirm($"File '[cyan]{Markup.Escape(Key)}[/]' already exists. Do you want to replace it?"))
                {
                    UserInterfaceService.ShowWarning("File update cancelled.");
                    return;
                }
            }

            if (FilesService.Update(Key, fullPath) is null)
            {
                ExitCode = 1;
                return;
            }

            UserInterfaceService.ShowGreen($"Key={Key}, File={fullPath}");
            await Task.CompletedTask;
        }
    }
}
