namespace SoftwareWorker.BYO.SDK.Model.Enums
{
    public enum RunTargetEnum
    {
        Command,
        Workflow,

        /// <summary>
        /// An installed AI agent, found by <c>--bookmark</c> and <c>--name</c> and run over ACP with the options in the
        /// <c>System:Agents:</c> settings.
        /// </summary>
        Agent
    }
}
