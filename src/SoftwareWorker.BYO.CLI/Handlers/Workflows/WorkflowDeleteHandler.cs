using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Workflows
{
    [Command("pipelines", "Pipeline management")]
    [Command("delete", "Delete a pipeline", Level = 2)]
    internal class WorkflowDeleteHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            var workflows = WorkflowService.GetList();

            if (workflows == null || workflows.Count == 0)
            {
                UserInterfaceService.ShowWarning("No pipelines found. Use 'byo pipelines set' to create a pipeline.");
                return;
            }

            var selectedWorkflow = FolderNavigationService.NavigateAndSelect(
                workflows,
                w => w.Bookmark,
                w => w.Name,
                "pipeline to delete");

            if (selectedWorkflow == null)
            {
                UserInterfaceService.ShowWarning("No pipeline selected.");
                return;
            }

            // Confirm deletion
            var confirmed = UserInterfaceService.AskYesNo($"Are you sure you want to delete pipeline '{selectedWorkflow.Name}'?");

            if (!confirmed)
            {
                UserInterfaceService.ShowWarning("Deletion cancelled.");
                return;
            }

            var deleted = WorkflowService.Delete(selectedWorkflow.Name);

            if (deleted)
            {
                UserInterfaceService.ShowGreen($"Pipeline '{selectedWorkflow.Name}' deleted successfully.");
            }
            else
            {
                UserInterfaceService.ShowError($"Failed to delete pipeline '{selectedWorkflow.Name}'.");
            }

            await Task.CompletedTask;
        }
    }
}
