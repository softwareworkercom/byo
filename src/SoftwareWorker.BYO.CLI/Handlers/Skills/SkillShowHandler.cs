using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Skills
{
    [TrunkCommand("skills", "AI skill management and installation")]
    [BranchCommand("show", "Show a library skill's metadata, directory, and instructions")]
    [Parameter("name", "Skill name", true, null)]
    internal sealed class SkillShowHandler : BaseCommandHandler
    {
        public string? Name { get; set; }

        public override Task ExecuteAsync()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(Name);
            var skill = SkillService.GetByName(Name)
                ?? throw new KeyNotFoundException($"AI skill '{Name}' was not found.");
            UserInterfaceService.WriteLine($"Name: {skill.Name}");
            UserInterfaceService.WriteLine($"Description: {skill.Description}");
            UserInterfaceService.WriteLine($"Directory: {skill.DirectoryPath}");
            UserInterfaceService.WriteLine();
            UserInterfaceService.WriteLine(skill.Instructions);
            return Task.CompletedTask;
        }
    }
}
