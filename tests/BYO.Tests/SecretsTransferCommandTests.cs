using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.SDK.Handlers.Secrets;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Text.RegularExpressions;

namespace SoftwareWorker.BYO.Tests;

/// <summary>
/// 'byo configuration secrets export' and 'byo configuration secrets import' move secrets from one computer to another in a file that only the
/// one-time transfer code opens.
/// </summary>
public sealed class SecretsTransferCommandTests : IDisposable
{
    // Creating a 4096-bit key takes a while, so the tests share two: this computer's and the other one's.
    private static readonly Lazy<string> ThisComputersKey = new(KeyManagementService.CreateEncryptionKey);
    private static readonly Lazy<string> OtherComputersKey = new(KeyManagementService.CreateEncryptionKey);

    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);
    private readonly string _transferFile;

    public SecretsTransferCommandTests()
    {
        KeyManagementService.Save(ThisComputersKey.Value);
        _transferFile = Path.Combine(_storage.Root, "transfer", "team.byosecrets");
    }

    public void Dispose()
    {
        _storage.Dispose();
    }

    [Fact]
    public void Commands_ShouldBePartOfTheSecretsGroup_AndNeverTakeTheCodeAsAnOption()
    {
        var secrets = CommandsRouter.BuildRootCommand().Subcommands.Single(command => command.Name == "configuration")
            .Subcommands.Single(command => command.Name == "secrets");

        Assert.Equal(["approve", "delete", "export", "import", "list", "lock", "reencrypt", "seal", "set", "show", "status", "unlock", "unseal"],
            secrets.Subcommands.Select(command => command.Name));

        var export = secrets.Subcommands.Single(command => command.Name == "export");
        var import = secrets.Subcommands.Single(command => command.Name == "import");
        Assert.Equal(["--async", "--expires", "--file", "--keys", "--schedule"], export.Options.Select(option => option.Name).Order());
        Assert.Equal(["--async", "--file", "--schedule"], import.Options.Select(option => option.Name).Order());
    }

    [Fact]
    public async Task ExportThenImport_ShouldMoveTheChosenSecretsToAnotherComputer()
    {
        SecretsService.Update("Atlassian:User", "leo@example.com");
        SecretsService.Update("Atlassian:Key", "s3cr3t");
        SecretsService.Update("Database:Password", "not shared");

        var code = await ExportAsync("Atlassian:");
        var file = File.ReadAllText(_transferFile);
        Assert.DoesNotContain("Atlassian", file);
        Assert.DoesNotContain("s3cr3t", file);

        BecomeAnotherComputer();
        using var console = new ConsoleScope(standardInput: code + Environment.NewLine, width: 500);

        await new SecretsImportCommand { File = _transferFile }.ExecuteAsync();

        Assert.Contains("Imported 2 of 2 secret(s): 2 added, 0 replaced, 0 already up to date.", console.Output);
        Assert.Equal(
            new Dictionary<string, string> { ["Atlassian:Key"] = "s3cr3t", ["Atlassian:User"] = "leo@example.com" },
            SecretsService.GetList());
    }

    [Fact]
    public async Task Export_ShouldListTheKeysButNotTheValues_AndShowTheCodeOnce()
    {
        SecretsService.Update("Demo:ApiKey", "sk_live_value");
        using var console = new ConsoleScope(interactive: true, width: 500);
        console.Input.PushTextWithEnter("y");   // a person agrees to the export

        await new SecretsExportCommand { Keys = "*", File = _transferFile, Expires = "48" }.ExecuteAsync();

        Assert.Contains("Exported 1 secret(s) to", console.Output);
        Assert.Contains("Demo:ApiKey", console.Output);
        Assert.DoesNotContain("sk_live_value", console.Output);
        Assert.Single(Regex.Matches(console.Output, "Transfer code: "));
        Assert.Contains("The code is shown only now.", console.Output);
        Assert.Contains($"before {DateTime.Now.AddHours(48):yyyy-MM-dd}", console.Output);
    }

    [Fact]
    public async Task Export_ShouldLetATerminalUserPickTheSecrets_AndNeverExportMoreThanWasPicked()
    {
        SecretsService.Update("A:First", "1");
        SecretsService.Update("B:Second", "2");
        using var console = new ConsoleScope(interactive: true, width: 500);
        console.PushKeys(ConsoleKey.Spacebar, ConsoleKey.Enter);
        console.Input.PushTextWithEnter("y");   // a person agrees to the export

        await new SecretsExportCommand { File = _transferFile }.ExecuteAsync();

        Assert.Contains("Exported 1 secret(s) to", console.Output);
        var code = Regex.Match(console.Output, "Transfer code: (?<code>[0-9A-Z-]+)").Groups["code"].Value;
        Assert.Equal(["A:First"], SecretsTransferService.Import(File.ReadAllText(_transferFile), code).Keys.ToArray());
    }

    [Theory]
    [InlineData("Missing:", "24", "No secret matches --keys 'Missing:'.")]
    [InlineData("", "24", "Say which secrets to export with --keys")]
    [InlineData("*", "0", "--expires is a whole number of hours from 1 to 720.")]
    [InlineData("*", "721", "--expires is a whole number of hours from 1 to 720.")]
    [InlineData("*", "soon", "--expires is a whole number of hours from 1 to 720.")]
    public async Task Export_ShouldRefuse_WhenTheRequestIsNotValid(string keys, string expires, string expectedError)
    {
        SecretsService.Update("Demo:ApiKey", "value");
        using var console = new ConsoleScope(width: 500);

        await new SecretsExportCommand { Keys = keys, File = _transferFile, Expires = expires }.ExecuteAsync();

        Assert.Contains(expectedError, console.Output);
        Assert.False(File.Exists(_transferFile));
    }

    [Fact]
    public async Task Export_ShouldWarn_WhenThereAreNoSecrets()
    {
        using var console = new ConsoleScope(width: 500);

        await new SecretsExportCommand { Keys = "*", File = _transferFile }.ExecuteAsync();

        Assert.Contains("No secrets found.", console.Output);
        Assert.False(File.Exists(_transferFile));
    }

    [Fact]
    public async Task Export_ShouldNotReplaceAnExistingFile_FromAScript()
    {
        SecretsService.Update("Demo:ApiKey", "value");
        Directory.CreateDirectory(Path.GetDirectoryName(_transferFile)!);
        File.WriteAllText(_transferFile, "keep me");
        using var console = new ConsoleScope(width: 500);

        await new SecretsExportCommand { Keys = "*", File = _transferFile }.ExecuteAsync();

        Assert.Contains("already exists. Scripts cannot replace it", console.Output);
        Assert.Equal("keep me", File.ReadAllText(_transferFile));
    }

    [Fact]
    public async Task Import_ShouldAskATerminalUserForTheCode_AndBeforeReplacingASecret()
    {
        SecretsService.Update("Shared:Token", "new value");
        SecretsService.Update("Shared:Same", "same value");
        SecretsService.Update("Shared:Declined", "new value");
        var code = await ExportAsync("Shared:");

        BecomeAnotherComputer();
        SecretsService.Update("Shared:Token", "old value");
        SecretsService.Update("Shared:Same", "same value");
        SecretsService.Update("Shared:Declined", "old value");

        using var console = new ConsoleScope(interactive: true, width: 500);
        var typedCode = code.ToLowerInvariant().Replace('-', ' ');
        console.Input.PushTextWithEnter(typedCode);
        console.Input.PushTextWithEnter("n");   // Shared:Declined
        console.Input.PushTextWithEnter("y");   // Shared:Token

        await new SecretsImportCommand { File = _transferFile }.ExecuteAsync();

        Assert.DoesNotContain(typedCode[..11], console.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Imported 1 of 3 secret(s): 0 added, 1 replaced, 1 already up to date.", console.Output);
        Assert.Contains("Not replaced (you chose to keep the current value): Shared:Declined", console.Output);
        Assert.Equal("new value", SecretsService.Get("Shared:Token"));
        Assert.Equal("old value", SecretsService.Get("Shared:Declined"));
    }

    [Fact]
    public async Task Import_ShouldKeepExistingSecrets_WhenRunFromAScript()
    {
        SecretsService.Update("Shared:Token", "new value");
        SecretsService.Update("Shared:Added", "added value");
        var code = await ExportAsync("*");

        BecomeAnotherComputer();
        SecretsService.Update("Shared:Token", "old value");
        using var console = new ConsoleScope(standardInput: code, width: 500);

        await new SecretsImportCommand { File = _transferFile }.ExecuteAsync();

        Assert.Contains("Imported 1 of 2 secret(s): 1 added, 0 replaced, 0 already up to date.", console.Output);
        Assert.Contains("Not replaced (scripts cannot replace a secret", console.Output);
        Assert.Equal("old value", SecretsService.Get("Shared:Token"));
        Assert.Equal("added value", SecretsService.Get("Shared:Added"));
    }

    [Fact]
    public async Task Import_ShouldStoreNothing_WhenTheCodeIsWrongOrMissing()
    {
        SecretsService.Update("Demo:ApiKey", "value");
        await ExportAsync("*");
        BecomeAnotherComputer();

        using (var console = new ConsoleScope(standardInput: SecretsTransferService.GenerateCode(), width: 500))
        {
            await new SecretsImportCommand { File = _transferFile }.ExecuteAsync();
            Assert.Contains("The transfer code is wrong, or the file was changed after it was exported.", console.Output);
        }

        using (var console = new ConsoleScope(standardInput: string.Empty, width: 500))
        {
            await new SecretsImportCommand { File = _transferFile }.ExecuteAsync();
            Assert.Contains("No transfer code was given.", console.Output);
        }

        Assert.Null(SecretsService.GetList());
    }

    [Fact]
    public async Task Import_ShouldReportAMissingFile_AndAFileThatIsNotATransferFile()
    {
        using var console = new ConsoleScope(standardInput: SecretsTransferService.GenerateCode(), width: 500);

        await new SecretsImportCommand { File = _transferFile }.ExecuteAsync();
        Assert.Contains("File not found:", console.Output);

        File.WriteAllText(_storage.SettingsFilePath, "{}");
        await new SecretsImportCommand { File = _storage.SettingsFilePath }.ExecuteAsync();
        Assert.Contains("This is not a secrets transfer file made by 'byo configuration secrets export'.", console.Output);
    }

    /// <summary>Exports the secrets <paramref name="keys"/> selects, as a person at a terminal who agrees to it, and returns the transfer code it showed.</summary>
    private async Task<string> ExportAsync(string keys)
    {
        using var console = new ConsoleScope(interactive: true, width: 500);
        console.Input.PushTextWithEnter("y");

        await new SecretsExportCommand { Keys = keys, File = _transferFile }.ExecuteAsync();

        var code = Regex.Match(console.Output, "Transfer code: (?<code>[0-9A-Z-]+)").Groups["code"].Value;
        Assert.Matches("^([0-9A-Z]{5}-){5}[0-9A-Z]{5}$", code);
        return code;
    }

    /// <summary>What the other computer has: its own key in its own vault, and none of this computer's secrets.</summary>
    private void BecomeAnotherComputer()
    {
        File.Delete(_storage.SecretsFilePath);
        KeyManagementService.Save(OtherComputersKey.Value);
    }
}
