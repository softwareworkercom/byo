using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("secrets", "Encrypted secrets operations", Level = 2)]
    [Command("set", "Set a secret", Level = 3)]
    [Parameter("key", "The key to update", true, null)]
    [Parameter("value", "The new value", true, null)]
    public class SecretsSetCommand : BaseCommandHandler
    {
        public string? Key { get; set; }
        public string? Value { get; set; }

        public override async Task ExecuteAsync()
        {
            if (string.IsNullOrEmpty(Key) || string.IsNullOrEmpty(Value))
            {
                UserInterfaceService.ShowError("Key and Value are required parameters.");
                return;
            }

            // The current value is not shown or even decrypted: setting a secret must not be a way to read one.
            if (SecretsService.ContainsKey(Key))
            {
                var shouldReplace = UserInterfaceService.Confirm(
                    $"Secret '[cyan]{Markup.Escape(Key)}[/]' already exists. Do you want to replace it?");

                if (!shouldReplace)
                {
                    UserInterfaceService.ShowWarning("Secret update cancelled.");
                    return;
                }
            }

            var result = SecretsService.Update(Key, Value);

            if (result is not null)
            {
                UserInterfaceService.ShowGreen($"Key={Key}, Value={result}");
            }

            await Task.CompletedTask;
        }
    }
}
