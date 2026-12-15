using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;
using System.Globalization;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    /// <summary>
    /// <c>byo secrets unlock</c>: a person gives the passphrase, and BYO's secrets broker holds the sealed key for some
    /// hours, so commands, plugins and agents can use secrets without anyone being asked again.
    /// </summary>
    [Command("secrets", "Encrypted secrets operations")]
    [Command("unlock", "Unlock sealed secrets for this session with the passphrase", Level = 2)]
    [Parameter("hours", "Hours to stay unlocked (default 8, at most 24)", false, null)]
    internal sealed class SecretsUnlockHandler : BaseCommandHandler
    {
        public string? Hours { get; set; }

        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            if (!SecretSeal.Exists)
            {
                UserInterfaceService.ShowWarning("Secrets are not sealed, so there is nothing to unlock. 'byo secrets seal' seals them.");
                return;
            }

            var lifetime = SecretBroker.DefaultLifetime;
            if (!string.IsNullOrWhiteSpace(Hours))
            {
                if (!double.TryParse(Hours, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var hours)
                    || hours <= 0 || hours > SecretBroker.MaximumLifetime.TotalHours)
                {
                    UserInterfaceService.ShowError($"--hours is a number of hours above 0, at most {SecretBroker.MaximumLifetime.TotalHours:0}.");
                    ExitCode = 1;
                    return;
                }

                lifetime = TimeSpan.FromHours(hours);
            }

            var keyring = SecretAccessPolicy.OpenSeal("unlock secrets");
            Unlock(keyring.KeyPair, lifetime);
        }

        /// <summary>Starts the broker with the key a person just opened, and says until when secrets stay unlocked.</summary>
        internal static void Unlock(string keyPair, TimeSpan lifetime)
        {
            var expires = SecretBroker.Start(keyPair, lifetime);
            UserInterfaceService.ShowGreen(
                $"Secrets are unlocked until {expires.ToLocalTime():yyyy-MM-dd HH:mm}, or until you sign out. 'byo secrets lock' locks them sooner.");
        }
    }
}
