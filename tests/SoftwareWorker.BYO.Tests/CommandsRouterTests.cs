using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;

namespace SoftwareWorker.BYO.Tests;

public sealed class CommandsRouterTests
{
    [Fact]
    public void BuildRootCommand_ShouldContainTheBuiltInTopLevelCommands()
    {
        var root = CommandsRouter.BuildRootCommand();

        var names = root.Subcommands.Select(command => command.Name).ToList();
        Assert.All(["agents", "bookmarks", "configuration", "pipelines", "plugins", "run"], name => Assert.Contains(name, names));
        Assert.All(["alias", "commands", "files", "secrets", "settings", "workflows"], name => Assert.DoesNotContain(name, names));
        var configuration = root.Subcommands.Single(command => command.Name == "configuration").Subcommands.Select(command => command.Name);
        Assert.Equal(["alias", "files", "secrets", "settings"], configuration.Order());
    }

    [Fact]
    public void Route_ShouldRunABuiltInCommand_AndReturnZero()
    {
        using var storage = new TemporaryStorageScope();
        using var console = new ConsoleScope();
        SettingsService.Update("Routed:Key", "value");

        var exitCode = CommandsRouter.Route(["configuration", "settings", "list"]);

        Assert.Equal(0, exitCode);
        Assert.Contains("Routed:Key", console.Output);
    }

    [Fact]
    public void Route_ShouldReturnOne_ForUnknownCommands()
    {
        using var storage = new TemporaryStorageScope();
        using var console = new ConsoleScope();

        var exitCode = CommandsRouter.Route(["no-such-command"]);

        Assert.Equal(1, exitCode);
    }
}
