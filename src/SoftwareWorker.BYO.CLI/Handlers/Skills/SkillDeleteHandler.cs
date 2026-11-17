using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Skills
{
    [TrunkCommand("skills", "AI skill management and installation")]
    [BranchCommand("delete", "Delete a BYO library skill and its supporting files, not installed copies")]
    [Parameter("name", "Skill name", true, null)]
    [Parameter("yes", "Confirm deletion without prompting (required in scripts)", false, "true|false")]
    internal sealed class SkillDeleteHandler : BaseCommandHandler
    {
        public string? Name { get; set; }
        public string? Yes { get; set; }

        public override Task ExecuteAsync()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(Name);
            var confirmed = false;
            if (Yes != null && !bool.TryParse(Yes, out confirmed))
            {
                throw new ArgumentException("--yes must be true or false.");
            }

            if (SkillService.GetByName(Name) == null)
            {
                throw new KeyNotFoundException($"AI skill '{Name}' was not found.");
            }

            if (!confirmed)
            {
                if (!UserInterfaceService.IsInteractive)
                {
                    throw new ArgumentException("Supply --yes true to delete a library skill and all its supporting files without prompting.");
                }

                if (!UserInterfaceService.Confirm($"Delete AI skill '{Markup.Escape(Name)}' and all its supporting files from the BYO library?"))
                {
                    UserInterfaceService.ShowWarning("AI skill deletion cancelled.");
                    return Task.CompletedTask;
                }
            }

            SkillService.Delete(Name);
            UserInterfaceService.ShowGreen($"AI skill '{Name}' deleted from the BYO library. Installed copies are unchanged.");
            return Task.CompletedTask;
        }
    }
}
