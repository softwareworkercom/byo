using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Model.Enums;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Skills
{
    [TrunkCommand("skills", "AI skill management and installation")]
    [BranchCommand("install", "Copy a library skill bundle into selected AI tools' skill directories")]
    [Parameter("name", "Skill name in the BYO library", true, null)]
    [Parameter("targets", "Comma-separated tool IDs from 'skills targets', or all", true, null)]
    [Parameter("scope", "Installation scope (defaults to user)", false, "user|project")]
    [Parameter("directory", "Project root (required for project scope; not allowed for user scope)", false, null)]
    [Parameter("overwrite", "Replace existing named skill directories, including obsolete resources (defaults to false)", false, "true|false")]
    internal sealed class SkillInstallHandler : BaseCommandHandler
    {
        public string? Name { get; set; }
        public string? Targets { get; set; }
        public string? Scope { get; set; }
        public string? Directory { get; set; }
        public string? Overwrite { get; set; }

        public override Task ExecuteAsync()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(Name);
            ArgumentException.ThrowIfNullOrWhiteSpace(Targets);
            var scopeValue = Scope ?? "user";
            if (!Enum.GetNames<SkillInstallScopeEnum>().Contains(scopeValue, StringComparer.OrdinalIgnoreCase)
                || !Enum.TryParse<SkillInstallScopeEnum>(scopeValue, ignoreCase: true, out var scope))
            {
                throw new ArgumentException("--scope must be user or project.");
            }

            if (scope == SkillInstallScopeEnum.Project && string.IsNullOrWhiteSpace(Directory))
            {
                throw new ArgumentException("--directory is required for project scope.");
            }

            if (scope == SkillInstallScopeEnum.User && Directory != null)
            {
                throw new ArgumentException("--directory can only be used with --scope project.");
            }

            var overwrite = false;
            if (Overwrite != null && !bool.TryParse(Overwrite, out overwrite))
            {
                throw new ArgumentException("--overwrite must be true or false.");
            }

            var catalog = SkillService.GetInstallTargets(Directory == null ? null : Path.GetFullPath(Directory));
            var requested = Targets.Split(',', StringSplitOptions.TrimEntries);
            var all = requested.Length == 1 && requested[0].Equals("all", StringComparison.OrdinalIgnoreCase);
            var selected = all ? catalog.ToArray() : requested.Select(id =>
                catalog.FirstOrDefault(target => target.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Unknown AI tool target '{id}'. Use 'byo skills targets' for supported IDs, or specify all on its own.")).ToArray();

            var installed = SkillService.Install(Name, selected, scope, overwrite);
            foreach (var skill in installed)
            {
                UserInterfaceService.ShowGreen($"Installed AI skill '{skill.Name}' at '{skill.DirectoryPath}'.");
            }

            UserInterfaceService.ShowGrey($"Installed to {installed.Count} unique director{(installed.Count == 1 ? "y" : "ies")}. Reload skills or start a new session in your AI tool if needed.");
            return Task.CompletedTask;
        }
    }
}
