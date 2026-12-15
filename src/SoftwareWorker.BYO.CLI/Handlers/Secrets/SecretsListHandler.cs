using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    /// <summary>
    /// <c>byo secrets list</c>: the keys of the stored secrets, never their values. Nothing is decrypted, so anyone,
    /// an AI agent included, may run it, and it works while sealed secrets are locked.
    /// </summary>
    [Command("secrets", "Encrypted secrets operations")]
    [Command("list", "List the keys of the stored secrets", Level = 2)]
    public class SecretsListHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            var keys = SecretsService.GetKeys();

            if (keys.Count == 0)
            {
                UserInterfaceService.ShowWarning("No secrets found. Use 'byo secrets set --key <key> --value <value>' to add one.");
                return;
            }

            var secretsTable = new Table();
            secretsTable.Title = new TableTitle("Secrets");
            secretsTable.AddColumn("Name");

            foreach (var key in keys.OrderBy(key => key))
            {
                secretsTable.AddRow(Markup.Escape(key));
            }

            UserInterfaceService.ShowTable(secretsTable);
            UserInterfaceService.ShowGrey("Values are not listed. A person can see one with 'byo secrets show --key <key>'.");

            await Task.CompletedTask;
        }
    }
}
