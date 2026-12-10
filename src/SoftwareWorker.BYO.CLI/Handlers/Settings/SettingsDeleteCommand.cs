using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Settings
{
    [Command("settings", "Settings operations")]
    [Command("delete", "Delete a setting", Level = 2)]
    [Parameter("key", "The key to delete", true, null)]
    public class SettingsDeleteCommand : BaseCommandHandler
    {
        public string? Key { get; set; }

        public override async Task ExecuteAsync()
        {
            if (string.IsNullOrWhiteSpace(Key))
            {
                UserInterfaceService.ShowError("Key is required for delete.");
                return;
            }

            SettingsService.Delete(Key);
            Console.WriteLine($"Deleted setting with Key={Key}");
        }
    }
}
