using BYO.CLI.Handlers.Files;
using BYO.SDK.Services;
using BYO.Tests.Support;

namespace BYO.Tests;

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
    public async Task FilesSet_ShouldSaveTheFullPath_NotTheContents()
    {
        using var console = new ConsoleScope(width: 1000);
        var path = WriteFile("body.json", "{\r\n  \"name\": \"do-not-copy-this\"\r\n}\r\n");

        var command = new FilesSetCommand { Key = "Demo:Body", File = path };
        await command.ExecuteAsync();

        Assert.Equal(0, command.ExitCode);
        Assert.Equal(path, FilesService.GetPath("Demo:Body"));
        Assert.Equal(path, StorageService.LoadDictionary(FilesService.FilesFilePath)["Demo:Body"]);
        Assert.DoesNotContain("do-not-copy-this", File.ReadAllText(FilesService.FilesFilePath));
        Assert.Contains($"Key=Demo:Body, File={path}", console.Output);
    }

    [Fact]
    public async Task FilesSet_ShouldReadTheFileAsItIsNow_WhenItChangesAfterSaving()
    {
        using var console = new ConsoleScope();
        var path = WriteFile("prompt.md", "original");

        await new FilesSetCommand { Key = "Demo:Prompt", File = path }.ExecuteAsync();
        File.WriteAllText(path, "changed");

        Assert.True(FilesService.TryReadSavedFile("Demo:Prompt", out var fullPath, out var contents, out _));
        Assert.Equal(path, fullPath);
        Assert.Equal("changed", contents);
    }

    [Fact]
    public async Task FilesSet_ShouldSaveARelativeFileOptionAsAFullPath_ResolvedAgainstTheCurrentDirectory()
    {
        using var console = new ConsoleScope();
        WriteFile("relative.txt", "relative");
        var originalDirectory = Environment.CurrentDirectory;
        string expectedPath;

        try
        {
            Environment.CurrentDirectory = _testStorageDirectory;
            // On macOS the temp directory lives behind a symlink (/var -> /private/var), and the saved
            // path is built from the resolved current directory, so compare against that resolved form.
            expectedPath = Path.Combine(Environment.CurrentDirectory, "relative.txt");
            await new FilesSetCommand { Key = "Demo:Relative", File = "relative.txt" }.ExecuteAsync();
        }
        finally
        {
            Environment.CurrentDirectory = originalDirectory;
        }

        Assert.Equal(expectedPath, FilesService.GetPath("Demo:Relative"));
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
        var oldPath = WriteFile("old.json", "old");
        FilesService.Update("Demo:Body", oldPath);
        var path = WriteFile("body.json", "new");

        var command = new FilesSetCommand { Key = "Demo:Body", File = path };
        await command.ExecuteAsync();

        Assert.Equal(1, command.ExitCode);
        Assert.Equal(oldPath, FilesService.GetPath("Demo:Body"));
        Assert.Contains("byo configuration files delete --key Demo:Body", console.Output);
    }

    [Fact]
    public async Task FilesSet_ShouldReplaceAnExistingFile_WhenConfirmedInATerminal()
    {
        using var console = new ConsoleScope(interactive: true);
        FilesService.Update("Demo:Body", WriteFile("old.json", "old"));
        var path = WriteFile("body.json", "new");
        console.Input.PushTextWithEnter("y");

        var command = new FilesSetCommand { Key = "Demo:Body", File = path };
        await command.ExecuteAsync();

        Assert.Equal(0, command.ExitCode);
        Assert.Equal(path, FilesService.GetPath("Demo:Body"));
    }

    [Fact]
    public async Task FilesSet_ShouldKeepAnExistingFile_WhenReplacingIsDeclined()
    {
        using var console = new ConsoleScope(interactive: true);
        var oldPath = WriteFile("old.json", "old");
        FilesService.Update("Demo:Body", oldPath);
        var path = WriteFile("body.json", "new");
        console.Input.PushTextWithEnter("n");

        var command = new FilesSetCommand { Key = "Demo:Body", File = path };
        await command.ExecuteAsync();

        Assert.Equal(oldPath, FilesService.GetPath("Demo:Body"));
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

        Assert.Null(FilesService.Update("Demo:Shared", WriteFile("shared.txt", "file")));
        Assert.Contains("because it already exists in Secrets", console.Output);
    }

    [Fact]
    public void SettingsAndSecretsUpdate_ShouldRefuseAKeyUsedByAFile()
    {
        using var console = new ConsoleScope(width: 1000);
        FilesService.Update("Demo:Shared", WriteFile("shared.txt", "file"));

        Assert.Null(SettingsService.Update("Demo:Shared", "setting"));
        Assert.Null(SecretsService.Update("Demo:Shared", "secret"));
        Assert.Contains("Cannot add key 'Demo:Shared' to Settings because it already exists in Files", console.Output);
        Assert.Contains("Cannot add key 'Demo:Shared' to Secrets because it already exists in Files", console.Output);
    }

    [Fact]
    public void TryReadSavedFile_ShouldRefuseContentsSavedByAnEarlierVersion_WithoutShowingThem()
    {
        StorageService.SaveDictionary(FilesService.FilesFilePath, new Dictionary<string, string> { ["Demo:Old"] = "do-not-show-this\n" });

        Assert.False(FilesService.TryReadSavedFile("Demo:Old", out _, out var contents, out var error));
        Assert.Equal(string.Empty, contents);
        Assert.Contains("earlier version of BYO", error);
        Assert.Contains("byo configuration files set --key Demo:Old --file <path>", error);
        Assert.DoesNotContain("do-not-show-this", error);
    }

    [Fact]
    public async Task FilesList_ShouldShowEachKeyWithItsPathAndCurrentSize()
    {
        using var console = new ConsoleScope(width: 1000);
        var bodyPath = WriteFile("body.json", "\n{\n  \"name\": \"byo\"\n}\n");
        var promptPath = WriteFile("prompt.md", "Review the branch.");
        FilesService.Update("Demo:Body", bodyPath);
        FilesService.Update("Demo:Prompt", promptPath);
        File.WriteAllText(promptPath, "Review the release branch.");

        await new FilesListHandler().ExecuteAsync();

        var bodyRow = Assert.Single(console.Output.Split('\n'), line => line.Contains("Demo:Body"));
        var promptRow = Assert.Single(console.Output.Split('\n'), line => line.Contains("Demo:Prompt"));
        Assert.Contains(bodyPath, bodyRow);
        Assert.Contains(" 21 ", bodyRow);
        Assert.Contains(promptPath, promptRow);
        Assert.Contains(" 26 ", promptRow);
        Assert.DoesNotContain("Review the", console.Output);
    }

    [Fact]
    public async Task FilesList_ShouldSayWhenAFileIsNotFound()
    {
        using var console = new ConsoleScope(width: 1000);
        var path = WriteFile("gone.md", "gone");
        FilesService.Update("Demo:Gone", path);
        File.Delete(path);

        await new FilesListHandler().ExecuteAsync();

        Assert.Contains(path, console.Output);
        Assert.Contains("not found", console.Output);
    }

    [Fact]
    public async Task FilesList_ShouldNotShowContentsSavedByAnEarlierVersion()
    {
        using var console = new ConsoleScope(width: 1000);
        StorageService.SaveDictionary(FilesService.FilesFilePath, new Dictionary<string, string> { ["Demo:Old"] = "do-not-show-this\n" });

        await new FilesListHandler().ExecuteAsync();

        Assert.Contains("Demo:Old", console.Output);
        Assert.Contains("save the path again", console.Output);
        Assert.DoesNotContain("do-not-show-this", console.Output);
    }

    [Fact]
    public async Task FilesList_ShouldSayHowToAddAFile_WhenThereAreNone()
    {
        using var console = new ConsoleScope(width: 200);

        await new FilesListHandler().ExecuteAsync();

        Assert.Contains("No files found. Use 'byo configuration files set --key <key> --file <path>' to add one.", console.Output);
    }

    [Fact]
    public async Task FilesDelete_ShouldRemoveTheKey_AndLeaveTheFileOnDisk()
    {
        using var console = new ConsoleScope();
        var path = WriteFile("body.json", "body");
        FilesService.Update("Demo:Body", path);

        var command = new FilesDeleteCommand { Key = "Demo:Body" };
        await command.ExecuteAsync();

        Assert.Equal(0, command.ExitCode);
        Assert.Null(FilesService.GetList());
        Assert.True(File.Exists(path));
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
