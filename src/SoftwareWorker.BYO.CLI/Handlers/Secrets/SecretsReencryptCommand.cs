using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("secrets", "Encrypted secrets operations", Level = 2)]
    [Command("reencrypt", "Re-encrypt all secrets with a new key", Level = 3)]
    public class SecretsReencryptCommand : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            if (SecretSeal.Exists)
            {
                // The new key would go to the operating system vault, beside a seal that holds the old one.
                UserInterfaceService.ShowError(
                    "Secrets are sealed, so their key cannot be replaced here. Run 'byo configuration secrets unseal', then 'byo configuration secrets reencrypt', then 'byo configuration secrets seal'.");
                ExitCode = 1;
                return;
            }

            //decrypt vault entries
            var decryptedItems = new Dictionary<string, string>();
            var currentSecrets = SecretsService.GetList();
            if (currentSecrets is not null)
            {
                foreach (var item in currentSecrets)
                {
                    // GetList already returns decrypted values, so use item.Value directly
                    decryptedItems.Add(item.Key, item.Value);
                }
            }

            //Generate new encryption key
            var newRSAKeyPair = KeyManagementService.CreateEncryptionKey();

            // Update RSA key FIRST so it's available for the new encryptions
            KeyManagementService.Save(newRSAKeyPair);

            // Re-encrypt vault entries directly to avoid double encryption
            var secrets = StorageService.LoadDictionary(SecretsService.SecretsFilePath);
            foreach (var item in decryptedItems)
            {
                // Encrypt with the new key (now stored) and update secrets directly
                var newEncryptedValue = EncryptionService.EncryptVaultEntry(item.Value);
                secrets[item.Key] = newEncryptedValue;
            }
            StorageService.SaveDictionary(SecretsService.SecretsFilePath, secrets);

            UserInterfaceService.ShowGreen("Secrets re-encrypted with new key.");

            // Approvals are signed with the key that was just replaced, so none of them is valid any more.
            if (SecretApprovals.GetList().Count > 0)
            {
                File.Delete(SecretApprovals.FilePath);
                UserInterfaceService.ShowWarning(
                    "The commands, pipelines, settings and MCP servers that use secrets were approved under the old key. Approve them again with 'byo configuration secrets approve'.");
            }

            await Task.CompletedTask;
        }
    }
}
