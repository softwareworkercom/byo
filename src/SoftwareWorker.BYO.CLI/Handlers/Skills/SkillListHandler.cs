using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Skills
{
    [TrunkCommand("skills", "AI skill management and installation")]
    [BranchCommand("list", "List skills in the BYO library")]
    internal sealed class SkillListHandler : BaseCommandHandler
    {
        public override Task ExecuteAsync()
        {
            var skills = SkillService.GetList();
            if (skills.Count == 0)
            {
                UserInterfaceService.ShowWarning("No AI skills found. Use 'byo skills set' to create one.");
                return Task.CompletedTask;
            }

            var table = new Table().Border(TableBorder.Rounded)
                .AddColumn("Name").AddColumn("Description").AddColumn("Directory");
            foreach (var skill in skills)
            {
                table.AddRow(Markup.Escape(skill.Name), Markup.Escape(skill.Description), Markup.Escape(skill.DirectoryPath));
            }

            UserInterfaceService.ShowTable(table);
            return Task.CompletedTask;
        }
    }
}
