using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Vault;
using System.Runtime.CompilerServices;

namespace SoftwareWorker.BYO.Tests.Support;

/// <summary>
/// Keeps the test run independent from the plugins installed in the developer's profile.
/// The command scanner loads every assembly under the plugin binaries folder, so a plugin
/// built against another SDK version would otherwise break every test that builds the command tree.
/// It also keeps the run independent from the operating system's credential store.
/// </summary>
internal static class TestEnvironment
{
    public static string PluginsRoot { get; } = Path.Combine(Path.GetTempPath(), "byo-tests", $"plugins-{Guid.NewGuid():N}");

    /// <summary>The vault every test uses unless it installs its own.</summary>
    public static InMemoryVault Vault { get; } = new();

    [ModuleInitializer]
    internal static void IsolateTheVault()
    {
        // The encryption key lives only in the vault, and the operating system's is not reachable everywhere tests run.
        VaultProvider.Use(Vault);
    }

    [ModuleInitializer]
    internal static void IsolatePluginDirectories()
    {
        Directory.CreateDirectory(PluginsRoot);
        SystemConstants.PLUGINS_DIRECTORY = PluginsRoot;
        SystemConstants.PLUGINS_PACKAGES_DIRECTORY = Path.Combine(PluginsRoot, "packages");
        SystemConstants.PLUGINS_BINARIES_DIRECTORY = Path.Combine(PluginsRoot, "bin");

        // Debug builds of the CLI also load the plugins built in the local plugins folder; the tests must not.
        CommandsScanner.LocalPluginsDirectory = null;
    }
}
