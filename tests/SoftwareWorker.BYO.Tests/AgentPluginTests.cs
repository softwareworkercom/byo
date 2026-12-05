using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Handlers.Agents;
using SoftwareWorker.BYO.CLI.Handlers.Run;
using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.SDK.Abstractions;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Model.Enums;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;

namespace SoftwareWorker.BYO.Tests;

/// <summary>Agents that plugins register through <see cref="IAgentProvider"/>.</summary>
public sealed class AgentPluginTests : IDisposable
{
    private const string Plugin = "BYO.Plugin.Factory";
    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);

    [Fact]
    public void Registered_ShouldBeListedComposedAndTaggedWithTheirPluginWithoutBeingSaved()
    {
        var provider = Register(new Agent
        {
            Name = "triager", Description = "Triages tickets", Bookmark = "Support",
            Runtime = new AgentRuntime { Tool = "claude", Model = "sonnet" }, Instructions = "Label each ticket."
        });

        var listed = Assert.Single(AgentService.GetList());
        Assert.Equal(("triager", Plugin, "Support"), (listed.Name, listed.Plugin, listed.Bookmark));
        Assert.Equal(Plugin, AgentService.GetByName("TRIAGER")!.Plugin);
        var composed = AgentService.Compose("triager");
        Assert.Equal(("claude", "sonnet"), (composed.Runtime!.Tool, composed.Runtime.Model));
        Assert.Equal("Label each ticket.", composed.Lineage[0].Instructions);
        Assert.False(File.Exists(AgentService.AgentsFilePath));

        // Read once per process, and every caller gets its own copy.
        listed.Description = "Changed by a caller";
        Assert.Equal("Triages tickets", AgentService.GetByName("triager")!.Description);
        Assert.Equal(1, provider.Calls);
        AgentService.SetProviders([(Plugin, provider)]);
        AgentService.GetList();
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public void Installed_ShouldOverrideAPluginAgentAndDeletingTheOverrideShouldBringItBack()
    {
        Register(new Agent { Name = "triager", Description = "From the plugin" });

        Assert.Contains(Plugin, Assert.Throws<InvalidOperationException>(() => AgentService.Delete("triager")).Message);

        AgentService.Install(new Agent { Name = "triager", Description = "My own" });
        var overridden = AgentService.GetByName("triager")!;
        Assert.Equal(("My own", null), (overridden.Description, overridden.Plugin));

        AgentService.Install(new Agent { Name = "child", Description = "Extends the override", Extends = "triager" });
        AgentService.Delete("triager");
        Assert.Equal(("From the plugin", Plugin), (AgentService.GetByName("triager")!.Description, AgentService.GetByName("triager")!.Plugin));
        Assert.Equal(["triager", "child"], AgentService.Compose("child").Lineage.Select(agent => agent.Name));
    }

    [Fact]
    public void Installed_ShouldExtendAPluginAgentAndProtectItFromBeingDeleted()
    {
        Register(new Agent { Name = "team-base", Description = "Plugin defaults", Runtime = new AgentRuntime { Tool = "copilot" } });
        AgentService.Install(new Agent { Name = "base-user", Description = "Installed base" });
        Register(
            new Agent { Name = "team-base", Description = "Plugin defaults", Runtime = new AgentRuntime { Tool = "copilot" } },
            new Agent { Name = "plugin-child", Description = "Extends an installed agent", Extends = "base-user" });

        AgentService.Install(new Agent { Name = "reviewer", Description = "Reviewer", Extends = "team-base" });

        Assert.Equal("copilot", AgentService.Compose("reviewer").Runtime!.Tool);
        Assert.Contains("'plugin-child'", Assert.Throws<InvalidOperationException>(() => AgentService.Delete("base-user")).Message);
    }

    [Fact]
    public void Packages_ShouldBeUsedInPlaceFromThePluginFolder()
    {
        var package = Path.Combine(_storage.Root, "plugin-bin", "agents", "architect");
        Directory.CreateDirectory(Path.Combine(package, "playbooks"));
        File.WriteAllText(Path.Combine(package, "architect.md"), "---\nname: architect\ndescription: Designs agents.\n---\nLoad playbooks/build.md.");
        var agent = AgentService.ReadPackage(package);
        agent.Runtime = new AgentRuntime { Tool = "claude" };
        Register(agent);

        var composed = AgentService.Compose("architect");

        Assert.Equal(package, composed.Lineage[0].DirectoryPath);
        Assert.Equal("Designs agents.", composed.Description);
        Assert.False(Directory.Exists(Path.Combine(AgentService.AgentsDirectoryPath, "architect")));
        Assert.Contains($"Hub-and-Spoke package in '{package}'", AgentService.BuildPrompt("Task", composed.Lineage)[0]!["text"]!.GetValue<string>());

        File.Delete(Path.Combine(package, "architect.md"));
        Assert.Contains($"Reinstall plugin '{Plugin}'", Assert.Throws<KeyNotFoundException>(() => AgentService.Compose("architect")).Message);
    }

    [Fact]
    public void Providers_ShouldBeIsolatedSoOneBrokenPluginOrAgentDoesNotHideTheOthers()
    {
        using var console = new ConsoleScope(width: 300);
        AgentService.SetProviders(
        [
            ("BYO.Plugin.Broken", new DelegateProvider(() => throw new InvalidOperationException("provider failed"))),
            ("BYO.Plugin.First", new DelegateProvider(() =>
            [
                new Agent { Name = "Not Valid", Description = "Bad name" },
                new Agent { Name = "unknown-tool", Description = "Bad tool", Runtime = new AgentRuntime { Tool = "windsurf" } },
                new Agent { Name = "shared", Description = "First" }
            ])),
            ("BYO.Plugin.Second", new DelegateProvider(() => [new Agent { Name = "shared", Description = "Second" }, new Agent { Name = "second", Description = "Second" }]))
        ]);

        Assert.Equal(["second", "shared"], AgentService.GetList().Select(agent => agent.Name));
        Assert.Equal(("First", "BYO.Plugin.First"), (AgentService.GetByName("shared")!.Description, AgentService.GetByName("shared")!.Plugin));
        Assert.Contains("'BYO.Plugin.Broken' could not register its agents: provider failed", console.Output);
        Assert.Contains("invalid agent", console.Output);
        Assert.Contains("unknown AI tool 'windsurf'", console.Output);
        Assert.Contains("'BYO.Plugin.First' already registered", console.Output);
    }

    [Fact]
    public void Scanner_ShouldFindConcreteProvidersWithAParameterlessConstructorAndSurviveOnesThatFail()
    {
        using var console = new ConsoleScope(width: 300);
        var types = CommandsScanner.GetAgentProviderTypes(typeof(SampleAgentProvider).Assembly);

        Assert.Contains(typeof(SampleAgentProvider), types);
        Assert.Contains(typeof(ThrowingAgentProvider), types);
        Assert.DoesNotContain(typeof(AbstractAgentProvider), types);
        Assert.DoesNotContain(typeof(ParameterizedAgentProvider), types);

        CommandsScanner.RegisterAgentProviders([typeof(ThrowingAgentProvider), typeof(SampleAgentProvider)]);

        var registered = Assert.Single(AgentService.GetList());
        Assert.Equal(("sample-plugin-agent", typeof(SampleAgentProvider).Assembly.GetName().Name), (registered.Name, registered.Plugin));
        Assert.Contains("Could not create agent provider", console.Output);
    }

    [Fact]
    public async Task Commands_ShouldListAndRunPluginAgentsButNotOfferThemForDeletion()
    {
        using var console = new ConsoleScope(width: 300);
        Register(new Agent
        {
            Name = "triager", Description = "Triages tickets", Bookmark = "Support",
            Runtime = new AgentRuntime { Command = "must-not-launch" }
        });

        await new AgentListHandler().ExecuteAsync();
        Assert.Contains($"Plugin: {Plugin}", console.Output);

        await new AgentDeleteHandler().ExecuteAsync();
        Assert.Contains("No agents found that can be deleted", console.Output);
        Assert.Contains("uninstalling the plugin", console.Output);

        // A missing working directory fails after the plugin agent is found and before anything launches.
        SettingsService.Update("System:Agents:triager:Prompt", "Triage the new tickets.");
        SettingsService.Update("System:Agents:triager:Directory", Path.Combine(_storage.Root, "missing"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(new RunHandler
        {
            Target = RunTargetEnum.Agent, Bookmark = "Support", Name = "triager"
        }.ExecuteAsync);
    }

    [Fact]
    public async Task Plugin_ShouldInstallWithOnlyAnAgentProviderAndRegisterItsPackagedAgent()
    {
        using var console = new ConsoleScope(width: 300);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var root = Path.Combine(Path.GetTempPath(), "byo-agent-plugin", Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "BYO.Plugin.TriageAgents");
        var feed = Path.Combine(root, "feed");
        var originalBinaries = SystemConstants.PLUGINS_BINARIES_DIRECTORY;
        var originalPackages = SystemConstants.PLUGINS_PACKAGES_DIRECTORY;
        try
        {
            // The plugin exactly as the guide in docs/building-an-agent-plugin.md builds it, without any command handler.
            Directory.CreateDirectory(Path.Combine(project, "agents", "ticket-triager", "playbooks"));
            File.WriteAllText(Path.Combine(project, "BYO.Plugin.TriageAgents.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <AssemblyName>BYO.Plugin.TriageAgents</AssemblyName>
                    <PackageId>BYO.Plugin.TriageAgents</PackageId>
                    <Version>1.0.0</Version>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="BYO.SDK" HintPath="{typeof(AgentService).Assembly.Location}" Private="false" />
                    <None Include="agents\**\*" CopyToOutputDirectory="PreserveNewest" Pack="true" PackagePath="lib\net10.0\agents" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(project, "TriageAgents.cs"), """
                using SoftwareWorker.BYO.SDK.Abstractions;
                using SoftwareWorker.BYO.SDK.Model;
                using SoftwareWorker.BYO.SDK.Services;

                namespace BYO.Plugin.TriageAgents;

                public sealed class TriageAgents : IAgentProvider
                {
                    public IEnumerable<Agent> GetAgents()
                    {
                        var folder = Path.GetDirectoryName(typeof(TriageAgents).Assembly.Location)!;
                        var triager = AgentService.ReadPackage(Path.Combine(folder, "agents", "ticket-triager"));
                        triager.Bookmark = "Support";
                        triager.Runtime = new AgentRuntime { Tool = "claude" };
                        yield return triager;
                    }
                }
                """);
            File.WriteAllText(Path.Combine(project, "agents", "ticket-triager", "ticket-triager.md"),
                "---\nname: ticket-triager\ndescription: Triages new tickets.\n---\n# Triage\n\nLoad `playbooks/triage.md`.\n");
            File.WriteAllText(Path.Combine(project, "agents", "ticket-triager", "playbooks", "triage.md"), "Label each ticket.");
            await RunDotnetAsync(project, timeout.Token, "pack", "-c", "Release", "-o", feed, "--nologo");

            SystemConstants.PLUGINS_BINARIES_DIRECTORY = Path.Combine(root, "plugins", "bin");
            SystemConstants.PLUGINS_PACKAGES_DIRECTORY = Path.Combine(root, "plugins", "packages");
            var result = await PluginInstallationService.InstallPluginAsync("BYO.Plugin.TriageAgents", null,
                [new SoftwareWorker.BYO.CLI.Integrations.NuGet.LocalFolderPackageSource("test", feed)]);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Contains("BYO.Plugin.TriageAgents.TriageAgents (agent provider)", result.Handlers);
            var installed = Path.Combine(SystemConstants.PLUGINS_BINARIES_DIRECTORY, "byo.plugin.triageagents", "1.0.0");
            Assert.True(File.Exists(Path.Combine(installed, "agents", "ticket-triager", "playbooks", "triage.md")));

            // Startup scans the plugin, as every byo command does, and registers its agents.
            CommandsScanner.BuildFromReflection();
            var agent = AgentService.GetByName("ticket-triager")!;
            Assert.Equal(("BYO.Plugin.TriageAgents", "Support"), (agent.Plugin, agent.Bookmark));
            // The package is used in place beside the plugin assembly. This process loaded the assembly from the extracted
            // package while validating the install, so that copy is used here; a later byo process loads it from bin.
            Assert.EndsWith(Path.Combine("agents", "ticket-triager"), agent.DirectoryPath);
            Assert.True(File.Exists(Path.Combine(agent.DirectoryPath!, "ticket-triager.md")));
            var composed = AgentService.Compose("ticket-triager");
            Assert.Equal("claude", composed.Runtime!.Tool);
            Assert.StartsWith("# Triage", composed.Lineage[0].Instructions);
        }
        finally
        {
            SystemConstants.PLUGINS_BINARIES_DIRECTORY = originalBinaries;
            SystemConstants.PLUGINS_PACKAGES_DIRECTORY = originalPackages;
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The plugin assembly stays loaded for the rest of the test run.
            }
        }
    }

    private static async Task RunDotnetAsync(string directory, CancellationToken cancellationToken, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        Assert.True(process.ExitCode == 0, await output + await error);
    }

    private static DelegateProvider Register(params Agent[] agents)
    {
        var provider = new DelegateProvider(() => agents);
        AgentService.SetProviders([(Plugin, provider)]);
        return provider;
    }

    private sealed class DelegateProvider(Func<IEnumerable<Agent>> agents) : IAgentProvider
    {
        public int Calls { get; private set; }

        public IEnumerable<Agent> GetAgents()
        {
            Calls++;
            return agents();
        }
    }

    public void Dispose() => _storage.Dispose();
}

// Provider shapes for the scanner tests. This assembly is not a BYO.Plugin.* assembly, so a real scan never registers them.

public sealed class SampleAgentProvider : IAgentProvider
{
    public IEnumerable<Agent> GetAgents() => [new Agent { Name = "sample-plugin-agent", Description = "Registered by a sample provider" }];
}

public sealed class ThrowingAgentProvider : IAgentProvider
{
    public ThrowingAgentProvider() => throw new InvalidOperationException("constructor failed");

    public IEnumerable<Agent> GetAgents() => [];
}

public abstract class AbstractAgentProvider : IAgentProvider
{
    public abstract IEnumerable<Agent> GetAgents();
}

public sealed class ParameterizedAgentProvider(string name) : IAgentProvider
{
    public IEnumerable<Agent> GetAgents() => [new Agent { Name = name, Description = "Never registered" }];
}
