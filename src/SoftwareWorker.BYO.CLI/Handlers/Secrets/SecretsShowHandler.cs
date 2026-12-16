using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    /// <summary>
    /// <c>byo configuration secrets show</c>: the one command that prints a secret's value. It is for a person: it asks for a
    /// confirmation in a terminal, or for the passphrase when secrets are sealed, and it refuses an AI agent.
    /// </summary>
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("secrets", "Encrypted secrets operations", Level = 2)]
    [Command("show", "Show one secret's value to a person", Level = 3)]
    [Parameter("key", "The key of the secret to show", true, null)]
    internal sealed class SecretsShowHandler : BaseCommandHandler
    {
        public string? Key { get; set; }

        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            var key = Key;
            if (string.IsNullOrWhiteSpace(key))
            {
                var keys = SecretsService.GetKeys();
                if (keys.Count == 0)
                {
                    UserInterfaceService.ShowWarning("No secrets found. Use 'byo configuration secrets set --key <key> --value <value>' to add one.");
                    return;
                }

                // Only a terminal user reaches here: a script without --key was already told it is required.
                key = UserInterfaceService.SelectSingleItem("secret", keys.OrderBy(name => name).ToList());
            }

            if (!SecretsService.ContainsKey(key))
            {
                UserInterfaceService.ShowError($"Error: Key '{key}' was not found in Secrets.");
                ExitCode = 1;
                return;
            }

            var keyring = SecretAccessPolicy.ForReveal($"show the secret '{key}'");
            var value = SecretsService.Decrypt([key], keyring, register: false)[key];
            UserInterfaceService.WriteSecret(value);
        }
    }
}
