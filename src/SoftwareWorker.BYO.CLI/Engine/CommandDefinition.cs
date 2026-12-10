using SoftwareWorker.BYO.SDK.Abstractions.Attributes;

namespace SoftwareWorker.BYO.CLI.Engine
{
    /// <summary>
    /// One level of the command tree that <see cref="CommandsScanner"/> builds from the <see cref="CommandAttribute"/>s of
    /// handlers: a group of commands, a command that runs a handler, or both.
    /// </summary>
    public sealed class CommandDefinition
    {
        public required string Name { get; init; }

        public required string Description { get; init; }

        /// <summary>Full name of the handler type this level runs; null when it only groups commands.</summary>
        public string? Handler { get; set; }

        /// <summary>The parameters the handler declares; null when this level runs no handler.</summary>
        public ParameterAttribute[]? Parameters { get; set; }

        /// <summary>The commands one level down.</summary>
        public List<CommandDefinition> Commands { get; init; } = [];
    }
}
