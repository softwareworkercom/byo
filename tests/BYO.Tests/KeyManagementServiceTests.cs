using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.SDK.Vault;
using SoftwareWorker.BYO.Tests.Support;
using System.Security.Cryptography;

namespace SoftwareWorker.BYO.Tests;

/// <summary>
/// The encryption key lives only in the operating system vault: a vault that fails is an error, never a reason to
/// write the key to a file.
/// </summary>
public sealed class KeyManagementServiceTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);
    private readonly InMemoryVault _vault = new();

    public KeyManagementServiceTests()
    {
        VaultProvider.Use(_vault);
    }

    public void Dispose()
    {
        VaultProvider.Use(TestEnvironment.Vault);
        _storage.Dispose();
    }

    [Fact]
    public void Get_ShouldCreateTheKeyInTheVault_AndWriteNoKeyFile()
    {
        var key = KeyManagementService.Get();

        Assert.StartsWith("pkcs8:", key);
        Assert.Equal(key, _vault.Secrets[KeyManagementService.SecretKeyName]);
        Assert.Equal(key, KeyManagementService.Get());
        AssertNoKeyFile();
    }

    [Fact]
    public void Get_ShouldThrow_WhenTheVaultCannotBeRead()
    {
        _vault.ReadFailure = new InvalidOperationException("The keyring is locked.");

        var exception = Assert.Throws<CryptographicException>(() => KeyManagementService.Get());

        Assert.Contains($"Could not read the BYO encryption key '{KeyManagementService.SecretKeyName}'", exception.Message);
        Assert.Contains("The keyring is locked.", exception.Message);
        Assert.Same(_vault.ReadFailure, exception.InnerException);
        Assert.Empty(_vault.Secrets);
        AssertNoKeyFile();
    }

    [Fact]
    public void Get_ShouldThrow_WhenTheVaultCannotStoreANewKey()
    {
        _vault.WriteFailure = new InvalidOperationException("The keyring is read-only.");

        var exception = Assert.Throws<CryptographicException>(() => KeyManagementService.Get());

        Assert.Contains($"Could not store the BYO encryption key '{KeyManagementService.SecretKeyName}'", exception.Message);
        Assert.Contains("The keyring is read-only.", exception.Message);
        AssertNoKeyFile();
    }

    [Fact]
    public void Save_ShouldThrow_WhenTheVaultCannotStoreTheKey()
    {
        _vault.WriteFailure = new InvalidOperationException("The keyring is read-only.");

        var exception = Assert.Throws<CryptographicException>(() => KeyManagementService.Save(NewKey()));

        Assert.Contains("Could not store the BYO encryption key", exception.Message);
        Assert.Same(_vault.WriteFailure, exception.InnerException);
        AssertNoKeyFile();
    }

    [Fact]
    public void Initialize_ShouldThrow_WhenTheVaultCannotStoreTheKey()
    {
        _vault.WriteFailure = new InvalidOperationException("The keyring is read-only.");

        Assert.Throws<CryptographicException>(() => KeyManagementService.Initialize());

        AssertNoKeyFile();
    }

    [Fact]
    public void Secrets_ShouldFail_AndStoreNothing_WhenTheVaultFails()
    {
        _vault.ReadFailure = new InvalidOperationException("The keyring is locked.");

        Assert.Throws<CryptographicException>(() => SecretsService.Update("Demo:ApiKey", "value"));

        Assert.False(File.Exists(_storage.SecretsFilePath));
        AssertNoKeyFile();
    }

    [Fact]
    public void Get_ShouldIgnoreAKeyFile_AndReadOnlyTheVault()
    {
        var keyFile = Path.Combine(_storage.Root, $"{KeyManagementService.SecretKeyName}.key");
        var fileKey = NewKey();
        File.WriteAllText(keyFile, fileKey);

        var key = KeyManagementService.Get();

        Assert.NotEqual(fileKey, key);
        Assert.Equal(key, _vault.Secrets[KeyManagementService.SecretKeyName]);
        Assert.Equal(fileKey, File.ReadAllText(keyFile));
    }

    private void AssertNoKeyFile()
    {
        Assert.Empty(Directory.GetFiles(_storage.Root, "*.key", SearchOption.AllDirectories));
    }

    /// <summary>A stand-in for a stored key: these tests move keys around and never encrypt with them.</summary>
    private static string NewKey() => "pkcs8:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
}
