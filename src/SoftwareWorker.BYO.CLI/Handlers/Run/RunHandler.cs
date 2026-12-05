using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.SDK.Model.Enums;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Run
{
    [AllowDynamicParameters]
    [TrunkCommand("run", "Interactive execution")]
    [Parameter("target", "What to run (command, workflow, or agent)", true, "command|workflow|agent")]
    [Parameter("bookmark", "Bookmark hierarchy path to locate the command, workflow, or agent", false, null)]
    [Parameter("name", "Name of the command, workflow, or agent to run", false, null)]
    [Parameter("task", "For an agent: what to ask it to do in this run (defaults to its Prompt or PromptFile setting)", false, null)]
    internal partial class RunHandler : BaseCommandHandler
    {
        public RunTargetEnum? Target { get; set; }
        public string? Name { get; set; }
        public string? Bookmark { get; set; }

        /// <summary>The request for an agent run. Named after the option, so it hides System.Threading.Tasks.Task here.</summary>
        public string? Task { get; set; }

        public override async Task ExecuteAsync()
        {
            switch (ResolveTarget(Target))
            {
                case RunTargetEnum.Command:
                    var commands = CommandService.GetList().ToList();
                    if (commands.Count == 0)
                    {
                        UserInterfaceService.ShowWarning("No commands found. Use 'byo commands create' first.");
                        return;
                    }
                    await RunCommandAsync(commands, Name, Bookmark);
                    break;
                case RunTargetEnum.Workflow:
                    var workflows = WorkflowService.GetList().ToList();
                    if (workflows.Count == 0)
                    {
                        UserInterfaceService.ShowWarning("No workflows found. Use 'byo workflows create' first.");
                        return;
                    }
                    await RunWorkflowAsync(workflows, Name, Bookmark);
                    break;
                case RunTargetEnum.Agent:
                    var agents = AgentService.GetList();
                    if (agents.Count == 0)
                    {
                        UserInterfaceService.ShowWarning("No agents found. Use 'byo agents set' to create an agent.");
                        return;
                    }
                    await RunAgentAsync(agents, Name, Bookmark, Task);
                    break;
            }
        }

        private static RunTargetEnum ResolveTarget(RunTargetEnum? target)
        {
            if (target.HasValue)
            {
                return target.Value;
            }

            return UserInterfaceService.Prompt(
                new SelectionPrompt<RunTargetEnum>()
                    .Title("[cyan]Select what to run:[/]")
                    .PageSize(10)
                    .UseConverter(value => value.ToString().ToLowerInvariant())
                    .AddChoices(Enum.GetValues<RunTargetEnum>()));
        }

        private static Task RunCommandAsync(List<ShellCommand> commands, string? name, string? bookmark)
        {
            if (commands.Count == 0)
            {
                UserInterfaceService.ShowWarning("No saved commands found. Use 'byo commands create' to add a command.");
                return System.Threading.Tasks.Task.CompletedTask;
            }

            ShellCommand? selectedCommand;

            if (!string.IsNullOrWhiteSpace(name))
            {
                var normalizedBookmark = FolderNavigationService.NormalizePath(bookmark);
                selectedCommand = commands.FirstOrDefault(c =>
                    string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(
                        FolderNavigationService.NormalizePath(c.Bookmark),
                        normalizedBookmark,
                        StringComparison.OrdinalIgnoreCase));

                if (selectedCommand == null)
                {
                    var bookmarkLabel = string.IsNullOrWhiteSpace(bookmark) ? "/" : bookmark;
                    UserInterfaceService.ShowWarning($"Command '{name}' was not found in bookmark '{bookmarkLabel}'.");
                    return System.Threading.Tasks.Task.CompletedTask;
                }
            }
            else
            {
                selectedCommand = SelectItemInBookmark(
                    commands,
                    bookmark,
                    c => c.Bookmark,
                    c => string.IsNullOrWhiteSpace(c.Name)
                        ? c.Executable
                        : $"{c.Name} ({c.Executable})",
                    "command to run",
                    "commands");
            }

            if (selectedCommand == null)
            {
                UserInterfaceService.ShowWarning("No command selected.");
                return System.Threading.Tasks.Task.CompletedTask;
            }

            var resolvedExecutable = TokenService.ResolveTokens(selectedCommand.Executable);
            var resolvedDirectory = string.IsNullOrWhiteSpace(selectedCommand.Directory)
                ? null
                : TokenService.ResolveTokens(selectedCommand.Directory);

            TerminalService.Run(
                resolvedExecutable,
                resolvedDirectory,
                shell: selectedCommand.Shell);

            return System.Threading.Tasks.Task.CompletedTask;
        }

        private static async Task RunWorkflowAsync(List<Workflow> workflows, string? name, string? bookmark)
        {
            if (workflows.Count == 0)
            {
                UserInterfaceService.ShowWarning("No workflows found. Use 'byo workflows create' to create a workflow.");
                return;
            }

            Workflow? selectedWorkflow;

            if (!string.IsNullOrWhiteSpace(name))
            {
                var normalizedBookmark = FolderNavigationService.NormalizePath(bookmark);
                selectedWorkflow = workflows.FirstOrDefault(w =>
                    string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(
                        FolderNavigationService.NormalizePath(w.Bookmark),
                        normalizedBookmark,
                        StringComparison.OrdinalIgnoreCase));

                if (selectedWorkflow == null)
                {
                    var bookmarkLabel = string.IsNullOrWhiteSpace(bookmark) ? "/" : bookmark;
                    UserInterfaceService.ShowWarning($"Workflow '{name}' was not found in bookmark '{bookmarkLabel}'.");
                    return;
                }
            }
            else
            {
                selectedWorkflow = SelectItemInBookmark(
                    workflows,
                    bookmark,
                    w => w.Bookmark,
                    w => w.Name,
                    "workflow to run",
                    "workflows");
            }

            if (selectedWorkflow == null)
            {
                UserInterfaceService.ShowWarning("No workflow selected.");
                return;
            }

            await WorkflowExecutionService.ExecuteWorkflowAsync(selectedWorkflow);
        }

        private static T? SelectItemInBookmark<T>(
            List<T> items,
            string? bookmark,
            Func<T, string?> getBookmark,
            Func<T, string> getDisplayName,
            string selectionTitle,
            string itemType) where T : class
        {
            if (string.IsNullOrWhiteSpace(bookmark))
            {
                var bookmarks = items
                    .Select(item => FolderNavigationService.NormalizePath(getBookmark(item)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .Select(path => new BookmarkOption(path, string.IsNullOrEmpty(path) ? "(root)" : path))
                    .ToList();

                bookmark = UserInterfaceService.SelectSingleItem(
                    "bookmark",
                    bookmarks,
                    option => Markup.Escape(option.DisplayName)).Path;
            }

            var normalizedBookmark = FolderNavigationService.NormalizePath(bookmark);
            var itemsInBookmark = items
                .Where(item => string.Equals(
                    FolderNavigationService.NormalizePath(getBookmark(item)),
                    normalizedBookmark,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (itemsInBookmark.Count == 0)
            {
                var bookmarkLabel = string.IsNullOrEmpty(normalizedBookmark) ? "/" : normalizedBookmark;
                UserInterfaceService.ShowWarning($"No {itemType} found in bookmark '{bookmarkLabel}'.");
                return null;
            }

            return UserInterfaceService.SelectSingleItem(
                selectionTitle,
                itemsInBookmark,
                item => Markup.Escape(getDisplayName(item)));
        }

        private sealed record BookmarkOption(string Path, string DisplayName);
    }
}
