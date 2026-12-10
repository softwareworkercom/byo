namespace SoftwareWorker.BYO.SDK.Abstractions.Attributes
{
    /// <summary>
    /// Marks a command handler with one level of its command. Repeat it with <see cref="Level"/> 2, 3, 4 and 5 for a
    /// command up to five levels deep; the handler runs at the deepest level it declares, and handlers that share the
    /// start of their path share those levels as groups. A handler's levels are its own: a derived class does not inherit
    /// them.
    /// </summary>
    /// <example>
    /// <code>
    /// [Command("cloud", "Cloud operations")]
    /// [Command("vm", "Virtual machines", Level = 2)]
    /// [Command("disk", "Disks", Level = 3)]
    /// [Command("snapshot", "Disk snapshots", Level = 4)]
    /// [Command("create", "Create a snapshot", Level = 5)]   // byo cloud vm disk snapshot create
    /// </code>
    /// </example>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public class CommandAttribute : Attribute
    {
        /// <summary>The level of the top command, right under <c>byo</c>.</summary>
        public const int FirstLevel = 1;

        /// <summary>The deepest level a command can take.</summary>
        public const int LastLevel = 5;

        /// <summary>
        /// Command name at this level (e.g., "jira", "issue", "create")
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Description shown in help and in the interactive shell's completion menu
        /// </summary>
        public string Description { get; }

        /// <summary>
        /// Position of this command in the path: 1 (the default) is the top command, right under <c>byo</c>, and each
        /// level below it is one more, up to 5. The levels of one handler must run from 1 with no gap, each once.
        /// </summary>
        public int Level { get; set; } = FirstLevel;

        public CommandAttribute(
            string Name,
            string Description)
        {
            this.Name = Name;
            this.Description = Description;
        }
    }
}
