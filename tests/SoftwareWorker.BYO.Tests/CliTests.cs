using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.Tests.Support;
using System.CommandLine;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SoftwareWorker.BYO.Tests;

public class CliTests
{
    [ModuleInitializer]
    internal static void EnsureCliAssemblyLoaded()
    {
        Assembly.Load("byo");
    }

    [Fact]
    public void BuildFromReflection_ShouldDiscoverCliCommands()
    {
        var commands = CommandsScanner.BuildFromReflection();

        Assert.NotEmpty(commands);
        Assert.Contains(commands, command => command.Name == "commands");
        Assert.All(commands, command =>
        {
            Assert.False(string.IsNullOrWhiteSpace(command.Name));
            Assert.False(string.IsNullOrWhiteSpace(command.Description));
        });
    }

    [Fact]
    public void LoadCommands_ShouldParseAllExecutableCommandsWithBuiltInOptions()
    {
        var commands = CommandsScanner.BuildFromReflection();
        var rootCommand = BuildRootCommand(commands);
        var executableCommands = GetExecutableCommands(commands);

        Assert.NotEmpty(executableCommands);

        foreach (var executableCommand in executableCommands)
        {
            var args = new List<string>(executableCommand.Path);
            args.AddRange(BuildDeclaredParameterArguments(executableCommand.Parameters));
            args.Add("--schedule");
            args.Add("5m");
            args.Add("--async");

            var parseResult = rootCommand.Parse(args.ToArray());
            Assert.Empty(parseResult.Errors);
        }
    }

    [Fact]
    public void Commands_ShouldRejectUnknownOptionByDefault()
    {
        var commands = CommandsScanner.BuildFromReflection();
        var rootCommand = BuildRootCommand(commands);
        var executable = GetExecutableCommands(commands).First();

        var parseResult = rootCommand.Parse([.. executable.Path, "--unknown-option", "value"]);

        Assert.NotEmpty(parseResult.Errors);
    }

    [Fact]
    public void BuildFromReflection_ShouldExposeRunCommandWorkflowAndAgent()
    {
        var commands = CommandsScanner.BuildFromReflection();
        var runCommand = commands.SingleOrDefault(command => command.Name == "run");

        // run only groups its three subcommands; the kind of thing to run is a command, not a --target option.
        Assert.NotNull(runCommand);
        Assert.Null(runCommand!.Handler);
        Assert.Equal(["agent", "command", "workflow"], runCommand.Commands.Select(command => command.Name).Order());

        foreach (var kind in runCommand.Commands)
        {
            Assert.NotNull(kind.Parameters);
            Assert.DoesNotContain(kind.Parameters, parameter => parameter.Name == "target");
            Assert.Contains(kind.Parameters, parameter => parameter.Name == "name");
        }

        // Commands and workflows are found within a bookmark; agent names are unique, so agents are found by name alone.
        var agent = runCommand.Commands.Single(command => command.Name == "agent").Parameters!;
        Assert.DoesNotContain(agent, parameter => parameter.Name == "bookmark");
        Assert.All(["task", "harness", "model"], name => Assert.Contains(agent, parameter => parameter.Name == name));
        // Every agent run names its harness and model; agents carry no default the run falls back to.
        Assert.All(["harness", "model"], name => Assert.True(agent.Single(parameter => parameter.Name == name).IsRequired));
        foreach (var kind in new[] { "command", "workflow" })
        {
            var parameters = runCommand.Commands.Single(command => command.Name == kind).Parameters!;
            Assert.Contains(parameters, parameter => parameter.Name == "bookmark");
            Assert.All(["task", "harness", "model"], name => Assert.DoesNotContain(parameters, parameter => parameter.Name == name));
        }
    }

