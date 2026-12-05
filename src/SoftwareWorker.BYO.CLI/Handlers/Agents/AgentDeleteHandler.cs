using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.CLI.Handlers.Agents
{
    [TrunkCommand("agents", "AI agent management (run agents with 'byo run --target agent')")]
    [BranchCommand("delete", "Delete an AI agent")]
    internal sealed class AgentDeleteHandler : BaseCommandHandler
    {
        public override async Task ExecuteAsync()
        {
            // Plugin agents are removed by uninstalling their plugin, so only installed agents can be picked.
            var agents = AgentService.GetList().Where(agent => agent.Plugin == null).ToList();

            if (agents.Count == 0)
            {
                UserInterfaceService.ShowWarning("No agents found that can be deleted. Use 'byo agents set' to create an agent; agents registered by plugins are removed by uninstalling the plugin.");
                return;
            }

            var selectedAgent = FolderNavigationService.NavigateAndSelect(
                agents,
                agent => agent.Bookmark,
                agent => agent.Name,
                "agent to delete");

            if (selectedAgent == null)
            {
                UserInterfaceService.ShowWarning("No agent selected.");
                return;
            }

            if (!UserInterfaceService.AskYesNo($"Are you sure you want to delete agent '{selectedAgent.Name}'?"))
            {
                UserInterfaceService.ShowWarning("Deletion cancelled.");
                return;
            }

            // Fails, naming them, while other agents extend this one; its skills and MCP servers are never removed.
            AgentService.Delete(selectedAgent.Name);
            UserInterfaceService.ShowGreen($"Agent '{selectedAgent.Name}' deleted successfully.");

            await Task.CompletedTask;
        }
    }
}
