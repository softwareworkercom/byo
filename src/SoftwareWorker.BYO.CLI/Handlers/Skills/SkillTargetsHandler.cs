using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Skills
{
    [TrunkCommand("skills", "AI skill management and installation")]
    [BranchCommand("targets", "List supported AI tools and their skill directories (does not detect installed tools)")]
    [Parameter("directory", "Project root for displaying project skill directories", false, null)]
    internal sealed class SkillTargetsHandler : BaseCommandHandler
    {
        public string? Directory { get; set; }

        public override Task ExecuteAsync()
        {
            var project = Directory == null ? null : Path.GetFullPath(Directory);
            var targets = SkillService.GetInstallTargets(project);
            var table = new Table().Border(TableBorder.Rounded)
                .AddColumn("ID").AddColumn("AI tool").AddColumn("User directory").AddColumn("Project directory");
            foreach (var target in targets)
            {
                table.AddRow(Markup.Escape(target.Id), Markup.Escape(target.DisplayName),
                    Markup.Escape(target.UserSkillsDirectoryPath ?? "Not supported"),
                    Markup.Escape(target.ProjectSkillsDirectoryPath ?? "Supply --directory"));
            }

            UserInterfaceService.ShowTable(table);
            return Task.CompletedTask;
        }
    }
}
