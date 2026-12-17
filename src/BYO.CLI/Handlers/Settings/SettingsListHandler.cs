using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Settings
{
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("settings", "Settings operations", Level = 2)]
    [Command("list", "Read settings", Level = 3)]
    public class SettingsListHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            var settingsTable = new Table();
            settingsTable.Title = new TableTitle("Settings");
            settingsTable.AddColumn("Name");
            settingsTable.AddColumn("Value");

            var settings = SettingsService.GetList() ?? new Dictionary<string, string>();

            if (settings.Count == 0)
            {
                UserInterfaceService.ShowWarning("No settings found. Use 'byo configuration settings set --key <key> --value <value>' to add one.");
                return;
            }

            foreach (var item in settings.OrderBy(c => c.Key))
            {
                settingsTable.AddRow(
                    Markup.Escape(item.Key),
                    Markup.Escape(item.Value ?? string.Empty)
                );
            }

            UserInterfaceService.ShowTable(settingsTable);
        }
    }
}
