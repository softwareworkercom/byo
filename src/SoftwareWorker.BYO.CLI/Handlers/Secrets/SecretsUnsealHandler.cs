using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    /// <summary>
    /// <c>byo configuration secrets unseal</c>: with the passphrase, puts the key back into the operating system vault and removes
    /// the seal. Secrets then work without unlocking again, and are once more readable by any program running as the
    /// user.
    /// </summary>
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("secrets", "Encrypted secrets operations", Level = 2)]
    [Command("unseal", "Remove the passphrase and put the secrets' key back in the operating system's credentials store", Level = 3)]
    internal sealed class SecretsUnsealHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            if (!SecretSeal.Exists)
            {
                UserInterfaceService.ShowWarning("Secrets are not sealed.");
                return;
            }

            var keyring = SecretAccessPolicy.OpenSeal("unseal secrets");

            // The vault takes the key back before the seal goes, so a failure leaves the secrets sealed, not lost.
            KeyManagementService.Save(keyring.KeyPair);
            SecretBroker.Lock();
            SecretSeal.Delete();
            UserInterfaceService.ShowGreen("Secrets are no longer sealed. Their key is back in the operating system's credentials store.");
            UserInterfaceService.ShowWarning("Any program that runs as you, an AI agent included, can read that store. 'byo configuration secrets seal' seals them again.");
        }
    }
}
