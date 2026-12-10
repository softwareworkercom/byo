using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Run
{
    /// <summary>
    /// <c>byo run workflow</c>: finds a workflow by <c>--bookmark</c> and <c>--name</c>, or lets the user browse to it,
    /// and runs its steps. Any other <c>--key value</c> pair is a token value.
    /// </summary>
    [AllowDynamicParameters]
    [Command("run", "Run a saved command, workflow, or AI agent")]
    [Command("workflow", "Run a workflow", Level = 2)]
    [Parameter("bookmark", "Bookmark hierarchy path to locate the workflow", false, null)]
    [Parameter("name", "Name of the workflow to run", false, null)]
    internal sealed class RunWorkflowHandler : BaseCommandHandler
    {
        public string? Name { get; set; }
        public string? Bookmark { get; set; }

        public override async Task ExecuteAsync()
        {
            var workflows = WorkflowService.GetList().ToList();
            if (workflows.Count == 0)
            {
                UserInterfaceService.ShowWarning("No workflows found. Use 'byo workflows create' first.");
                return;
            }

            var selectedWorkflow = FindWorkflow(workflows, Name, Bookmark);
            if (selectedWorkflow == null)
            {
                return;
            }

            await WorkflowExecutionService.ExecuteWorkflowAsync(selectedWorkflow);
        }

        private static Workflow? FindWorkflow(List<Workflow> workflows, string? name, string? bookmark)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                var chosen = RunSelection.SelectItemInBookmark(
                    workflows,
                    bookmark,
                    w => w.Bookmark,
                    w => w.Name,
                    "workflow to run",
                    "workflows");
                if (chosen == null)
                {
                    UserInterfaceService.ShowWarning("No workflow selected.");
                }

                return chosen;
            }

            var normalizedBookmark = FolderNavigationService.NormalizePath(bookmark);
            var selected = workflows.FirstOrDefault(w =>
                string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    FolderNavigationService.NormalizePath(w.Bookmark),
                    normalizedBookmark,
                    StringComparison.OrdinalIgnoreCase));
            if (selected == null)
            {
                var bookmarkLabel = string.IsNullOrWhiteSpace(bookmark) ? "/" : bookmark;
                UserInterfaceService.ShowWarning($"Workflow '{name}' was not found in bookmark '{bookmarkLabel}'.");
            }

            return selected;
        }
    }
}
