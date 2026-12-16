using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    /// <summary>
    /// <c>byo configuration secrets seal</c>: moves the key that decrypts secrets out of the operating system vault, where any
    /// program running as the user can read it, into a seal file encrypted under a passphrase. From then on secrets
    /// work only while a person has unlocked them, and nothing an AI agent can run gives it the key.
    /// </summary>
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("secrets", "Encrypted secrets operations", Level = 2)]
    [Command("seal", "Put the secrets' key behind a passphrase, out of reach of other programs and AI agents", Level = 3)]
    internal sealed class SecretsSealHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            if (SecretSeal.Exists)
            {
                UserInterfaceService.ShowWarning("Secrets are already sealed. 'byo configuration secrets status' shows whether they are unlocked.");
                return;
            }

            SecretAccessPolicy.DenyAgents("Only a person can seal secrets.");
            var passphrase = ReadNewPassphrase();
            if (passphrase == null)
            {
                ExitCode = 1;
                return;
            }

            // Reading the key creates one when there is none yet, so a new profile can be sealed before its first secret.
            var keyPair = EncryptionService.NormalizeKeyPair(KeyManagementService.Get());
            var seal = SecretSeal.Create(keyPair, passphrase);
            seal.Save();
            try
            {
                // The vault gives up the key only once the seal is known to open with the passphrase.
                if (SecretSeal.Load().Open(passphrase) != keyPair)
                {
                    throw new InvalidOperationException("The seal did not return the key it was given.");
                }

                KeyManagementService.RemoveForSeal();
            }
            catch
            {
                SecretSeal.Delete();
                UserInterfaceService.ShowError("Secrets were not sealed, and nothing has changed.");
                throw;
            }

            UserInterfaceService.ShowGreen($"Secrets are sealed. Their key is now in '{SecretSeal.FilePath}', encrypted under your passphrase, and no longer in the operating system's credentials store.");
            UserInterfaceService.ShowWarning("The passphrase cannot be recovered. Without it the secrets are lost, so keep it in a password manager.");
            try
            {
                SecretsUnlockHandler.Unlock(keyPair, SecretBroker.DefaultLifetime);
            }
            catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or IOException or System.ComponentModel.Win32Exception)
            {
                UserInterfaceService.ShowWarning($"They could not be unlocked right now: {exception.Message} Run 'byo configuration secrets unlock' to use them.");
            }
        }

        /// <summary>A terminal user types the passphrase twice; a script sends it on standard input.</summary>
        private static string? ReadNewPassphrase()
        {
            string? passphrase;
            if (UserInterfaceService.IsInteractive)
            {
                UserInterfaceService.ShowInformation(
                    $"Choose a passphrase of at least {SecretSeal.MinimumPassphraseLength} characters. You will type it to unlock secrets, about once a day, and to show or approve the use of one.");
                passphrase = UserInterfaceService.AskSecret("New passphrase");
                if (passphrase.Length >= SecretSeal.MinimumPassphraseLength
                    && UserInterfaceService.AskSecret("Type it again") != passphrase)
                {
                    UserInterfaceService.ShowError("The two passphrases are not the same. Nothing was sealed.");
                    return null;
                }
            }
            else
            {
                passphrase = Console.In.ReadLine();
            }

            if (passphrase == null || passphrase.Length < SecretSeal.MinimumPassphraseLength)
            {
                UserInterfaceService.ShowError(
                    $"The passphrase must be at least {SecretSeal.MinimumPassphraseLength} characters. Nothing was sealed. A script sends the passphrase on standard input.");
                return null;
            }

            return passphrase;
        }
    }
}
