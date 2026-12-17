namespace SoftwareWorker.BYO.SDK.Secrets
{
    /// <summary>
    /// Tells whether an AI agent started this process. It is a fast refusal with a clear message, not a boundary: an
    /// agent can clear the variable, so what must hold against an agent is enforced by approvals and the sealed key.
    /// </summary>
    internal static class AgentContext
    {
        /// <summary>
        /// <c>byo run agent</c> sets this in the agent it starts, so every <c>byo</c> the agent runs inherits it.
        /// </summary>
        public const string Variable = "BYO_AGENT_RUN";

        /// <summary>
        /// <see cref="Variable"/>, and the variables that AI coding tools set in the commands they run: Claude Code
        /// sets <c>CLAUDECODE</c> and Gemini CLI sets <c>GEMINI_CLI</c>.
        /// </summary>
        private static readonly string[] Markers = [Variable, "CLAUDECODE", "GEMINI_CLI"];

        /// <summary>
        /// Test seam: null probes the environment, an empty string means no agent, and any other value is the marker
        /// that was found.
        /// </summary>
        internal static string? MarkerOverride { get; set; }

        /// <summary>The environment variable that shows an agent started this process, or null when there is none.</summary>
        public static string? Marker
        {
            get
            {
                if (MarkerOverride != null)
                {
                    return MarkerOverride.Length == 0 ? null : MarkerOverride;
                }

                return Markers.FirstOrDefault(name => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)));
            }
        }

        public static bool IsAgentRun => Marker != null;
    }
}
