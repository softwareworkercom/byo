using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Skills
{
    [TrunkCommand("skills", "AI skill management and installation")]
    [BranchCommand("set", "Create or update a skill in the BYO library")]
    [Parameter("name", "Skill name (lowercase letters, digits, and single hyphens)", true, null)]
    [Parameter("description", "When the skill should be used (maximum 1024 characters)", true, null)]
    [Parameter("instructions", "Markdown instructions (use this or --file)", false, null)]
    [Parameter("file", "UTF-8 file containing Markdown instructions, without frontmatter", false, null)]
    internal sealed class SkillSetHandler : BaseCommandHandler
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Instructions { get; set; }
        public string? File { get; set; }

        public override Task ExecuteAsync()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(Name);
            ArgumentException.ThrowIfNullOrWhiteSpace(Description);
            if ((Instructions == null) == (File == null))
            {
                throw new ArgumentException("Supply exactly one of --instructions or --file.");
            }

            var instructions = Instructions ?? System.IO.File.ReadAllText(File!);
            if (SkillService.GetByName(Name) == null)
            {
                SkillService.Create(Name, Description, instructions);
            }
            else
            {
                SkillService.Update(Name, Description, instructions);
            }

            UserInterfaceService.ShowGreen($"AI skill '{Name}' saved to the BYO library. Reinstall to update copies in AI tools.");
            return Task.CompletedTask;
        }
    }
}
