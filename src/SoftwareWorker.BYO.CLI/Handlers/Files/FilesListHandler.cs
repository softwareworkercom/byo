using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Files
{
    [Command("files", "Saved text files operations")]
    [Command("list", "Read saved files", Level = 2)]
    public class FilesListHandler : BaseCommandHandler
    {
        private const int PreviewLength = 60;

        public override async Task ExecuteAsync()
        {
            var files = FilesService.GetList() ?? new Dictionary<string, string>();

            if (files.Count == 0)
            {
                UserInterfaceService.ShowWarning("No files found. Use 'byo files set --key <key> --file <path>' to add one.");
                return;
            }

            var filesTable = new Table();
            filesTable.Title = new TableTitle("Files");
            filesTable.AddColumn("Name");
            filesTable.AddColumn(new TableColumn("Characters").RightAligned());
            filesTable.AddColumn("First line");

            foreach (var item in files.OrderBy(c => c.Key))
            {
                filesTable.AddRow(
                    Markup.Escape(item.Key),
                    item.Value.Length.ToString(),
                    Markup.Escape(Preview(item.Value))
                );
            }

            UserInterfaceService.ShowTable(filesTable);
            await Task.CompletedTask;
        }

        private static string Preview(string contents)
        {
            var firstLine = contents
                .Split('\n')
                .Select(line => line.TrimEnd('\r'))
                .FirstOrDefault(line => !string.IsNullOrWhiteSpace(line)) ?? string.Empty;

            return firstLine.Length > PreviewLength ? firstLine[..PreviewLength] + "..." : firstLine;
        }
    }
}
