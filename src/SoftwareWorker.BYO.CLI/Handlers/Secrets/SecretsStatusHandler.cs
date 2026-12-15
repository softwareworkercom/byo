using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    /// <summary>
    /// <c>byo secrets status</c>: how secrets are protected right now, and what that does and does not stop. It shows
    /// no secret, so anyone may run it.
    /// </summary>
    [Command("secrets", "Encrypted secrets operations")]
    [Command("status", "Show how secrets are protected: sealed or not, locked or unlocked", Level = 2)]
    internal sealed class SecretsStatusHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            UserInterfaceService.WriteLine($"Secrets stored: {SecretsService.GetKeys().Count}");
            UserInterfaceService.WriteLine($"Approved uses of secrets: {SecretApprovals.GetList().Count}");

            if (!SecretSeal.Exists)
            {
                UserInterfaceService.ShowWarning("Not sealed.");
                UserInterfaceService.WriteLine(
                    "The key that decrypts secrets is in the operating system's credentials store. BYO shows a secret's value only to a person at a terminal, "
                    + "and puts secrets only into approved commands. A program that runs as you, an AI agent included, can still read the key from that store without BYO. "
                    + "'byo secrets seal' puts the key behind a passphrase instead.");
            }
            else
            {
                var broker = SecretBroker.GetStatus();
                if (broker?.Unlocked == true)
                {
                    UserInterfaceService.ShowGreen($"Sealed, and unlocked until {broker.ExpiresUtc?.ToLocalTime():yyyy-MM-dd HH:mm}.");
                    UserInterfaceService.WriteLine(
                        "Commands, plugins and agents can use secrets. Only a person with the passphrase can see one or approve a new use of one. 'byo secrets lock' locks them now.");
                    if (!broker.CallerVerified)
                    {
                        UserInterfaceService.ShowWarning(
                            "This byo runs under the shared 'dotnet' program, so the broker cannot tell it from other .NET programs. The installed byo does not have this weakness.");
                    }
                }
                else
                {
                    UserInterfaceService.ShowWarning("Sealed, and locked.");
                    UserInterfaceService.WriteLine("Nothing can use a secret until a person runs 'byo secrets unlock' in a terminal.");
                }
            }

            if (AgentContext.Marker is { } marker)
            {
                UserInterfaceService.ShowInformation(
                    $"An AI agent started this byo ({marker} is set), so it will not show secret values, approve their use, or unlock them.");
            }
        }
    }
}
