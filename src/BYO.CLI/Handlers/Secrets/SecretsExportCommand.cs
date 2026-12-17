using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("secrets", "Encrypted secrets operations", Level = 2)]
    [Command("export", "Export secrets to an encrypted transfer file for another computer", Level = 3)]
    [Parameter("keys", "Comma-separated secret keys or key prefixes to export, or * for every secret", true, null)]
    [Parameter("file", "Path of the transfer file to create", true, null)]
    [Parameter("expires", "Hours the transfer file can be imported for (default 24, at most 720)", false, null)]
    public class SecretsExportCommand : BaseCommandHandler
    {
        public string? Keys { get; set; }
        public string? File { get; set; }
        public string? Expires { get; set; }

        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            if (!TryGetLifetime(out var lifetime))
            {
                UserInterfaceService.ShowError(
                    $"--expires is a whole number of hours from 1 to {SecretsTransferService.MaximumLifetime.TotalHours:0}.");
                return;
            }

            // Chosen by key only: nothing is decrypted until a person has agreed to the export.
            var secrets = SecretsService.GetKeys().ToDictionary(key => key, _ => string.Empty);
            if (secrets.Count == 0)
            {
                UserInterfaceService.ShowWarning("No secrets found. Use 'byo configuration secrets set --key <key> --value <value>' to add one.");
                return;
            }

            var selected = SelectSecrets(secrets);
            if (selected == null)
            {
                return;
            }

            var path = GetFilePath();
            if (path == null)
            {
                return;
            }

            // An export hands out the values with a code that opens them, so it needs a person, as showing a secret does.
            var keyring = SecretAccessPolicy.ForReveal($"export {selected.Count} secret(s) to '{path}'");
            selected = SecretsService.Decrypt(selected.Keys, keyring, register: false);

            var code = SecretsTransferService.GenerateCode();
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                System.IO.File.WriteAllText(path, SecretsTransferService.Export(selected, code, lifetime));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                UserInterfaceService.ShowError($"Could not write '{path}': {exception.Message}");
                return;
            }

            UserInterfaceService.ShowGreen($"Exported {selected.Count} secret(s) to {path}:");
            foreach (var key in selected.Keys.Order(StringComparer.Ordinal))
            {
                UserInterfaceService.WriteLine($"  {key}");
            }

            UserInterfaceService.WriteLine();
            UserInterfaceService.WriteLine($"Transfer code: {code}");
            UserInterfaceService.WriteLine();
            UserInterfaceService.ShowWarning(
                "The code is shown only now. Send the file by any means, and give the code another way: " +
                "whoever has both can read these secrets.");
            UserInterfaceService.ShowGrey(
                $"On the other computer run 'byo configuration secrets import --file <file>' before {DateTime.Now.Add(lifetime):yyyy-MM-dd HH:mm}, then delete the file.");
        }

        private bool TryGetLifetime(out TimeSpan lifetime)
        {
            lifetime = SecretsTransferService.DefaultLifetime;
            if (string.IsNullOrWhiteSpace(Expires))
            {
                return true;
            }

            if (!int.TryParse(Expires, out var hours) || hours < 1 || hours > SecretsTransferService.MaximumLifetime.TotalHours)
            {
                return false;
            }

            lifetime = TimeSpan.FromHours(hours);
            return true;
        }

        /// <summary>The secrets --keys names; a terminal user who leaves it out picks them from a list.</summary>
        private Dictionary<string, string>? SelectSecrets(Dictionary<string, string> secrets)
        {
            if (!string.IsNullOrWhiteSpace(Keys))
            {
                var selected = SecretsTransferService.Select(secrets, Keys);
                if (selected.Count == 0)
                {
                    UserInterfaceService.ShowError($"No secret matches --keys '{Keys}'. Use 'byo configuration secrets list' to see the keys.");
                    return null;
                }

                return selected;
            }

            if (!UserInterfaceService.IsInteractive)
            {
                UserInterfaceService.ShowError("Say which secrets to export with --keys: keys or key prefixes separated by commas, or * for every secret.");
                return null;
            }

            // Not SelectMultipleItems: it treats an empty selection as "all", and an export must never widen by accident.
            var chosen = UserInterfaceService.Prompt(
                new MultiSelectionPrompt<string>()
                    .Title("[cyan]Select the secrets to export (space to select, enter to confirm):[/]")
                    .PageSize(20)
                    .Required()
                    .UseConverter(Markup.Escape)
                    .AddChoices(secrets.Keys.Order(StringComparer.Ordinal)));

            return chosen.ToDictionary(key => key, key => secrets[key]);
        }

        /// <summary>The file to create; an existing file is replaced only when a terminal user agrees.</summary>
        private string? GetFilePath()
        {
            var file = File;
            if (string.IsNullOrWhiteSpace(file))
            {
                if (!UserInterfaceService.IsInteractive)
                {
                    UserInterfaceService.ShowError("Name the transfer file to create with --file.");
                    return null;
                }

                file = UserInterfaceService.AskInput("Transfer file to create");
            }

            var path = Path.GetFullPath(file);
            if (!System.IO.File.Exists(path))
            {
                return path;
            }

            if (!UserInterfaceService.IsInteractive)
            {
                UserInterfaceService.ShowError($"'{path}' already exists. Scripts cannot replace it; delete it first or choose another file.");
                return null;
            }

            if (!UserInterfaceService.Confirm($"'{Markup.Escape(path)}' already exists. Replace it?", defaultValue: false))
            {
                UserInterfaceService.ShowWarning("Export cancelled.");
                return null;
            }

            return path;
        }
    }
}
