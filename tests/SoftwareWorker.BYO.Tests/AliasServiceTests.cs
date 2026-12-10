using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;

namespace SoftwareWorker.BYO.Tests;

public sealed class AliasServiceTests : IDisposable
{
    private readonly TemporaryStorageScope _storage = new();

    [Fact]
    public void GetPromptName_ShouldFallBackToByo_AndTrimTheConfiguredAlias()
    {
        Assert.Equal("byo", AliasService.GetPromptName());

        SettingsService.Update(SystemConstants.SYSTEM_Alias, "  sw  ");

        Assert.Equal("sw", AliasService.GetPromptName());
    }

    [Fact]
    public void AskAliasByUser_ShouldRejectInvalidAliases_UntilAValidOneIsEntered()
    {
        using var console = new ConsoleScope(interactive: true);
        console.Input.PushTextWithEnter("9lives");
        console.Input.PushTextWithEnter("has space");
        console.Input.PushTextWithEnter(" ok_alias-1 ");

        var alias = AliasService.AskAliasByUser();

        Assert.Equal("ok_alias-1", alias);
        Assert.Contains("Alias must start with a letter", console.Output);
    }

    [Fact]
    public void EnsureAliasConfigured_ShouldDoNothing_WhenTheConsoleIsNotInteractive()
    {
        using var console = new ConsoleScope();

        AliasService.EnsureAliasConfigured();

        Assert.Equal(string.Empty, console.Output);
        Assert.Null(SettingsService.Get(SystemConstants.SYSTEM_Alias, showErrorIfNotFound: false));
        Assert.False(SettingsService.GetBoolean(SystemConstants.SYSTEM_SkipAliasPrompt));
    }

    private const string MacroFile = @"C:\Users\someone\.byo_aliases.doskey";
    private const string Loader = @"if exist ""C:\Users\someone\.byo_aliases.doskey"" doskey /macrofile=""C:\Users\someone\.byo_aliases.doskey""";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MergeCmdAutoRun_ShouldWriteAGuardedLoader_WhenAutoRunIsEmpty(string? current)
    {
        Assert.Equal(Loader, AliasService.MergeCmdAutoRun(current, MacroFile));
    }

    [Fact]
    public void MergeCmdAutoRun_ShouldReplaceAStaleLoader_ThatPointsAtAFolderThatNoLongerExists()
    {
        // Written by a run whose USERPROFILE pointed at a temporary folder: every cmd /c exited 1 once it was deleted.
        const string stale = @"doskey /macrofile=""C:\Users\someone\AppData\Local\Temp\scratchpad\home\.byo_aliases.doskey""";

        Assert.Equal(Loader, AliasService.MergeCmdAutoRun(stale, MacroFile));
    }

    [Fact]
    public void MergeCmdAutoRun_ShouldKeepTheUsersOwnCommands_AndChainTheLoaderAfterThem()
    {
        Assert.Equal($"chcp 65001>nul & {Loader}", AliasService.MergeCmdAutoRun("chcp 65001>nul", MacroFile));
        Assert.Equal(
            $"chcp 65001>nul & {Loader}",
            AliasService.MergeCmdAutoRun(@"chcp 65001>nul & doskey /macrofile=""D:\old\.byo_aliases.doskey""", MacroFile));
    }

    [Fact]
    public void MergeCmdAutoRun_ShouldLeaveACurrentLoaderAsItIs()
    {
        var once = AliasService.MergeCmdAutoRun("chcp 65001>nul", MacroFile);

        Assert.Equal(once, AliasService.MergeCmdAutoRun(once, MacroFile));
    }

    public void Dispose()
    {
        _storage.Dispose();
    }
}