    [Fact]
    public void BuildFromReflection_ShouldExposePluginsInstallCommand()
    {
        var commands = CommandsScanner.BuildFromReflection();
        var pluginsCommand = commands.SingleOrDefault(command => command.Name == "plugins");

        Assert.NotNull(pluginsCommand);
        Assert.NotEmpty(pluginsCommand!.Commands);

        var installCommand = pluginsCommand.Commands.SingleOrDefault(command => command.Name == "install");
        Assert.NotNull(installCommand);
        Assert.NotNull(installCommand!.Parameters);

        var packageParameter = installCommand.Parameters!.SingleOrDefault(parameter => parameter.Name == "package");
        Assert.NotNull(packageParameter);
        Assert.True(packageParameter!.IsRequired);

        var versionParameter = installCommand.Parameters.SingleOrDefault(parameter => parameter.Name == "version");
        Assert.NotNull(versionParameter);
        Assert.False(versionParameter!.IsRequired);

        // Package sources are configured in settings, not passed per command.
        Assert.DoesNotContain(installCommand.Parameters, parameter => parameter.Name == "source");
    }

    [Fact]
    public void BuildFromReflection_ShouldExposePluginsListCommand()
    {
        var commands = CommandsScanner.BuildFromReflection();
        var pluginsCommand = commands.SingleOrDefault(command => command.Name == "plugins");

        Assert.NotNull(pluginsCommand);
        Assert.NotEmpty(pluginsCommand!.Commands);

        var listCommand = pluginsCommand.Commands.SingleOrDefault(command => command.Name == "list");
        Assert.NotNull(listCommand);
        Assert.NotNull(listCommand!.Parameters);

        Assert.DoesNotContain(listCommand.Parameters ?? [], parameter => parameter.Name == "source");
    }

    [Fact]
    public void BuildFromReflection_ShouldExposePluginsUninstallCommand()
    {
        var commands = CommandsScanner.BuildFromReflection();
        var pluginsCommand = commands.SingleOrDefault(command => command.Name == "plugins");

        Assert.NotNull(pluginsCommand);
        Assert.NotEmpty(pluginsCommand!.Commands);

        var uninstallCommand = pluginsCommand.Commands.SingleOrDefault(command => command.Name == "uninstall");
        Assert.NotNull(uninstallCommand);
        Assert.NotNull(uninstallCommand!.Parameters);

        var packageParameter = uninstallCommand.Parameters!.SingleOrDefault(parameter => parameter.Name == "package");
        Assert.NotNull(packageParameter);
        Assert.True(packageParameter!.IsRequired);

        var versionParameter = uninstallCommand.Parameters.SingleOrDefault(parameter => parameter.Name == "version");
        Assert.NotNull(versionParameter);
        Assert.False(versionParameter!.IsRequired);
    }

