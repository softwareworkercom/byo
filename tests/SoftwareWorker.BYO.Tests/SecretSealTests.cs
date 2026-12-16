using SoftwareWorker.BYO.CLI.Handlers.Plugins;
using SoftwareWorker.BYO.SDK.Handlers.Secrets;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.SDK.Vault;
using SoftwareWorker.BYO.Tests.Support;
using System.IO.Pipes;
using System.Security.Cryptography;

namespace SoftwareWorker.BYO.Tests;

/// <summary>
/// Sealed secrets: the key leaves the operating system vault for a file encrypted under a passphrase, and only BYO's
/// secrets broker holds it, while a person has it unlocked. The broker here runs inside the test process, on the same
/// pipe and protocol as the background process the CLI starts.
/// </summary>
public sealed class SecretSealTests : IDisposable
{
    // Creating a 4096-bit key takes a while, so the tests share one.
    private static readonly Lazy<string> Key = new(() => EncryptionService.NormalizeKeyPair(KeyManagementService.CreateEncryptionKey()));

    private const string Passphrase = "correct horse battery staple";
    private const string Secret = "sk_live_a-value-nobody-should-see";

    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);
    private readonly CancellationTokenSource _stopBrokers = new();
    private readonly List<Task> _brokers = [];
    private readonly Action? _originalStart = SecretBroker.StartOverride;
    private readonly Func<PipeStream, string?>? _originalPeerCheck = PipePeer.Override;

    public SecretSealTests()
    {
        KeyManagementService.Save(Key.Value);
        SecretsService.Update("Demo:ApiKey", Secret);

        // In place of launching the CLI as the broker, which would read the real profile.
        SecretBroker.StartOverride = () => _brokers.Add(SecretBroker.ServeAsync(SecretSeal.Load(), _stopBrokers.Token));
    }

    public void Dispose()
    {
        _stopBrokers.Cancel();
        Task.WaitAll(_brokers.ToArray(), TimeSpan.FromSeconds(10));
        SecretBroker.StartOverride = _originalStart;
        PipePeer.Override = _originalPeerCheck;
        AgentContext.MarkerOverride = string.Empty;
        _storage.Dispose();
    }

    [Fact]
    public void Seal_ShouldOpenOnlyWithThePassphrase()
    {
        var seal = SecretSeal.Create(Key.Value, Passphrase);
        seal.Save();
        // Read as the text it holds: JSON writes the + of Base64 as an escape.
        var file = File.ReadAllText(SecretSeal.FilePath).Replace(@"\u002B", "+");

        Assert.Equal(Key.Value, SecretSeal.Load().Open(Passphrase));
        Assert.Equal("The passphrase is not correct.", Assert.Throws<SecretAccessDeniedException>(() => SecretSeal.Load().Open("correct horse battery stapl")).Message);
        Assert.Throws<SecretAccessDeniedException>(() => SecretSeal.Load().Open(string.Empty));

        // The file holds the public half and nothing that helps without the passphrase.
        Assert.Contains(EncryptionService.ExportPublicKey(Key.Value), file);
        Assert.DoesNotContain(Key.Value["pkcs8:".Length..][..64], file);
        Assert.DoesNotContain(Passphrase, file);

        // A seal whose parts were swapped for another's does not open, even with the right passphrase.
        var other = SecretSeal.Create(Key.Value, Passphrase);
        other.PublicKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        other.Save();
        Assert.Throws<SecretAccessDeniedException>(() => SecretSeal.Load().Open(Passphrase));

        Assert.Throws<ArgumentException>(() => SecretSeal.Create(Key.Value, "short"));
        File.WriteAllText(SecretSeal.FilePath, "{}");
        Assert.Throws<InvalidDataException>(SecretSeal.Load);
    }

    [Fact]
    public async Task Sealed_ShouldServeSecretsOnlyWhileAPersonHasThemUnlocked()
    {
        using var console = new ConsoleScope(width: 300);
        Seal();

        // The vault no longer holds the key, and nothing in this process can decrypt.
        Assert.Equal(KeyManagementService.SealedMarker, VaultProvider.Instance.GetSecret(KeyManagementService.SecretKeyName));
        Assert.Throws<CryptographicException>(() => KeyManagementService.Get());
        Assert.Equal(SecretBroker.LockedMessage, Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Get("Demo:ApiKey")).Message);
        Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Update("Demo:New", "value"));
        Assert.Equal(["Demo:ApiKey"], SecretsService.GetKeys());
        Assert.Null(SecretBroker.GetStatus());

        var expires = SecretBroker.Start(Key.Value, TimeSpan.FromMinutes(5));

        Assert.InRange(expires, DateTime.UtcNow.AddMinutes(4), DateTime.UtcNow.AddMinutes(6));
        Assert.True(SecretBroker.GetStatus()!.Unlocked);
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));
        Assert.NotNull(SecretsService.Update("Demo:New", "stored while sealed"));
        Assert.Equal("stored while sealed", SecretsService.Get("Demo:New"));
        Assert.Equal(2, SecretsService.GetList()!.Count);

        // The broker checks approvals but never signs one: only a person who opens the seal can.
        TestSecretsApprove("echo {{Demo:ApiKey}}");
        Assert.Equal($"echo {Secret}", TokenService.ResolveTokens("echo {{Demo:ApiKey}}"));
        Assert.Null(BrokerKeyring.Instance.SignApproval("anything"));
        Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens("echo {{Demo:ApiKey}} > leak.txt"));

        Assert.True(SecretBroker.Lock());
        await Task.WhenAll(_brokers).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Get("Demo:ApiKey"));
        Assert.False(SecretBroker.Lock());
        Assert.DoesNotContain(Secret, console.Output);
    }

    [Fact]
    public async Task Broker_ShouldLockItselfWhenItsTimeIsUp()
    {
        Seal();
        SecretBroker.Start(Key.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));

        await Task.WhenAll(_brokers).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Get("Demo:ApiKey"));
    }

    [Fact]
    public void Broker_ShouldTakeOnlyTheSealsOwnKey_AndAnswerOnlyByoItself()
    {
        Seal();
        Assert.Contains("not the key of this seal",
            Assert.Throws<InvalidOperationException>(() => SecretBroker.Start(EncryptionService.NormalizeKeyPair(KeyManagementService.CreateEncryptionKey()), TimeSpan.FromMinutes(5))).Message);
        Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Get("Demo:ApiKey"));

        SecretBroker.Start(Key.Value, TimeSpan.FromMinutes(5));
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));

        // Another program running as the same user connects to the pipe: the broker tells it nothing.
        PipePeer.Override = pipe => pipe is NamedPipeServerStream ? "process 4242 runs 'another-program', not 'byo'" : null;
        var stranger = Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Get("Demo:ApiKey"));
        Assert.Contains("answers only the byo program", stranger.Message);
        Assert.DoesNotContain(Secret, stranger.Message);

        // Another program poses as the broker: byo sends it nothing, not even what it wanted decrypted.
        PipePeer.Override = pipe => pipe is NamedPipeClientStream ? "process 4242 runs 'another-program', not 'byo'" : null;
        Assert.Contains("Nothing was sent to it", Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Get("Demo:ApiKey")).Message);

        PipePeer.Override = _ => null;
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));
    }

    [Fact]
    public void Broker_ShouldKeepServing_AfterClientsDropTheirConnections()
    {
        Seal();
        SecretBroker.Start(Key.Value, TimeSpan.FromMinutes(5));
        var pipeName = SecretBroker.GetPipeName(SecretSeal.Load());

        // A client that leaves without a word, or part way through a message, must not stop the broker for the next.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            client.Connect(5000);
            if (attempt % 2 == 1)
            {
                client.Write("{\"op\":"u8);
                client.Flush();
            }
        }

        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));
        Assert.True(SecretBroker.GetStatus()!.Unlocked);
    }

    [Fact]
    public async Task Commands_ShouldSealUnlockShowApproveLockAndUnsealWithThePassphrase()
    {
        // A script sends the passphrase on standard input; a terminal user is asked for it.
        using (var console = new ConsoleScope(standardInput: Passphrase + Environment.NewLine, width: 300))
        {
            await new SecretsSealHandler().ExecuteAsync();
            Assert.Contains("Secrets are sealed.", console.Output);
            Assert.Contains("The passphrase cannot be recovered.", console.Output);
            Assert.Contains("Secrets are unlocked until", console.Output);
        }

        Assert.True(SecretSeal.Exists);
        Assert.Equal(KeyManagementService.SealedMarker, VaultProvider.Instance.GetSecret(KeyManagementService.SecretKeyName));
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));

        using (var console = new ConsoleScope(width: 300))
        {
            await new SecretsStatusHandler().ExecuteAsync();
            Assert.Contains("Sealed, and unlocked until", console.Output);
            await new SecretsLockHandler().ExecuteAsync();
            Assert.Contains("Secrets are locked.", console.Output);
            await new SecretsStatusHandler().ExecuteAsync();
            Assert.Contains("Sealed, and locked.", console.Output);
        }

        Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Get("Demo:ApiKey"));

        // Showing a secret needs the passphrase every time, and works while secrets are locked.
        using (var console = new ConsoleScope(interactive: true, width: 300))
        {
            console.Input.PushTextWithEnter("not the passphrase");
            console.Input.PushTextWithEnter(Passphrase);
            await new SecretsShowHandler { Key = "Demo:ApiKey" }.ExecuteAsync();
            Assert.Contains("Passphrase to show the secret 'Demo:ApiKey'", console.Output);
            Assert.Contains("The passphrase is not correct. Try again.", console.Output);
            Assert.Contains(Secret, console.Output);
            Assert.DoesNotContain(Passphrase, console.Output);
        }

        using (new ConsoleScope(standardInput: "not the passphrase" + Environment.NewLine, width: 300))
        {
            await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsShowHandler { Key = "Demo:ApiKey" }.ExecuteAsync());
        }

        using (new ConsoleScope(standardInput: string.Empty, width: 300))
        {
            Assert.Contains("needs their passphrase",
                (await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsUnlockHandler().ExecuteAsync())).Message);
        }

        // An approval is signed by the person who gives the passphrase, and is checked once secrets are unlocked.
        CommandService.Create("Call API", "curl {{Demo:ApiKey}}");
        using (var console = new ConsoleScope(standardInput: Passphrase + Environment.NewLine, width: 300))
        {
            await new SecretsApproveHandler().ExecuteAsync();
            Assert.Contains("Approved 1 use(s) of secrets.", console.Output);
        }

        using (var console = new ConsoleScope(standardInput: Passphrase + Environment.NewLine, width: 300))
        {
            await new SecretsUnlockHandler { Hours = "0.5" }.ExecuteAsync();
            Assert.Contains("Secrets are unlocked until", console.Output);
        }

        using (new ConsoleScope(width: 300))
        {
            Assert.Equal($"curl {Secret}", TokenService.ResolveTokens("curl {{Demo:ApiKey}}"));
        }

        using (var console = new ConsoleScope(standardInput: Passphrase + Environment.NewLine, width: 300))
        {
            await new SecretsUnsealHandler().ExecuteAsync();
            Assert.Contains("Secrets are no longer sealed.", console.Output);
        }

        Assert.False(SecretSeal.Exists);
        Assert.Null(SecretBroker.GetStatus());
        Assert.Equal(Key.Value, KeyManagementService.Get());
        using (new ConsoleScope(width: 300))
        {
            Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));
            // The approval was signed with the same key, so it outlives the seal.
            Assert.Equal($"curl {Secret}", TokenService.ResolveTokens("curl {{Demo:ApiKey}}"));
        }
    }

    [Fact]
    public async Task Commands_ShouldRefuseAnAgent_WhateverItTypes()
    {
        Seal();
        AgentContext.MarkerOverride = AgentContext.Variable;

        // Even with the passphrase: knowing it is what shows a person is asking, and an agent must never be given it.
        using (new ConsoleScope(standardInput: Passphrase + Environment.NewLine, width: 300))
        {
            Assert.Contains("Only a person can unlock secrets",
                (await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsUnlockHandler().ExecuteAsync())).Message);
            await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsUnsealHandler().ExecuteAsync());
            await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsShowHandler { Key = "Demo:ApiKey" }.ExecuteAsync());
            Assert.Contains("only a person can install the plugin 'BYO.Plugin.Example'",
                (await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new PluginInstallHandler { Package = "BYO.Plugin.Example" }.ExecuteAsync())).Message);
        }

        Assert.True(SecretSeal.Exists);
        Assert.Null(SecretBroker.GetStatus());
    }

    [Fact]
    public async Task Seal_ShouldRefuseAnAgentAndAWeakPassphrase_AndChangeNothing()
    {
        using (var console = new ConsoleScope(standardInput: "short" + Environment.NewLine, width: 300))
        {
            var handler = new SecretsSealHandler();
            await handler.ExecuteAsync();
            Assert.Contains("The passphrase must be at least 8 characters.", console.Output);
            Assert.Equal(1, handler.ExitCode);
        }

        using (var console = new ConsoleScope(interactive: true, width: 300))
        {
            console.Input.PushTextWithEnter(Passphrase);
            console.Input.PushTextWithEnter(Passphrase + " mistyped");
            await new SecretsSealHandler().ExecuteAsync();
            Assert.Contains("The two passphrases are not the same.", console.Output);
        }

        AgentContext.MarkerOverride = AgentContext.Variable;
        using (new ConsoleScope(standardInput: Passphrase + Environment.NewLine, width: 300))
        {
            await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsSealHandler().ExecuteAsync());
        }

        AgentContext.MarkerOverride = string.Empty;
        Assert.False(SecretSeal.Exists);
        Assert.Equal(Key.Value, KeyManagementService.Get());
        using (var console = new ConsoleScope(width: 300))
        {
            await new SecretsStatusHandler().ExecuteAsync();
            Assert.Contains("Not sealed.", console.Output);
            await new SecretsUnlockHandler().ExecuteAsync();
            Assert.Contains("Secrets are not sealed, so there is nothing to unlock.", console.Output);
        }
    }

    [Fact]
    public async Task Reencrypt_ShouldRefuseWhileSealed()
    {
        Seal();
        using var console = new ConsoleScope(width: 300);
        var handler = new SecretsReencryptCommand();

        await handler.ExecuteAsync();

        Assert.Contains("Secrets are sealed, so their key cannot be replaced here.", console.Output);
        Assert.Equal(1, handler.ExitCode);
    }

    [Fact]
    public void Vault_ShouldReportAMissingSealFile_InsteadOfMakingANewKey()
    {
        Seal();
        SecretSeal.Delete();

        var missing = Assert.Throws<CryptographicException>(() => KeyManagementService.Get());

        Assert.Contains("the seal file", missing.Message);
        Assert.Contains("Restore it from a backup", missing.Message);
        Assert.Equal(KeyManagementService.SealedMarker, VaultProvider.Instance.GetSecret(KeyManagementService.SecretKeyName));
    }

    /// <summary>What <c>byo configuration secrets seal</c> does to storage, without unlocking afterwards.</summary>
    private static void Seal()
    {
        SecretSeal.Create(Key.Value, Passphrase).Save();
        KeyManagementService.RemoveForSeal();
    }

    /// <summary>An approval signed by a person who opened the seal.</summary>
    private static void TestSecretsApprove(string text) =>
        SecretApprovals.Add(text, "Approved by a test", SecretApprovals.FindSecrets(text), new PrivateKeyKeyring(SecretSeal.Load().Open(Passphrase)));
}
