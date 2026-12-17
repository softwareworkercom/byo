using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Vault;
using System.Runtime.CompilerServices;

namespace SoftwareWorker.BYO.Tests.Support;

/// <summary>
/// Keeps the test run independent from the plugins installed in the developer's profile.
/// The command scanner loads every assembly under the plugin binaries folder, so a plugin
/// built against another SDK version would otherwise break every test that builds the command tree.
/// It also keeps the run independent from the operating system's credential store, from the developer's own seal and
/// approvals, and from whether an AI agent started the test run.
/// </summary>
internal static class TestEnvironment
{
    public static string PluginsRoot { get; } = Path.Combine(Path.GetTempPath(), "byo-tests", $"plugins-{Guid.NewGuid():N}");

    /// <summary>Where the seal and approvals of tests without their own storage scope go: never the developer's profile.</summary>
    public static string SecretsRoot { get; } = Path.Combine(Path.GetTempPath(), "byo-tests", $"secrets-{Guid.NewGuid():N}");

    /// <summary>The vault every test uses unless it installs its own.</summary>
    public static InMemoryVault Vault { get; } = new();

    [ModuleInitializer]
    internal static void IsolateTheVault()
    {
        // The encryption key lives only in the vault, and the operating system's is not reachable everywhere tests run.
        VaultProvider.Use(Vault);
    }

    [ModuleInitializer]
    internal static void IsolateSecretProtection()
    {
        Directory.CreateDirectory(SecretsRoot);
        SecretSeal.FilePath = Path.Combine(SecretsRoot, "seal.json");
        SecretApprovals.FilePath = Path.Combine(SecretsRoot, "approvals.json");

        // Fast enough to seal in every test that needs to; a real seal uses hundreds of thousands of rounds.
        SecretSeal.Iterations = 1000;

        // An AI coding tool that runs the tests sets its marker in their environment; tests say when they mean an agent.
        AgentContext.MarkerOverride = string.Empty;

        // The test host is not the byo executable, so the relay and broker processes it starts are a different
        // program. Tests that check the caller set their own answer.
        PipePeer.Override = _ => null;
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
