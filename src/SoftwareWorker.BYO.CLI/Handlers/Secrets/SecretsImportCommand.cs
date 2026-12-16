using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("secrets", "Encrypted secrets operations", Level = 2)]
    [Command("import", "Import secrets from a transfer file made by 'configuration secrets export'", Level = 3)]
    [Parameter("file", "Path of the transfer file", true, null)]
    public class SecretsImportCommand : BaseCommandHandler
    {
        public string? File { get; set; }

        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            var file = File;
            if (string.IsNullOrWhiteSpace(file))
            {
                if (!UserInterfaceService.IsInteractive)
                {
                    UserInterfaceService.ShowError("Name the transfer file with --file.");
                    return;
                }

                file = UserInterfaceService.AskInput("Transfer file");
            }

            var path = Path.GetFullPath(file);
            if (!System.IO.File.Exists(path))
            {
                UserInterfaceService.ShowError($"File not found: {path}");
                return;
            }

            string content;
            try
            {
                content = System.IO.File.ReadAllText(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                UserInterfaceService.ShowError($"Could not read '{path}': {exception.Message}");
                return;
            }

            var code = ReadCode();
            if (string.IsNullOrWhiteSpace(code))
            {
                UserInterfaceService.ShowError(
                    "No transfer code was given. In a script, send it on standard input: echo <code> | byo configuration secrets import --file <file>.");
                return;
            }

            Dictionary<string, string> imported;
            try
            {
                imported = SecretsTransferService.Import(content, code);
            }
            catch (SecretsTransferException exception)
            {
                UserInterfaceService.ShowError(exception.Message);
                return;
            }

            Store(imported, path);
        }

        /// <summary>
        /// The code is never a command-line option, where the shell history and other processes could see it: a terminal
        /// user types it into a hidden prompt, and a script sends it on standard input.
        /// </summary>
        private static string? ReadCode()
        {
            return UserInterfaceService.IsInteractive
                ? UserInterfaceService.AskSecret("Transfer code")
                : Console.In.ReadLine();
        }

        /// <summary>
        /// Stores each secret under this computer's own key. A secret that already exists with another value is replaced
        /// only when a terminal user agrees.
        /// </summary>
        private static void Store(Dictionary<string, string> imported, string path)
        {
            var existing = SecretsService.GetList() ?? new Dictionary<string, string>();
            var added = new List<string>();
            var replaced = new List<string>();
            var unchanged = new List<string>();
            var kept = new List<string>();
            var failed = new List<string>();

            foreach (var (key, value) in imported.OrderBy(secret => secret.Key, StringComparer.Ordinal))
            {
                var exists = existing.TryGetValue(key, out var currentValue);
                if (exists && currentValue == value)
                {
                    unchanged.Add(key);
                    continue;
                }

                if (exists && !ShouldReplace(key))
                {
                    kept.Add(key);
                    continue;
                }

                // Update reports its own error, such as a key that is already a setting.
                if (SecretsService.Update(key, value) == null)
                {
                    failed.Add(key);
                    continue;
                }

                (exists ? replaced : added).Add(key);
            }

            UserInterfaceService.ShowGreen(
                $"Imported {added.Count + replaced.Count} of {imported.Count} secret(s): {added.Count} added, {replaced.Count} replaced, {unchanged.Count} already up to date.");

            if (kept.Count > 0)
            {
                var reason = UserInterfaceService.IsInteractive
                    ? "you chose to keep the current value"
                    : "scripts cannot replace a secret; delete it first with 'byo configuration secrets delete --key <key>', or import from a terminal";
                UserInterfaceService.ShowWarning($"Not replaced ({reason}): {string.Join(", ", kept)}");
            }

            if (failed.Count > 0)
            {
                UserInterfaceService.ShowWarning($"Not imported: {string.Join(", ", failed)}");
            }

            UserInterfaceService.ShowGrey($"Delete '{path}' once every computer that needs it has imported it.");
        }

        private static bool ShouldReplace(string key)
        {
            return UserInterfaceService.IsInteractive
                && UserInterfaceService.Confirm(
                    $"Secret '[cyan]{Markup.Escape(key)}[/]' already exists with a different value. Replace it?",
                    defaultValue: false);
        }
    }
}
