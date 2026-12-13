using SoftwareWorker.BYO.CLI.Handlers.Files;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;

namespace SoftwareWorker.BYO.Tests;

public sealed class FilesCommandTests : IDisposable
{
    private readonly string _originalSettingsFilePath;
    private readonly string _originalSettingsSecretsFilePath;
    private readonly string _originalSecretsFilePath;
    private readonly string _originalSecretsSettingsFilePath;
    private readonly string _originalFilesFilePath;
    private readonly string _testStorageDirectory;

    public FilesCommandTests()
    {
        _originalSettingsFilePath = SettingsService.SettingsFilePath;
        _originalSettingsSecretsFilePath = SettingsService.SecretsFilePath;
        _originalSecretsFilePath = SecretsService.SecretsFilePath;
        _originalSecretsSettingsFilePath = SecretsService.SettingsFilePath;
        _originalFilesFilePath = FilesService.FilesFilePath;

        _testStorageDirectory = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testStorageDirectory);

        var settingsFilePath = Path.Combine(_testStorageDirectory, "settings.json");
        var secretsFilePath = Path.Combine(_testStorageDirectory, "secrets.json");
        SettingsService.SettingsFilePath = settingsFilePath;
        SettingsService.SecretsFilePath = secretsFilePath;
        SecretsService.SecretsFilePath = secretsFilePath;
        SecretsService.SettingsFilePath = settingsFilePath;
        FilesService.FilesFilePath = Path.Combine(_testStorageDirectory, "files.json");
    }

    [Fact]
    public async Task FilesSet_ShouldSaveTheFileContentsExactly_InFilesJson()
    {
        using var console = new ConsoleScope(width: 1000);
        var path = WriteFile("body.json", "{\r\n  \"name\": \"byo\"\r\n}\r\n");

        var command = new FilesSetCommand { Key = "Demo:Body", File = path };
        await command.ExecuteAsync();

        Assert.Equal(0, command.ExitCode);
        Assert.Equal("{\r\n  \"name\": \"byo\"\r\n}\r\n", FilesService.Get("Demo:Body"));
        Assert.Equal("{\r\n  \"name\": \"byo\"\r\n}\r\n", StorageService.LoadDictionary(FilesService.FilesFilePath)["Demo:Body"]);
        Assert.Contains($"Key=Demo:Body, File={path} (23 characters)", console.Output);
    }

    [Fact]
    public async Task FilesSet_ShouldKeepTheSavedCopy_WhenTheOriginalFileChangesOrIsDeleted()
    {
        using var console = new ConsoleScope();
        var path = WriteFile("prompt.md", "original");

        await new FilesSetCommand { Key = "Demo:Prompt", File = path }.ExecuteAsync();
        File.WriteAllText(path, "changed");
        Assert.Equal("original", FilesService.Get("Demo:Prompt"));

        File.Delete(path);
        Assert.Equal("original", FilesService.Get("Demo:Prompt"));
    }

    [Fact]
    public async Task FilesSet_ShouldResolveARelativeFileOptionAgainstTheCurrentDirectory()
    {
        using var console = new ConsoleScope();
        WriteFile("relative.txt", "relative");
        var originalDirectory = Environment.CurrentDirectory;

        try
        {
            Environment.CurrentDirectory = _testStorageDirectory;
            await new FilesSetCommand { Key = "Demo:Relative", File = "relative.txt" }.ExecuteAsync();
        }
        finally
        {
            Environment.CurrentDirectory = originalDirectory;
        }

        Assert.Equal("relative", FilesService.Get("Demo:Relative"));
    }

    [Fact]
    public async Task FilesSet_ShouldFail_WhenTheFileDoesNotExist()
    {
        using var console = new ConsoleScope(width: 1000);
        var path = Path.Combine(_testStorageDirectory, "missing.txt");

        var command = new FilesSetCommand { Key = "Demo:Missing", File = path };
        await command.ExecuteAsync();

        Assert.Equal(1, command.ExitCode);
        Assert.Null(FilesService.GetList());
        Assert.Contains("Cannot save file", console.Output);
        Assert.Contains("missing.txt", console.Output);
    }

    [Fact]
    public async Task FilesSet_ShouldFail_ForABinaryFile()
    {
        using var console = new ConsoleScope(width: 1000);
        var path = Path.Combine(_testStorageDirectory, "image.bin");
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01]);

        var command = new FilesSetCommand { Key = "Demo:Image", File = path };
        await command.ExecuteAsync();

        Assert.Equal(1, command.ExitCode);
        Assert.Null(FilesService.GetList());
        Assert.Contains("is not a text file", console.Output);
    }

    [Fact]
    public async Task FilesSet_ShouldNotReplaceAnExistingFile_InAScript()
    {
        using var console = new ConsoleScope(width: 1000);
        FilesService.Update("Demo:Body", "old");
        var path = WriteFile("body.json", "new");

        var command = new FilesSetCommand { Key = "Demo:Body", File = path };
        await command.ExecuteAsync();

        Assert.Equal(1, command.ExitCode);
        Assert.Equal("old", FilesService.Get("Demo:Body"));
        Assert.Contains("byo files delete --key Demo:Body", console.Output);
    }

    [Fact]
    public async Task FilesSet_ShouldReplaceAnExistingFile_WhenConfirmedInATerminal()
    {
        using var console = new ConsoleScope(interactive: true);
        FilesService.Update("Demo:Body", "old");
        var path = WriteFile("body.json", "new");
        console.Input.PushTextWithEnter("y");

        var command = new FilesSetCommand { Key = "Demo:Body", File = path };
        await command.ExecuteAsync();

        Assert.Equal(0, command.ExitCode);
        Assert.Equal("new", FilesService.Get("Demo:Body"));
    }

    [Fact]
    public async Task FilesSet_ShouldKeepAnExistingFile_WhenReplacingIsDeclined()
    {
        using var console = new ConsoleScope(interactive: true);
        FilesService.Update("Demo:Body", "old");
        var path = WriteFile("body.json", "new");
        console.Input.PushTextWithEnter("n");

        var command = new FilesSetCommand { Key = "Demo:Body", File = path };
        await command.ExecuteAsync();

        Assert.Equal("old", FilesService.Get("Demo:Body"));
        Assert.Contains("File update cancelled.", console.Output);
    }

    [Fact]
    public async Task FilesSet_ShouldRefuseAKeyUsedByASetting()
    {
        using var console = new ConsoleScope(width: 1000);
        SettingsService.Update("Demo:Shared", "setting");
        var path = WriteFile("shared.txt", "file");

        var command = new FilesSetCommand { Key = "Demo:Shared", File = path };
        await command.ExecuteAsync();

        Assert.Equal(1, command.ExitCode);
        Assert.Null(FilesService.GetList());
        Assert.Contains("because it already exists in Settings", console.Output);
    }

    [Fact]
    public void FilesUpdate_ShouldRefuseAKeyUsedByASecret()
    {
        using var console = new ConsoleScope(width: 1000);
        var secrets = new Dictionary<string, string> { ["Demo:Shared"] = "encrypted-value" };
        StorageService.SaveDictionary(SecretsService.SecretsFilePath, secrets);

        Assert.Null(FilesService.Update("Demo:Shared", "file"));
        Assert.Contains("because it already exists in Secrets", console.Output);
    }

    [Fact]
    public void SettingsAndSecretsUpdate_ShouldRefuseAKeyUsedByAFile()
    {
        using var console = new ConsoleScope(width: 1000);
        FilesService.Update("Demo:Shared", "file");

        Assert.Null(SettingsService.Update("Demo:Shared", "setting"));
        Assert.Null(SecretsService.Update("Demo:Shared", "secret"));
        Assert.Contains("Cannot add key 'Demo:Shared' to Settings because it already exists in Files", console.Output);
        Assert.Contains("Cannot add key 'Demo:Shared' to Secrets because it already exists in Files", console.Output);
    }

    [Fact]
    public async Task FilesList_ShouldShowEachKeyWithItsSizeAndFirstLine()
    {
        using var console = new ConsoleScope(width: 200);
        FilesService.Update("Demo:Body", "\n{\n  \"name\": \"byo\"\n}\n");
        FilesService.Update("Demo:Prompt", "Review the branch.");

        await new FilesListHandler().ExecuteAsync();

        Assert.Contains("Demo:Body", console.Output);
        Assert.Contains("Demo:Prompt", console.Output);
        Assert.Contains("Review the branch.", console.Output);
        Assert.Contains("18", console.Output);
    }

    [Fact]
    public async Task FilesList_ShouldSayHowToAddAFile_WhenThereAreNone()
    {
        using var console = new ConsoleScope(width: 200);

        await new FilesListHandler().ExecuteAsync();

        Assert.Contains("No files found. Use 'byo files set --key <key> --file <path>' to add one.", console.Output);
    }

    [Fact]
    public async Task FilesDelete_ShouldRemoveTheSavedFile()
    {
        using var console = new ConsoleScope();
        FilesService.Update("Demo:Body", "body");

        var command = new FilesDeleteCommand { Key = "Demo:Body" };
        await command.ExecuteAsync();

        Assert.Equal(0, command.ExitCode);
        Assert.Null(FilesService.GetList());
        Assert.Contains("Deleted file with Key=Demo:Body", console.SystemOutput);
    }

    [Fact]
    public async Task FilesDelete_ShouldFail_WhenTheKeyDoesNotExist()
    {
        using var console = new ConsoleScope(width: 1000);

        var command = new FilesDeleteCommand { Key = "Demo:Missing" };
        await command.ExecuteAsync();

        Assert.Equal(1, command.ExitCode);
        Assert.Contains("Key 'Demo:Missing' was not found in Files", console.Output);
        Assert.DoesNotContain("Deleted", console.SystemOutput);
    }

    public void Dispose()
    {
        SettingsService.SettingsFilePath = _originalSettingsFilePath;
        SettingsService.SecretsFilePath = _originalSettingsSecretsFilePath;
        SecretsService.SecretsFilePath = _originalSecretsFilePath;
        SecretsService.SettingsFilePath = _originalSecretsSettingsFilePath;
        FilesService.FilesFilePath = _originalFilesFilePath;

        if (Directory.Exists(_testStorageDirectory))
        {
            Directory.Delete(_testStorageDirectory, recursive: true);
        }
    }

    private string WriteFile(string name, string contents)
    {
        var path = Path.Combine(_testStorageDirectory, name);
        File.WriteAllText(path, contents);
        return path;
    }
}
