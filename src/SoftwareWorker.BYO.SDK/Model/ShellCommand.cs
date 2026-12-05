using SoftwareWorker.BYO.SDK.Model.Enums;

namespace SoftwareWorker.BYO.SDK.Model
{
    public class ShellCommand
    {
        public string Name { get; set; }
        public string Executable { get; set; }
        public string? Directory { get; set; }

        /// <summary>
        /// Shell to use for executing the command.
        /// If null, defaults to Windows PowerShell on Windows, zsh on macOS and bash on Linux.
        /// </summary>
        public ShellTypeEnum? Shell { get; set; }

        /// <summary>
        /// Optional hierarchical folder path for organising commands (e.g. "DevOps/Deploy").
        /// Use "/" as the separator between folder levels.
        /// </summary>
        public string? Bookmark { get; set; }

        /// <summary>
        /// Date and time when the command was created.
        /// </summary>
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Date and time when the command was last updated.
        /// </summary>
        public DateTime? UpdatedAt { get; set; }
    }
}
