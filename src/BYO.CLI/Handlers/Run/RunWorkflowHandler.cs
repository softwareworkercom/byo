using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Run
{
    /// <summary>
    /// <c>byo run pipeline</c>: finds a pipeline by <c>--folder</c> and <c>--name</c>, or lets the user browse to it,
    /// and runs its steps. Any other <c>--key value</c> pair is a token value.
    /// </summary>
    [AllowDynamicParameters]
    [Command("run", "Run a saved command, pipeline, or AI agent")]
    [Command("pipeline", "Run a pipeline", Level = 2)]
    [Parameter("folder", "Bookmark folder of the pipeline", false, null)]
    [Parameter("name", "Name of the pipeline to run", false, null)]
    internal sealed class RunWorkflowHandler : BaseCommandHandler
    {
        public string? Name { get; set; }
        public string? Folder { get; set; }

        public override async Task ExecuteAsync()
        {
            var workflows = WorkflowService.GetList().ToList();
            if (workflows.Count == 0)
            {
                UserInterfaceService.ShowWarning("No pipelines found. Use 'byo pipelines set' first.");
                return;
            }

            var selectedWorkflow = FindWorkflow(workflows, Name, Folder);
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
                    "pipeline to run",
                    "pipelines");
                if (chosen == null)
                {
                    UserInterfaceService.ShowWarning("No pipeline selected.");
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
                UserInterfaceService.ShowWarning($"Pipeline '{name}' was not found in bookmark '{bookmarkLabel}'.");
            }

            return selected;
        }
    }
}
