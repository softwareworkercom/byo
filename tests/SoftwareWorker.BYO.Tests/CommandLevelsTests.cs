using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.Tests.Support;
using System.CommandLine;

namespace SoftwareWorker.BYO.Tests;

/// <summary>
/// A handler declares its command with one [Command] per level, up to five levels deep.
/// </summary>
public sealed class CommandLevelsTests
{
    [Fact]
    public void BuildCommandTree_ShouldNestCommands_UpToFiveLevels()
    {
        var cloud = Assert.Single(CommandsScanner.BuildCommandTree(
            [typeof(SnapshotCreateHandler), typeof(DiskResizeHandler), typeof(DiskShowHandler)]));

        Assert.Equal("cloud", cloud.Name);
        Assert.Null(cloud.Handler);

        var vm = Assert.Single(cloud.Commands);
        Assert.Equal("vm", vm.Name);
        Assert.Equal("Virtual machines", vm.Description);
        Assert.Null(vm.Handler);
        Assert.Null(vm.Parameters);

        var disk = Assert.Single(vm.Commands);
        Assert.Equal("disk", disk.Name);
        Assert.Equal(typeof(DiskShowHandler).FullName, disk.Handler);
        Assert.Equal(["resize", "snapshot"], disk.Commands.Select(command => command.Name));

        var resize = disk.Commands[0];
        Assert.Equal(typeof(DiskResizeHandler).FullName, resize.Handler);
        Assert.Empty(resize.Commands);

        var snapshot = disk.Commands[1];
        Assert.Null(snapshot.Handler);

        var create = Assert.Single(snapshot.Commands);
        Assert.Equal("create", create.Name);
        Assert.Equal("Create a snapshot", create.Description);
        Assert.Equal(typeof(SnapshotCreateHandler).FullName, create.Handler);
        Assert.Equal("name", Assert.Single(create.Parameters!).Name);
        Assert.Empty(create.Commands);
    }

    [Fact]
    public void BuildCommandTree_ShouldRunASingleLevelHandler_AtTheTopCommand_ThatAlsoGroupsOthers()
    {
        var cloud = Assert.Single(CommandsScanner.BuildCommandTree([typeof(CloudHandler), typeof(DiskResizeHandler)]));

        Assert.Equal("cloud", cloud.Name);
        Assert.Equal(typeof(CloudHandler).FullName, cloud.Handler);
        Assert.Equal("vm", Assert.Single(cloud.Commands).Name);
    }

    [Theory]
    [InlineData(typeof(SkippedLevelHandler), "1, 2, 4")]
    [InlineData(typeof(RepeatedLevelHandler), "1, 2, 2")]
    [InlineData(typeof(MissingFirstLevelHandler), "2, 3")]
    [InlineData(typeof(TooDeepHandler), "1, 2, 3, 4, 5, 6")]
    public void BuildCommandTree_ShouldIgnoreHandlers_WhoseLevelsAreInvalid(Type handlerType, string levels)
    {
        using var console = new ConsoleScope(width: 500);

        var commands = CommandsScanner.BuildCommandTree([handlerType, typeof(DiskResizeHandler)]);

        // The valid handler still registers, and nothing of the invalid one does.
        var disk = Assert.Single(Assert.Single(Assert.Single(commands).Commands).Commands);
        Assert.Equal("resize", Assert.Single(disk.Commands).Name);

        Assert.Contains($"Ignored handler {handlerType.FullName}", console.Output);
        Assert.Contains($"[Command] levels are {levels}; they must run from 1 up to at most 5 with no gap or repeat.", console.Output);
    }

    [Fact]
    public void BuildCommandTree_ShouldIgnoreHandlers_WithoutACommandAttribute()
    {
        using var console = new ConsoleScope(width: 500);

        Assert.Empty(CommandsScanner.BuildCommandTree([typeof(EchoHandler)]));
        Assert.Contains($"Ignored handler {typeof(EchoHandler).FullName}: it has no [Command].", console.Output);
    }

