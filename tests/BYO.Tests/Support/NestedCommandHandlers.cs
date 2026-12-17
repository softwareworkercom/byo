using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;

namespace SoftwareWorker.BYO.Tests.Support;

// These handlers are abstract so the command scanner's assembly scan, which only takes concrete handlers, never registers
// them as real CLI commands; the command level tests pass them to CommandsScanner.BuildCommandTree directly.

// byo cloud vm disk snapshot create: five levels.
[Command("cloud", "Cloud operations")]
[Command("vm", "Virtual machines", Level = 2)]
[Command("disk", "Disks", Level = 3)]
[Command("snapshot", "Disk snapshots", Level = 4)]
[Command("create", "Create a snapshot", Level = 5)]
[Parameter("name", "Snapshot name", true, null)]
public abstract class SnapshotCreateHandler : BaseCommandHandler;

// byo cloud vm disk resize: four levels, declared out of order.
[Command("disk", "Disks", Level = 3)]
[Command("resize", "Resize a disk", Level = 4)]
[Command("cloud", "Cloud operations")]
[Command("vm", "Virtual machines", Level = 2)]
public abstract class DiskResizeHandler : BaseCommandHandler;

// byo cloud vm disk: a level that runs a handler and also groups the commands above.
[Command("cloud", "Cloud operations")]
[Command("vm", "Virtual machines", Level = 2)]
[Command("disk", "Disks", Level = 3)]
public abstract class DiskShowHandler : BaseCommandHandler;

// byo cloud: a single level.
[Command("cloud", "Cloud operations")]
public abstract class CloudHandler : BaseCommandHandler;

[Command("cloud", "Cloud operations")]
[Command("vm", "Virtual machines", Level = 2)]
[Command("snapshot", "Disk snapshots", Level = 4)]
public abstract class SkippedLevelHandler : BaseCommandHandler;

[Command("cloud", "Cloud operations")]
[Command("vm", "Virtual machines", Level = 2)]
[Command("disk", "Disks", Level = 2)]
public abstract class RepeatedLevelHandler : BaseCommandHandler;

[Command("vm", "Virtual machines", Level = 2)]
[Command("disk", "Disks", Level = 3)]
public abstract class MissingFirstLevelHandler : BaseCommandHandler;

// Six levels: one more than a command can have.
[Command("cloud", "Cloud operations")]
[Command("vm", "Virtual machines", Level = 2)]
[Command("disk", "Disks", Level = 3)]
[Command("snapshot", "Disk snapshots", Level = 4)]
[Command("copy", "Snapshot copies", Level = 5)]
[Command("create", "Create a copy", Level = 6)]
public abstract class TooDeepHandler : BaseCommandHandler;
