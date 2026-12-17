using SoftwareWorker.BYO.SDK.Model.Enums;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Diagnostics;
using System.Reflection;

namespace SoftwareWorker.BYO.Tests;

public sealed class TerminalServiceTests
{
    public static bool IsWindows => OperatingSystem.IsWindows();

    private static ShellTypeEnum LocalShell => OperatingSystem.IsWindows() ? ShellTypeEnum.Cmd : ShellTypeEnum.Sh;

    [Fact]
    public void Run_ShouldCaptureStandardOutput_AndReportTheCommandDetails()
    {
        using var console = new ConsoleScope();

        var exitCode = TerminalService.Run("echo terminal-output", shell: LocalShell);

        Assert.NotNull(exitCode);
        Assert.Contains("terminal-output", console.Output);
        Assert.Contains("Command: echo terminal-output", console.Output);
        Assert.Contains($"Directory: {Environment.CurrentDirectory}", console.Output);
    }

    [Fact]
    public void Run_ShouldNotShowAResolvedSecretInTheCommandLine_ButStillRunIt()
    {
        using var console = new ConsoleScope();
        var secret = $"iris_{Guid.NewGuid():N}";
        SecretRedactionService.Register(secret);
        // The secret is only in a comment, so the command's own output cannot echo it back.
        var command = OperatingSystem.IsWindows()
            ? $"echo ran & rem {secret}"
            : $"echo ran # {secret}";

        var exitCode = TerminalService.Run(command, shell: LocalShell);

        Assert.Equal(0, exitCode);
        Assert.Contains("ran", console.Output);
        Assert.DoesNotContain(secret, console.Output);
        Assert.Contains($"i********{secret[^1]}", console.Output);
    }

    [Fact]
    public void Run_ShouldShowStandardError_AndReturnANonZeroExitCode()
    {
        using var console = new ConsoleScope();
        var command = OperatingSystem.IsWindows() ? "echo oops 1>&2 & exit 3" : "echo oops 1>&2; exit 3";

        var exitCode = TerminalService.Run(command, shell: LocalShell);

        Assert.Equal(3, exitCode);
        Assert.Contains("oops", console.Output);
    }

    [Fact]
    public void Run_ShouldUseTheProvidedWorkingDirectory()
    {
        using var console = new ConsoleScope();
        var directory = Directory.CreateTempSubdirectory("byo-terminal-").FullName;
        try
        {
            var command = OperatingSystem.IsWindows() ? "cd" : "pwd";

            var exitCode = TerminalService.Run(command, directory, shell: LocalShell);

            Assert.NotNull(exitCode);
            Assert.Contains($"Directory: {directory}", console.Output);
            Assert.Contains(Path.GetFileName(directory), console.Output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Run_ShouldReturnNull_WhenTheShellCannotBeStarted()
    {
        using var console = new ConsoleScope();
        var missingShell = OperatingSystem.IsWindows() ? ShellTypeEnum.Zsh : ShellTypeEnum.Cmd;

        var exitCode = TerminalService.Run("echo never", shell: missingShell);

        Assert.Null(exitCode);
        Assert.NotEmpty(console.Output);
    }

    [Fact]
    public void ConfigureProcessStartInfo_ShouldRedirectOutput_WhenConsoleIsNotInteractive()
    {
        using var console = new ConsoleScope();

        var startInfo = CreateProcessStartInfo();

        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
        Assert.False(startInfo.UseShellExecute);
    }

    [Fact]
    public void ConfigureProcessStartInfo_ShouldPreserveConsoleHandles_WhenConsoleIsInteractive()
    {
        using var console = new ConsoleScope(interactive: true);

        var startInfo = CreateProcessStartInfo();

        Assert.False(startInfo.RedirectStandardOutput);
        Assert.False(startInfo.RedirectStandardError);
        Assert.False(startInfo.UseShellExecute);
    }

    [Fact(Skip = "Windows PowerShell is only available on Windows.", SkipUnless = nameof(IsWindows))]
    public void Run_ShouldDefaultToWindowsPowerShellOnWindows()
    {
        using var console = new ConsoleScope();

        var exitCode = TerminalService.Run("Write-Output \"default-shell $($PSVersionTable.PSEdition)\"");

        Assert.Equal(0, exitCode);
        Assert.Contains("default-shell Desktop", console.Output);
    }

    [Fact]
    public void Shells_ShouldKeepTheStoredValueOfWindowsPowerShellAndAppendCrossPlatformPowerShell()
    {
        // Saved commands and workflows store the number, so 0 must keep running Windows PowerShell.
        Assert.Equal(0, (int)ShellTypeEnum.WindowsPowerShell);
        Assert.Equal(7, (int)ShellTypeEnum.CrossPlatformPowerShell);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], Enum.GetValues<ShellTypeEnum>().Select(shell => (int)shell));
    }

    [Fact]
    public void DetermineShell_ShouldLaunchEachPowerShellWithAnEncodedCommand()
    {
        var crossPlatform = TerminalService.DetermineShell("Write-Output 'quoted'", ShellTypeEnum.CrossPlatformPowerShell);

        Assert.Equal(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh", crossPlatform.filename);
        Assert.StartsWith("-noprofile -nologo -encodedCommand ", crossPlatform.arguments);
        var encoded = crossPlatform.arguments.Split(' ')[^1];
        Assert.Equal("Write-Output 'quoted'", System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(encoded)));

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("powershell.exe", TerminalService.DetermineShell("Write-Output x", ShellTypeEnum.WindowsPowerShell).filename);
            Assert.Equal("powershell.exe", TerminalService.DetermineShell("Write-Output x", null).filename);
        }
        else
        {
            Assert.Contains("CrossPlatformPowerShell", Assert.Throws<PlatformNotSupportedException>(() =>
                TerminalService.DetermineShell("Write-Output x", ShellTypeEnum.WindowsPowerShell)).Message);
        }
    }

    [Fact]
    public void Run_ShouldUseCrossPlatformPowerShellWhenItIsInstalled()
    {
        Assert.SkipUnless(IsOnPath(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh"), "PowerShell 7 or later (pwsh) is not installed.");
        using var console = new ConsoleScope();

        var exitCode = TerminalService.Run("Write-Output \"cross-platform $($PSVersionTable.PSEdition) 'quoted'\"", shell: ShellTypeEnum.CrossPlatformPowerShell);

        Assert.Equal(0, exitCode);
        Assert.Contains("cross-platform Core 'quoted'", console.Output);
    }

    private static bool IsOnPath(string executable) => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Any(directory => File.Exists(Path.Combine(directory.Trim('"'), executable)));

    [Fact(Skip = "PowerShell is only available on Windows.", SkipUnless = nameof(IsWindows))]
    public void Run_ShouldEncodeTheCommand_ForUnknownShellValues()
    {
        using var console = new ConsoleScope();

        var exitCode = TerminalService.Run("Write-Output 'encoded shell'", shell: (ShellTypeEnum)99);

        Assert.Equal(0, exitCode);
        Assert.Contains("encoded shell", console.Output);
    }

    private static ProcessStartInfo CreateProcessStartInfo(bool isMultipleExecution = false, bool runAsync = false)
    {
        var method = typeof(TerminalService).GetMethod("ConfigureProcessStartInfo", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        object?[] arguments = [null, "shell", "args", isMultipleExecution, runAsync];
        var result = method!.Invoke(null, arguments);

        return Assert.IsType<ProcessStartInfo>(result);
    }
}
