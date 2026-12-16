using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Files
{
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("files", "Saved text files operations", Level = 2)]
    [Command("delete", "Delete a saved file's key; the file on disk is not touched", Level = 3)]
    [Parameter("key", "The key to delete", true, null)]
    public class FilesDeleteCommand : BaseCommandHandler
    {
        public string? Key { get; set; }

        public override async Task ExecuteAsync()
        {
            if (string.IsNullOrWhiteSpace(Key))
            {
                UserInterfaceService.ShowError("Key is required for delete.");
                ExitCode = 1;
                return;
            }

            if (!FilesService.Delete(Key))
            {
                ExitCode = 1;
                return;
            }

            Console.WriteLine($"Deleted file with Key={Key}");
            await Task.CompletedTask;
        }
    }
}
