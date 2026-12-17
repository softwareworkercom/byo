using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Files
{
    [Command("configuration", "Settings, secrets, saved files and the shell alias")]
    [Command("files", "Saved text files operations", Level = 2)]
    [Command("list", "List saved files with their paths and current sizes", Level = 3)]
    public class FilesListHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            var files = FilesService.GetList() ?? new Dictionary<string, string>();

            if (files.Count == 0)
            {
                UserInterfaceService.ShowWarning("No files found. Use 'byo configuration files set --key <key> --file <path>' to add one.");
                return;
            }

            var filesTable = new Table();
            filesTable.Title = new TableTitle("Files");
            filesTable.AddColumn("Name");
            filesTable.AddColumn("File");
            filesTable.AddColumn(new TableColumn("Characters").RightAligned());

            foreach (var item in files.OrderBy(c => c.Key))
            {
                filesTable.AddRow(
                    Markup.Escape(item.Key),
                    FileCell(item.Value),
                    CharactersCell(item.Key, item.Value)
                );
            }

            UserInterfaceService.ShowTable(filesTable);
            await Task.CompletedTask;
        }

        /// <summary>The saved path. A value saved by an earlier version of BYO is a copy of the contents, which is never shown.</summary>
        private static string FileCell(string savedValue)
        {
            return FilesService.IsSavedPath(savedValue)
                ? Markup.Escape(savedValue)
                : "[yellow]Contents saved by an earlier version of BYO: save the path again[/]";
        }

        /// <summary>The file's size now, or why it cannot be read.</summary>
        private static string CharactersCell(string key, string savedValue)
        {
            if (!FilesService.IsSavedPath(savedValue))
            {
                return "-";
            }

            if (!File.Exists(savedValue))
            {
                return "[red]not found[/]";
            }

            return FilesService.TryReadSavedFile(key, out _, out var contents, out var error)
                ? contents.Length.ToString()
                : $"[red]{Markup.Escape(error)}[/]";
        }
    }
}
