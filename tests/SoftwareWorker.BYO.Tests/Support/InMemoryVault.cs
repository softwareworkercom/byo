using SoftwareWorker.BYO.SDK.Vault;

namespace SoftwareWorker.BYO.Tests.Support;

/// <summary>
/// A vault that lives in memory, so tests do not need the operating system's credential store: a CI runner has no
/// keyring, and the Windows Credential Manager is unreachable from some sessions. It can also fail on demand, the way
/// an unreachable credential store does.
/// </summary>
internal sealed class InMemoryVault : IVault
{
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

    /// <summary>When set, every read throws it.</summary>
    public Exception? ReadFailure { get; set; }

    /// <summary>When set, every write throws it.</summary>
    public Exception? WriteFailure { get; set; }

    public IReadOnlyDictionary<string, string> Secrets => _secrets;

    public void SetSecret(string key, string secret)
    {
        if (WriteFailure != null)
        {
            throw WriteFailure;
        }

        _secrets[key] = secret;
    }

    public string? GetSecret(string key)
    {
        if (ReadFailure != null)
        {
            throw ReadFailure;
        }

        return _secrets.GetValueOrDefault(key);
    }

    public void DeleteSecret(string key) => _secrets.Remove(key);
}
