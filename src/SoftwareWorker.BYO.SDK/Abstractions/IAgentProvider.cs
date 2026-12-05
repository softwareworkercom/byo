using SoftwareWorker.BYO.SDK.Model;

namespace SoftwareWorker.BYO.SDK.Abstractions
{
    /// <summary>
    /// Registers a plugin's AI agents with BYO. Implement it on a public class with a parameterless constructor in a
    /// <c>BYO.Plugin.*</c> assembly; BYO finds it the way it finds command handlers, with no registration call.
    /// </summary>
    /// <remarks>
    /// Registered agents exist while the plugin is installed and are never written to agents.json. They appear in
    /// <c>byo agents list</c> and run with <c>byo run --target agent</c> like installed agents. An agent installed with the
    /// same name, by the user or with <see cref="Services.AgentService.Install"/>, takes precedence, which is how users
    /// customise a plugin's agent. <see cref="GetAgents"/> is called once per process, when agents are first needed.
    /// </remarks>
    public interface IAgentProvider
    {
        /// <summary>
        /// The agents to register. Return plain definitions, or Hub-and-Spoke packages shipped with the plugin and read with
        /// <see cref="Services.AgentService.ReadPackage"/>, whose folder is used in place rather than copied. Agents that fail
        /// validation are skipped with a warning.
        /// </summary>
        IEnumerable<Agent> GetAgents();
    }
}
