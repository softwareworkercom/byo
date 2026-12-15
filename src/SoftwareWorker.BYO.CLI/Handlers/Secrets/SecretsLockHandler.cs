using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    /// <summary>
    /// <c>byo secrets lock</c>: stops BYO's secrets broker, which forgets the sealed key. Anyone may lock; only a
    /// person can unlock again.
    /// </summary>
    [Command("secrets", "Encrypted secrets operations")]
    [Command("lock", "Lock sealed secrets now, before their time is up", Level = 2)]
    internal sealed class SecretsLockHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            if (!SecretSeal.Exists)
            {
                UserInterfaceService.ShowWarning("Secrets are not sealed, so there is nothing to lock. 'byo secrets seal' seals them.");
                return;
            }

            if (SecretBroker.Lock())
            {
                UserInterfaceService.ShowGreen("Secrets are locked. 'byo secrets unlock' unlocks them.");
            }
            else
            {
                UserInterfaceService.ShowInformation("Secrets were already locked.");
            }
        }
    }
}
