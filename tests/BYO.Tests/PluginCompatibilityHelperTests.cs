using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Helpers;

namespace SoftwareWorker.BYO.Tests;

public class PluginCompatibilityHelperTests
{
    [Fact]
    public void BuildErrorMessage_WithPluginAssembly_ShouldIncludeCliAndPluginSdkVersions()
    {
        var pluginAssembly = typeof(PluginCompatibilityHelperTests).Assembly;

        var message = PluginCompatibilityHelper.BuildErrorMessage(new MissingMethodException("Missing Foo.Bar()"), pluginAssembly);

        Assert.Contains("Error: MissingMethodException: Missing Foo.Bar()", message);
        Assert.Contains("CLI BYO.SDK version: ", message);
        Assert.Contains($"Plugin: {pluginAssembly.GetName().Name} ", message);
        Assert.Contains("Plugin built against BYO.SDK version: ", message);
        Assert.DoesNotContain("version: unknown", message);
    }

    [Fact]
    public void BuildErrorMessage_ForALocalPluginBuild_ShouldSayToRebuildItRatherThanReinstall()
    {
        var pluginAssembly = typeof(PluginCompatibilityHelperTests).Assembly;
        // Make this assembly a local plugin build: its folder's parent is the plugin, inside the local plugins folder.
        var outputDirectory = Path.GetDirectoryName(pluginAssembly.Location)!;
        var pluginDirectory = Path.GetDirectoryName(outputDirectory)!;
        var originalLocalPlugins = CommandsScanner.LocalPluginsDirectory;
        try
        {
            CommandsScanner.LocalPluginsDirectory = Path.GetDirectoryName(pluginDirectory);

            var message = PluginCompatibilityHelper.BuildErrorMessage(new TypeLoadException("Missing type"), pluginAssembly);

            Assert.Contains($"Rebuild it in Debug: dotnet build \"{pluginDirectory}\"", message);
            Assert.DoesNotContain("reinstalling", message);
        }
        finally
        {
            CommandsScanner.LocalPluginsDirectory = originalLocalPlugins;
        }

        Assert.Contains("reinstalling", PluginCompatibilityHelper.BuildErrorMessage(new TypeLoadException("Missing type"), pluginAssembly));
    }

    [Fact]
    public void BuildErrorMessage_WithoutKnownPlugin_ShouldStillIncludeCliSdkVersion()
    {
        var message = PluginCompatibilityHelper.BuildErrorMessage(new TypeLoadException());

        Assert.Contains("CLI BYO.SDK version: ", message);
        Assert.DoesNotContain("Plugin built against", message);
    }
}