    [Fact]
    public void LoadCommands_ShouldParseScannedCommands_AtEveryLevel()
    {
        var root = new RootCommand();
        CommandsBuilder.LoadCommands(root, CommandsScanner.BuildCommandTree(
            [typeof(SnapshotCreateHandler), typeof(DiskResizeHandler), typeof(DiskShowHandler)]));

        Assert.Empty(root.Parse(["cloud", "vm", "disk", "snapshot", "create", "--name", "nightly", "--schedule", "1h"]).Errors);
        Assert.Empty(root.Parse(["cloud", "vm", "disk", "resize", "--async"]).Errors);
        Assert.Empty(root.Parse(["cloud", "vm", "disk"]).Errors);

        // Groups without a handler only lead to the commands under them.
        Assert.NotEmpty(root.Parse(["cloud", "vm"]).Errors);
        Assert.NotEmpty(root.Parse(["cloud", "vm", "disk", "snapshot"]).Errors);
        Assert.NotEmpty(root.Parse(["cloud", "vm", "disk", "snapshot", "create", "extra"]).Errors);
    }

    [Fact]
    public void LoadCommands_ShouldBuildNestedCommands_WithOptionsOnExecutableLevelsOnly()
    {
        var cloud = Assert.Single(BuildNestedRoot().Subcommands);
        var vm = Assert.Single(cloud.Subcommands);
        var disk = Assert.Single(vm.Subcommands);

        Assert.Null(cloud.Action);
        Assert.Empty(cloud.Options);
        Assert.Null(vm.Action);
        Assert.Empty(vm.Options);

        // A level can run a handler and still group commands.
        Assert.NotNull(disk.Action);
        Assert.Equal(["--schedule", "--async"], disk.Options.Select(option => option.Name));
        Assert.Equal(["snapshot", "resize"], disk.Subcommands.Select(command => command.Name));

        var create = Assert.Single(Assert.Single(disk.Subcommands, command => command.Name == "snapshot").Subcommands);
        Assert.Equal(["--name", "--schedule", "--async"], create.Options.Select(option => option.Name));
    }

    [Fact]
    public async Task Invoke_ShouldRunCommandsNestedFiveLevelsDeep()
    {
        using var console = new ConsoleScope();
        EchoHandler.LastInstance = null;

        var exitCode = await BuildNestedRoot()
            .Parse(["cloud", "vm", "disk", "snapshot", "create", "--name", "nightly"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        Assert.Equal("nightly", EchoHandler.LastInstance?.Name);
        Assert.Contains("echo nightly", console.Output);
    }

    [Fact]
    public async Task Invoke_ShouldRunTheHandlerOfALevel_ThatAlsoGroupsCommands()
    {
        using var console = new ConsoleScope();
        DynamicHandler.LastDynamicParameters = null;

        var exitCode = await BuildNestedRoot()
            .Parse(["cloud", "vm", "disk", "--size", "64"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        Assert.Equal("64", DynamicHandler.LastDynamicParameters?["size"]);
        Assert.Contains("dynamic handler ran", console.Output);
    }

    private static RootCommand BuildNestedRoot()
    {
        var cloud = new CommandDefinition
        {
            Name = "cloud",
            Description = "Cloud operations",
            Commands =
            [
                new CommandDefinition
                {
                    Name = "vm",
                    Description = "Virtual machines",
                    Commands =
                    [
                        new CommandDefinition
                        {
                            Name = "disk",
                            Description = "Disks",
                            Handler = typeof(DynamicHandler).FullName,
                            Commands =
                            [
                                new CommandDefinition
                                {
                                    Name = "snapshot",
                                    Description = "Disk snapshots",
                                    Commands =
                                    [
                                        new CommandDefinition
                                        {
                                            Name = "create",
                                            Description = "Create a snapshot",
                                            Handler = typeof(EchoHandler).FullName,
                                            Parameters = [new ParameterAttribute("name", "Name", true, null)]
                                        }
                                    ]
                                },
                                new CommandDefinition { Name = "resize", Description = "Resize a disk", Handler = typeof(ThrowingHandler).FullName }
                            ]
                        }
                    ]
                }
            ]
        };

        var root = new RootCommand();
        CommandsBuilder.LoadCommands(root, [cloud]);
        return root;
    }
}