    [Fact]
    public void BuildFromReflection_ShouldIncludeHandlersFromPluginsDirectory()
    {
        var originalPluginsDirectory = SystemConstants.PLUGINS_BINARIES_DIRECTORY;
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        var pluginsDirectory = Path.Combine(tempRoot, "plugins");

        Directory.CreateDirectory(pluginsDirectory);

        try
        {
            SystemConstants.PLUGINS_BINARIES_DIRECTORY = pluginsDirectory;

            var sourceAssemblyPath = typeof(CommandsScanner).Assembly.Location;
            var destinationAssemblyPath = Path.Combine(pluginsDirectory, Path.GetFileName(sourceAssemblyPath));
            File.Copy(sourceAssemblyPath, destinationAssemblyPath, overwrite: true);

            var commands = CommandsScanner.BuildFromReflection();

            Assert.Contains(commands, command => command.Name == "plugins");
        }
        finally
        {
            SystemConstants.PLUGINS_BINARIES_DIRECTORY = originalPluginsDirectory;

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public void IsInSupersededPluginVersion_ShouldSkipOlderVersionFoldersOfAPluginPackage()
    {
        var binaries = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"), "bin");
        var packageDirectory = Path.Combine(binaries, "byo.plugin.example");
        var oldAssembly = Path.Combine(packageDirectory, "1.45.0-g380f5eaaaa", "BYO.Plugin.Example.dll");
        var newAssembly = Path.Combine(packageDirectory, "1.46.0-g49271668f6", "BYO.Plugin.Example.dll");
        var looseAssembly = Path.Combine(binaries, "BYO.Plugin.Loose.dll");

        foreach (var file in new[] { oldAssembly, newAssembly, looseAssembly })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, string.Empty);
        }

        // A newer folder without a plugin assembly (a failed or partly removed install) does not count.
        Directory.CreateDirectory(Path.Combine(packageDirectory, "1.47.0"));

        try
        {
            var latest = CommandsScanner.GetLatestPluginVersionDirectories(binaries);

            Assert.Equal(Path.GetDirectoryName(newAssembly), latest[Path.GetFullPath(packageDirectory)]);
            Assert.True(CommandsScanner.IsInSupersededPluginVersion(oldAssembly, binaries, latest));
            Assert.False(CommandsScanner.IsInSupersededPluginVersion(newAssembly, binaries, latest));
            Assert.False(CommandsScanner.IsInSupersededPluginVersion(looseAssembly, binaries, latest));
            Assert.False(CommandsScanner.IsInSupersededPluginVersion(typeof(CommandsScanner).Assembly.Location, binaries, latest));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(binaries)!, true);
        }
    }

    [Fact]
    public void FindLocalPluginAssemblies_ShouldReturnOnlyTheAssembliesThePluginProjectsBuildInTheDebugOutput()
    {
        var localPlugins = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"), "plugins");
        string Output(string plugin, string file, string configuration = "Debug") =>
            Path.Combine(localPlugins, plugin, "bin", configuration, "net10.0", file);

        // A plugin named by its project file, with a dependency and a leftover of an earlier build (a split-off project).
        var example = Output("byo-plugin-example", "BYO.Plugin.Example.dll");
        var dependency = Output("byo-plugin-example", "Newtonsoft.Json.dll");
        var leftover = Output("byo-plugin-example", "BYO.Plugin.Old.dll");
        var releaseBuild = Output("byo-plugin-example", "BYO.Plugin.ReleaseOnly.dll", "Release");
        var intermediate = Path.Combine(localPlugins, "byo-plugin-example", "obj", "Debug", "net10.0", "BYO.Plugin.Intermediate.dll");
        var exampleProject = Path.Combine(localPlugins, "byo-plugin-example", "BYO.Plugin.Example.csproj");

        // A plugin whose project sets its own AssemblyName.
        var renamed = Output("byo-plugin-renamed", "BYO.Plugin.Custom.dll");
        var renamedLeftover = Output("byo-plugin-renamed", "BYO.Plugin.Renamed.dll");
        var renamedProject = Path.Combine(localPlugins, "byo-plugin-renamed", "BYO.Plugin.Renamed.csproj");

        // A legacy project file, whose elements are in the MSBuild namespace.
        var legacy = Output("byo-plugin-legacy", "BYO.Plugin.Legacy.dll");
        var legacyProject = Path.Combine(localPlugins, "byo-plugin-legacy", "LegacyProject.csproj");

        // A folder whose project is not a plugin contributes nothing, not even a plugin assembly left in its output.
        var helper = Output("tools-helper", "Helper.dll");
        var helperLeftover = Output("tools-helper", "BYO.Plugin.Stray.dll");
        var helperProject = Path.Combine(localPlugins, "tools-helper", "Helper.csproj");

        // A folder without a project file contributes every plugin assembly of its output.
        var bare = Output("byo-plugin-bare", "BYO.Plugin.Bare.dll");
        var notBuilt = Path.Combine(localPlugins, "byo-plugin-notbuilt", "BYO.Plugin.NotBuilt.cs");

        foreach (var file in new[]
                 {
                     example, dependency, leftover, releaseBuild, intermediate, exampleProject,
                     renamed, renamedLeftover, renamedProject, legacy, legacyProject,
                     helper, helperLeftover, helperProject, bare, notBuilt
                 })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, string.Empty);
        }

        File.WriteAllText(exampleProject, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        File.WriteAllText(renamedProject, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><AssemblyName>BYO.Plugin.Custom</AssemblyName></PropertyGroup></Project>");
        File.WriteAllText(legacyProject, "<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><PropertyGroup><AssemblyName>BYO.Plugin.Legacy</AssemblyName></PropertyGroup></Project>");
        File.WriteAllText(helperProject, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");

        try
        {
            var assemblies = CommandsScanner.FindLocalPluginAssemblies(localPlugins);

            Assert.Equal(
                new[] { example, renamed, legacy, bare }.Select(Path.GetFullPath).Order(StringComparer.OrdinalIgnoreCase),
                assemblies.Order(StringComparer.OrdinalIgnoreCase));
            Assert.Empty(CommandsScanner.FindLocalPluginAssemblies(Path.Combine(localPlugins, "missing")));
            Assert.Empty(CommandsScanner.FindLocalPluginAssemblies(null));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(localPlugins)!, true);
        }
    }

    [Fact]
    public void BuildFromReflection_WithALocalPluginsFolder_ShouldNeverLoadTheInstalledPlugins()
    {
        var originalBinaries = SystemConstants.PLUGINS_BINARIES_DIRECTORY;
        var originalLocalPlugins = CommandsScanner.LocalPluginsDirectory;
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        var binaries = Path.Combine(tempRoot, "bin");

        // An installed plugin that cannot load, so scanning it prints a warning that names it.
        var installed = Path.Combine(binaries, "byo.plugin.installed", "1.0.0", "BYO.Plugin.Installed.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
        File.WriteAllText(installed, string.Empty);

        try
        {
            SystemConstants.PLUGINS_BINARIES_DIRECTORY = binaries;

            // A Release CLI has no local plugins folder and scans the installed plugins.
            CommandsScanner.LocalPluginsDirectory = null;
            using (var console = new ConsoleScope())
            {
                CommandsScanner.BuildFromReflection();
                Assert.Contains("BYO.Plugin.Installed.dll", console.SystemOutput);
            }

            // A Debug CLI scans its local plugins folder only, even when that folder does not exist.
            CommandsScanner.LocalPluginsDirectory = Path.Combine(tempRoot, "plugins");
            using (var console = new ConsoleScope())
            {
                var commands = CommandsScanner.BuildFromReflection();
                Assert.DoesNotContain("BYO.Plugin.Installed", console.SystemOutput);
                Assert.Contains(commands, command => command.Name == "plugins");
            }
        }
        finally
        {
            SystemConstants.PLUGINS_BINARIES_DIRECTORY = originalBinaries;
            CommandsScanner.LocalPluginsDirectory = originalLocalPlugins;
            Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void RemoveOtherInstalledVersions_ShouldKeepOnlyTheInstalledVersion()
    {
        var originalPluginsDirectory = SystemConstants.PLUGINS_BINARIES_DIRECTORY;
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        var packageDirectory = Path.Combine(tempRoot, "byo.plugin.example");
        Directory.CreateDirectory(Path.Combine(packageDirectory, "1.45.0"));
        Directory.CreateDirectory(Path.Combine(packageDirectory, "1.46.0"));
        File.WriteAllText(Path.Combine(packageDirectory, "1.45.0", "BYO.Plugin.Example.dll"), string.Empty);

        try
        {
            SystemConstants.PLUGINS_BINARIES_DIRECTORY = tempRoot;
            var warnings = new List<string>();

            PluginInstallationService.RemoveOtherInstalledVersions("byo.plugin.example", "1.46.0", warnings);

            Assert.Empty(warnings);
            Assert.False(Directory.Exists(Path.Combine(packageDirectory, "1.45.0")));
            Assert.True(Directory.Exists(Path.Combine(packageDirectory, "1.46.0")));
        }
        finally
        {
            SystemConstants.PLUGINS_BINARIES_DIRECTORY = originalPluginsDirectory;
            Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public async Task EnsureDependencyPackageExtractedAsync_ShouldCreateExtractionFolderBeforeScanningNuspec()
    {
        var originalPackagesDirectory = SystemConstants.PLUGINS_PACKAGES_DIRECTORY;
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        var packageId = "example.plugin";
        var version = "1.2.3+g7360a40ae3";
        var packageRoot = Path.Combine(tempRoot, packageId, version);
        var packageFilePath = Path.Combine(packageRoot, $"{packageId}.{version}.nupkg");

        Directory.CreateDirectory(packageRoot);

        await using (var stream = File.Create(packageFilePath))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("example.plugin.nuspec");
            await using var writer = entry.Open();
            using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                "<package>\n" +
                "  <metadata>\n" +
                "    <id>example.plugin</id>\n" +
                "    <version>1.2.3+g7360a40ae3</version>\n" +
                "  </metadata>\n" +
                "</package>\n"));
            await content.CopyToAsync(writer);
        }

        SystemConstants.PLUGINS_PACKAGES_DIRECTORY = tempRoot;

        try
        {
            var result = await PluginInstallationService.EnsureDependencyPackageExtractedAsync(packageId, version, []);

            Assert.NotNull(result);
            Assert.True(Directory.Exists(Path.Combine(packageRoot, "extracted")));
        }
        finally
        {
            SystemConstants.PLUGINS_PACKAGES_DIRECTORY = originalPackagesDirectory;

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public void GetDependencyAssetFiles_ShouldIncludeRuntimeSpecificManagedAndNativeAssets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        var extractedDirectory = Path.Combine(tempRoot, "extracted");
        var runtimeManagedDirectory = Path.Combine(extractedDirectory, "runtimes", GetCurrentOsRuntimeIdentifier(), "lib", "net8.0");
        var runtimeNativeDirectory = Path.Combine(extractedDirectory, "runtimes", GetCurrentOsRuntimeIdentifier(), "native");

        Directory.CreateDirectory(runtimeManagedDirectory);
        Directory.CreateDirectory(runtimeNativeDirectory);

        try
        {
            var managedAssemblyPath = Path.Combine(runtimeManagedDirectory, "Microsoft.Data.SqlClient.dll");
            var nativeAssemblyPath = Path.Combine(runtimeNativeDirectory, "Microsoft.Data.SqlClient.SNI.dll");
            File.WriteAllText(managedAssemblyPath, string.Empty);
            File.WriteAllText(nativeAssemblyPath, string.Empty);

            var method = typeof(PluginInstallationService).GetMethod(
                "GetDependencyAssetFiles",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method);

            var files = (IReadOnlyCollection<string>)method!.Invoke(null, [extractedDirectory])!;

            Assert.Contains(files, file => string.Equals(file, managedAssemblyPath, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(files, file => string.Equals(file, nativeAssemblyPath, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public void GetDependencyAssetFiles_ShouldPreferRuntimeSpecificManagedAssetOverSameNamedLibPlaceholder()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        var extractedDirectory = Path.Combine(tempRoot, "extracted");
        var libDirectory = Path.Combine(extractedDirectory, "lib", "net9.0");
        var runtimeManagedDirectory = Path.Combine(extractedDirectory, "runtimes", GetCurrentOsRuntimeIdentifier(), "lib", "net9.0");

        Directory.CreateDirectory(libDirectory);
        Directory.CreateDirectory(runtimeManagedDirectory);

        try
        {
            var placeholderAssemblyPath = Path.Combine(libDirectory, "Microsoft.Data.SqlClient.dll");
            var libOnlyAssemblyPath = Path.Combine(libDirectory, "Microsoft.Data.SqlClient.Extensions.dll");
            var runtimeAssemblyPath = Path.Combine(runtimeManagedDirectory, "Microsoft.Data.SqlClient.dll");
            File.WriteAllText(placeholderAssemblyPath, string.Empty);
            File.WriteAllText(libOnlyAssemblyPath, string.Empty);
            File.WriteAllText(runtimeAssemblyPath, string.Empty);

            var method = typeof(PluginInstallationService).GetMethod(
                "GetDependencyAssetFiles",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method);

            var files = (IReadOnlyCollection<string>)method!.Invoke(null, [extractedDirectory])!;

            Assert.Contains(files, file => string.Equals(file, runtimeAssemblyPath, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(files, file => string.Equals(file, libOnlyAssemblyPath, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(files, file => string.Equals(file, placeholderAssemblyPath, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public void GetDependencyAssetFiles_ShouldKeepLibAssetWhenRuntimeAssetTargetsAnotherOs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        var extractedDirectory = Path.Combine(tempRoot, "extracted");
        var libDirectory = Path.Combine(extractedDirectory, "lib", "net9.0");
        var foreignRuntimeIdentifier = OperatingSystem.IsWindows() ? "linux" : "win";
        var foreignRuntimeDirectory = Path.Combine(extractedDirectory, "runtimes", foreignRuntimeIdentifier, "lib", "net9.0");

        Directory.CreateDirectory(libDirectory);
        Directory.CreateDirectory(foreignRuntimeDirectory);

        try
        {
            var libAssemblyPath = Path.Combine(libDirectory, "Sample.dll");
            var foreignAssemblyPath = Path.Combine(foreignRuntimeDirectory, "Sample.dll");
            File.WriteAllText(libAssemblyPath, string.Empty);
            File.WriteAllText(foreignAssemblyPath, string.Empty);

            var method = typeof(PluginInstallationService).GetMethod(
                "GetDependencyAssetFiles",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method);

            var files = (IReadOnlyCollection<string>)method!.Invoke(null, [extractedDirectory])!;

            Assert.Contains(files, file => string.Equals(file, libAssemblyPath, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(files, file => string.Equals(file, foreignAssemblyPath, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    private static string GetCurrentOsRuntimeIdentifier()
    {
        if (OperatingSystem.IsWindows())
        {
            return "win";
        }

        return OperatingSystem.IsMacOS() ? "osx" : "linux";
    }

    [Fact]
    public void ReadPackageDependencies_ShouldPreferNearestSupportedTargetFrameworkGroup()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(tempRoot, "sample.nuspec"),
                """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Sample.Plugin</id>
                    <version>1.0.0</version>
                    <dependencies>
                      <group targetFramework="net8.0">
                        <dependency id="Package.Net8" version="8.0.0" />
                      </group>
                      <group targetFramework="net9.0">
                        <dependency id="Package.Net9" version="9.0.0" />
                      </group>
                      <group targetFramework=".NETStandard2.0">
                        <dependency id="Package.NetStandard" version="2.0.0" />
                      </group>
                    </dependencies>
                  </metadata>
                </package>
                """);

            var readDependenciesMethod = typeof(PluginInstallationService).GetMethod(
                "ReadPackageDependencies",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(readDependenciesMethod);

            var dependencies = (IReadOnlyList<(string Id, string Version)>)readDependenciesMethod!.Invoke(null, [tempRoot])!;

            var dependency = Assert.Single(dependencies);
            Assert.Equal("Package.Net9", dependency.Id);
            Assert.Equal("9.0.0", dependency.Version);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public void PluginAssemblyLoadContext_ShouldResolvePackageAssetsFromCurrentPluginGraphBeforeGlobalCache()
    {
        var originalPluginsDirectory = SystemConstants.PLUGINS_BINARIES_DIRECTORY;
        var originalPackagesDirectory = SystemConstants.PLUGINS_PACKAGES_DIRECTORY;
        var tempRoot = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        var pluginDirectory = Path.Combine(tempRoot, "bin", "plugin.a", "1.0.0");
        var pluginPackageDirectory = Path.Combine(tempRoot, "packages", "plugin.a", "1.0.0", "extracted");
        var scopedDependencyDirectory = Path.Combine(tempRoot, "packages", "dependency.scoped", "1.0.0", "extracted", "lib", "net9.0");
        var unrelatedDependencyDirectory = Path.Combine(tempRoot, "packages", "dependency.unrelated", "1.0.0", "extracted", "lib", "net9.0");

        Directory.CreateDirectory(pluginDirectory);
        Directory.CreateDirectory(pluginPackageDirectory);
        Directory.CreateDirectory(scopedDependencyDirectory);
        Directory.CreateDirectory(unrelatedDependencyDirectory);

        try
        {
            var pluginAssemblyPath = Path.Combine(pluginDirectory, "BYO.Plugin.Sample.dll");
            File.WriteAllText(pluginAssemblyPath, string.Empty);
            File.WriteAllText(
                Path.Combine(pluginPackageDirectory, "plugin.a.nuspec"),
                """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Plugin.A</id>
                    <version>1.0.0</version>
                    <dependencies>
                      <group targetFramework="net9.0">
                        <dependency id="Dependency.Scoped" version="1.0.0" />
                      </group>
                    </dependencies>
                  </metadata>
                </package>
                """);
            File.WriteAllText(
                Path.Combine(tempRoot, "packages", "dependency.scoped", "1.0.0", "extracted", "dependency.scoped.nuspec"),
                """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Dependency.Scoped</id>
                    <version>1.0.0</version>
                  </metadata>
                </package>
                """);
            File.WriteAllText(
                Path.Combine(tempRoot, "packages", "dependency.unrelated", "1.0.0", "extracted", "dependency.unrelated.nuspec"),
                """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Dependency.Unrelated</id>
                    <version>1.0.0</version>
                  </metadata>
                </package>
                """);

            var scopedAssemblyPath = Path.Combine(scopedDependencyDirectory, "Shared.Dependency.dll");
            var unrelatedAssemblyPath = Path.Combine(unrelatedDependencyDirectory, "Shared.Dependency.dll");
            File.WriteAllText(scopedAssemblyPath, string.Empty);
            File.WriteAllText(unrelatedAssemblyPath, string.Empty);

            SystemConstants.PLUGINS_BINARIES_DIRECTORY = Path.Combine(tempRoot, "bin");
            SystemConstants.PLUGINS_PACKAGES_DIRECTORY = Path.Combine(tempRoot, "packages");

            var loadContextType = typeof(CommandsScanner).GetNestedType("PluginAssemblyLoadContext", BindingFlags.NonPublic);
            Assert.NotNull(loadContextType);

            var ctor = loadContextType!.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)]);
            Assert.NotNull(ctor);

            var instance = ctor!.Invoke([pluginAssemblyPath]);
            var resolveMethod = loadContextType.GetMethod("TryResolveFromPluginPackageGraph", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(resolveMethod);

            var resolvedPath = (string?)resolveMethod!.Invoke(instance, ["Shared.Dependency", ".dll"]);

            Assert.Equal(scopedAssemblyPath, resolvedPath, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            SystemConstants.PLUGINS_BINARIES_DIRECTORY = originalPluginsDirectory;
            SystemConstants.PLUGINS_PACKAGES_DIRECTORY = originalPackagesDirectory;

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public void PluginAssemblyLoadContext_ShouldResolveHostByoSdkAssemblyFromDefaultContext()
    {
        var loadContextType = typeof(CommandsScanner).GetNestedType("PluginAssemblyLoadContext", BindingFlags.NonPublic);
        Assert.NotNull(loadContextType);

        var ctor = loadContextType!.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)]);
        Assert.NotNull(ctor);

        var instance = ctor!.Invoke([Path.Combine(Path.GetTempPath(), "byo-plugin-test", "fake-plugin.dll")]);
        var loadMethod = loadContextType.GetMethod("Load", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(loadMethod);

        var result = loadMethod!.Invoke(instance, [new AssemblyName("BYO.SDK")]);
        Assert.NotNull(result);
        Assert.Equal(typeof(SoftwareWorker.BYO.SDK.BaseCommandHandler).Assembly, result);
    }

    [Theory]
    [InlineData("command")]
    [InlineData("workflow")]
    [InlineData("agent")]
    public void RunCommand_ShouldParseEachKindOfThingToRun(string target)
    {
        var commands = CommandsScanner.BuildFromReflection();
        var rootCommand = BuildRootCommand(commands);

        var parseResult = rootCommand.Parse(["run", target]);

        Assert.Empty(parseResult.Errors);
    }

    [Theory]
    [InlineData("command")]
    [InlineData("workflow")]
    public void RunCommand_ShouldParseNameAndBookmarkValues(string target)
    {
        var commands = CommandsScanner.BuildFromReflection();
        var rootCommand = BuildRootCommand(commands);

        var parseResult = rootCommand.Parse(["run", target, "--name", "deploy", "--bookmark", "DevOps/Prod"]);

        Assert.Empty(parseResult.Errors);
    }

    [Theory]
    [InlineData("00:00:05", true, 5)]
    [InlineData("00:00:00.0001", false, 0)]
    [InlineData("00:00:00.001", true, 0)]
    [InlineData("30s", true, 30)]
    [InlineData("5m", true, 300)]
    [InlineData("1h", true, 3600)]
    [InlineData("1d", true, 86400)]
    [InlineData("1w", true, 604800)]
    [InlineData("1mo", true, 2592000)]
    [InlineData("49d", true, 4233600)]
    [InlineData("50d", false, 0)]
    [InlineData("50.00:00:00", false, 0)]
    [InlineData("2147483647mo", false, 0)]
    [InlineData("0s", false, 0)]
    [InlineData("abc", false, 0)]
    [InlineData("", false, 0)]
    public void TryParseScheduleInterval_ShouldValidateAndParseValues(string input, bool expectedSuccess, int expectedSeconds)
    {
        var result = InvokeTryParseScheduleInterval(input);

        Assert.Equal(expectedSuccess, result.Success);
        if (expectedSuccess)
        {
            Assert.Equal(expectedSeconds, (int)result.Interval.TotalSeconds);
        }
    }

    [Fact]
    public void ExtractDynamicParameters_ShouldIgnoreKnownOptionsAndCaptureUnknownOnes()
    {
        var optionsMap = new Dictionary<string, Option<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = new Option<string>("--name")
        };

        var rawTokens = new[]
        {
            "command",
            "--name", "known-value",
            "--schedule", "5m",
            "--async",
            "--custom", "abc",
            "--context:tenant", "prod"
        };

        var dynamicParameters = InvokeExtractDynamicParameters(rawTokens, optionsMap);

        Assert.Equal("abc", dynamicParameters["custom"]);
        Assert.Equal("prod", dynamicParameters["context:tenant"]);
        Assert.DoesNotContain("name", dynamicParameters.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("schedule", dynamicParameters.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("async", dynamicParameters.Keys, StringComparer.OrdinalIgnoreCase);
    }

    private static RootCommand BuildRootCommand(List<CommandDefinition> commands)
    {
        var rootCommand = new RootCommand();
        CommandsBuilder.LoadCommands(rootCommand, commands);
        return rootCommand;
    }

    private static List<ExecutableCommand> GetExecutableCommands(List<CommandDefinition> commands)
    {
        var executableCommands = new List<ExecutableCommand>();
        AddExecutableCommands(executableCommands, [], commands);
        return executableCommands;
    }

    private static void AddExecutableCommands(List<ExecutableCommand> executableCommands, IReadOnlyList<string> parentPath, List<CommandDefinition> commands)
    {
        foreach (var command in commands)
        {
            List<string> path = [.. parentPath, command.Name];
            if (!string.IsNullOrWhiteSpace(command.Handler))
            {
                executableCommands.Add(new ExecutableCommand(path, command.Parameters));
            }

            AddExecutableCommands(executableCommands, path, command.Commands);
        }
    }

    private static IEnumerable<string> BuildDeclaredParameterArguments(IEnumerable<ParameterAttribute>? parameters)
    {
        if (parameters == null)
        {
            yield break;
        }

        foreach (var parameter in parameters)
        {
            yield return $"--{parameter.Name}";
            yield return parameter.DefaultValue?.ToString() ?? "value";
        }
    }

    private static (bool Success, TimeSpan Interval) InvokeTryParseScheduleInterval(string input)
    {
        var method = GetPrivateMethod("TryParseScheduleInterval");
        object[] args = [input, TimeSpan.Zero];
        var success = (bool)method.Invoke(null, args)!;
        return (success, (TimeSpan)args[1]);
    }

    private static Dictionary<string, string> InvokeExtractDynamicParameters(
        IEnumerable<string> rawTokens,
        Dictionary<string, Option<string>> optionsMap)
    {
        var method = GetPrivateMethod("ExtractDynamicParameters");
        var result = method.Invoke(null, [rawTokens, optionsMap]);
        return Assert.IsType<Dictionary<string, string>>(result);
    }

    private static MethodInfo GetPrivateMethod(string name)
    {
        return typeof(CommandsBuilder).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
               ?? throw new InvalidOperationException($"Method {name} not found.");
    }

    private sealed record ExecutableCommand(IReadOnlyList<string> Path, IEnumerable<ParameterAttribute>? Parameters);
}
