using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    [Command("secrets", "Encrypted secrets operations")]
    [Command("set", "Set a secret", Level = 2)]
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

            var secrets = SecretsService.GetList() ?? new Dictionary<string, string>();
            if (secrets.TryGetValue(Key, out var currentValue))
            {
                var shouldReplace = UserInterfaceService.Confirm(
                    $"Secret '[cyan]{Markup.Escape(Key)}[/]' already exists with current value '[grey]{Markup.Escape(currentValue)}[/]'. Do you want to replace it?");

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
        }
    }
}
