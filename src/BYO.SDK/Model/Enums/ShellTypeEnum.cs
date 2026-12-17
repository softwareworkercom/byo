namespace SoftwareWorker.BYO.SDK.Model.Enums
{
    /// <summary>
    /// Supported shell types for command execution.
    /// </summary>
    /// <remarks>
    /// Saved commands and workflows store the numeric value, so existing values never change and new shells are
    /// appended at the end.
    /// </remarks>
    public enum ShellTypeEnum
    {
        /// <summary>
        /// Windows PowerShell 5.1 (powershell.exe), Windows only. The default on Windows. Named PowerShell before
        /// PowerShell 7 was supported, and still accepted under that name on the command line.
        /// </summary>
        WindowsPowerShell = 0,

        /// <summary>
        /// Command Prompt (cmd.exe)
        /// </summary>
        Cmd = 1,

        /// <summary>
        /// Windows Subsystem for Linux (wsl.exe)
        /// </summary>
        Wsl = 2,

        /// <summary>
        /// MXC container execution
        /// </summary>
        Mxc = 3,

        /// <summary>
        /// Bash shell (default on Linux)
        /// </summary>
        Bash = 4,

        /// <summary>
        /// Zsh shell (default on macOS)
        /// </summary>
        Zsh = 5,

        /// <summary>
        /// Bourne shell (Unix/Linux)
        /// </summary>
        Sh = 6,

        /// <summary>
        /// Cross-platform PowerShell 7 or later (pwsh), on Windows, macOS and Linux.
        /// </summary>
        CrossPlatformPowerShell = 7
    }
}
