using SoftwareWorker.BYO.SDK.Abstractions;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.CLI.Helpers;
using SoftwareWorker.BYO.CLI.Service;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Xml;
using System.Xml.Linq;

namespace SoftwareWorker.BYO.CLI.Engine
{
    /// <summary>
    /// Builds CliCommands structure from handler classes decorated with attributes
    /// </summary>
    public static class CommandsScanner
    {
        // The handler types found by the last scan, by full name. Commands run these exact types: a plugin assembly can
        // be loaded more than once (an older version still loaded in this process), and a lookup by assembly name would
        // run whichever copy happened to load first.
        private static volatile IReadOnlyDictionary<string, Type> _scannedHandlerTypes = new Dictionary<string, Type>(StringComparer.Ordinal);

        /// <summary>
        /// Returns the handler type the last scan found under <paramref name="fullName"/>, or null when it found none.
        /// </summary>
        internal static Type? FindScannedHandlerType(string fullName)
        {
            return _scannedHandlerTypes.TryGetValue(fullName, out var handlerType) ? handlerType : null;
        }

        /// <summary>
        /// Scans assemblies and builds the command tree from handlers decorated with CommandAttribute
        /// </summary>
        /// <returns>The top-level commands, each with the commands under it</returns>
        public static List<CommandDefinition> BuildFromReflection()
        {
            // Get all handler types from module assemblies, and the agent providers plugins ship alongside them
            var agentProviderTypes = new List<Type>();
            var handlerTypes = FindAllHandlerTypes(agentProviderTypes);
            RegisterAgentProviders(agentProviderTypes);

            var scannedHandlerTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
            foreach (var handlerType in handlerTypes)
            {
                if (handlerType.FullName != null)
                {
                    scannedHandlerTypes.TryAdd(handlerType.FullName, handlerType);
                }
            }

            _scannedHandlerTypes = scannedHandlerTypes;

            return BuildCommandTree(handlerTypes);
        }

        /// <summary>
        /// Builds the command tree from handler types decorated with <see cref="CommandAttribute"/>. Each handler declares
        /// one path of up to <see cref="CommandAttribute.LastLevel"/> levels (see <see cref="TryGetCommandPath"/>) and runs
        /// at its last level; handlers that share the start of a path share those groups. A handler whose path is invalid is
        /// left out with a warning.
        /// </summary>
        internal static List<CommandDefinition> BuildCommandTree(IEnumerable<Type> handlerTypes)
        {
            var commands = new List<CommandDefinition>();

            foreach (var handlerType in handlerTypes)
            {
                if (!TryGetCommandPath(handlerType, out var path, out var error))
                {
                    UserInterfaceService.ShowWarning($"Warning: Ignored handler {handlerType.FullName}: {error}");
                    continue;
                }

                // A group keeps the description of the first handler that declares it.
                var command = GetOrAddCommand(commands, path[0]);
                foreach (var level in path.Skip(1))
                {
                    command = GetOrAddCommand(command.Commands, level);
                }

                command.Handler = handlerType.FullName;
                command.Parameters = handlerType.GetCustomAttributes<ParameterAttribute>().ToArray();
            }

            SortByName(commands);
            return commands;
        }

        /// <summary>
        /// Reads the command path a handler declares: its <see cref="CommandAttribute"/>s in level order. The levels must
        /// run 1, 2, 3 and so on with no gap or repeat, up to <see cref="CommandAttribute.LastLevel"/>.
        /// </summary>
        private static bool TryGetCommandPath(Type handlerType, out List<CommandAttribute> path, out string? error)
        {
            path = [];

            try
            {
                var commands = handlerType.GetCustomAttributes<CommandAttribute>().OrderBy(command => command.Level).ToList();
                if (commands.Count == 0)
                {
                    error = "it has no [Command].";
                    return false;
                }

                var levels = commands.Select(command => command.Level).ToList();
                if (commands.Count > CommandAttribute.LastLevel ||
                    !levels.SequenceEqual(Enumerable.Range(CommandAttribute.FirstLevel, commands.Count)))
                {
                    error = $"its [Command] levels are {string.Join(", ", levels)}; they must run from " +
                        $"{CommandAttribute.FirstLevel} up to at most {CommandAttribute.LastLevel} with no gap or repeat.";
                    return false;
                }

                path = commands;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                // Attributes that cannot be read, such as ones from a newer BYO.SDK, cost this handler only, not the CLI.
                error = $"its command attributes could not be read: {ex.Message}";
                return false;
            }
        }

        private static CommandDefinition GetOrAddCommand(List<CommandDefinition> commands, CommandAttribute level)
        {
            var command = commands.FirstOrDefault(existing => existing.Name == level.Name);
            if (command == null)
            {
                command = new CommandDefinition { Name = level.Name, Description = level.Description };
                commands.Add(command);
            }

            return command;
        }

        private static void SortByName(List<CommandDefinition> commands)
        {
            commands.Sort((left, right) => Comparer<string>.Default.Compare(left.Name, right.Name));

            foreach (var command in commands)
            {
                SortByName(command.Commands);
            }
        }

        /// <summary>
        /// Finds all types that implement ICommandHandler in all application assemblies
        /// </summary>
        private static List<Type> FindAllHandlerTypes(List<Type> agentProviderTypes)
        {
            var handlerTypes = new List<Type>();
            var processedAssemblyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pluginLoadContexts = new Dictionary<string, PluginAssemblyLoadContext>(StringComparer.OrdinalIgnoreCase);

            // Debug builds load only the plugins built in the local plugins folder (see LocalPluginsDirectory), never the
            // installed ones, so a debug run always uses your builds and an installed plugin cannot get in the way.
            var loadInstalledPlugins = LocalPluginsDirectory == null;
            var localPluginAssemblies = FindLocalPluginAssemblies(LocalPluginsDirectory);

            // Only the newest installed version of each plugin package contributes commands. An older version folder is
            // left behind when it could not be removed, and an upgrade made from the interactive shell leaves the old
            // assembly loaded in this process; neither must shadow the new version.
            var latestPluginVersionDirectories = loadInstalledPlugins
                ? GetLatestPluginVersionDirectories(SystemConstants.PLUGINS_BINARIES_DIRECTORY)
                : new Dictionary<string, string>();

            // 1) Inspect assemblies already loaded into the current AppDomain first.
            //    This is essential for single-file publishes, where the managed
            //    assemblies (including the built-in handlers) are embedded in the host
            //    and do NOT exist as standalone *.dll files on disk, so the directory
            //    scan below cannot find them.
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic)
                {
                    continue;
                }

                var assemblyPath = assembly.Location;
                if (string.IsNullOrWhiteSpace(assemblyPath))
                {
                    // Assemblies without a physical path can still contribute handlers; keep them
                    // unique by simple name so we do not re-scan the same loaded assembly again.
                    var name = assembly.GetName().Name;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (!processedAssemblyPaths.Add(name))
                    {
                        continue;
                    }
                }
                else
                {
                    var normalizedPath = Path.GetFullPath(assemblyPath);
                    if (!processedAssemblyPaths.Add(normalizedPath))
                    {
                        continue;
                    }

                    // An installed plugin can already be loaded here, by an install made from the interactive shell.
                    if ((!loadInstalledPlugins && IsInstalledPluginAssembly(normalizedPath)) ||
                        IsInSupersededPluginVersion(normalizedPath, SystemConstants.PLUGINS_BINARIES_DIRECTORY, latestPluginVersionDirectories))
                    {
                        continue;
                    }
                }

                handlerTypes.AddRange(GetHandlerTypesFromAssembly(assembly));
                if (IsPluginAssembly(assembly))
                {
                    agentProviderTypes.AddRange(GetAgentProviderTypes(assembly));
                }
            }

            // 2) Scan installed plugin folders (or, in Debug, the local plugin builds) for assemblies that are not yet loaded.
            //    The current AppDomain already covers the host CLI/BYO assemblies, and recursively
            //    walking AppContext.BaseDirectory pulls in unrelated package/runtime assets
            //    (including native DLLs under runtimes/*/native) that are not command handlers.
            var assemblyDirectories = new List<string>();

            if (loadInstalledPlugins && Directory.Exists(SystemConstants.PLUGINS_BINARIES_DIRECTORY))
            {
                assemblyDirectories.AddRange(Directory
                    .GetDirectories(SystemConstants.PLUGINS_BINARIES_DIRECTORY, "*", SearchOption.AllDirectories)
                    .Prepend(SystemConstants.PLUGINS_BINARIES_DIRECTORY));
            }

            var dllFiles = assemblyDirectories
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(Directory.Exists)
                .SelectMany(directory => Directory.EnumerateFiles(directory, "*.dll", SearchOption.AllDirectories))
                .Select(path => Path.GetFullPath(path))
                .Concat(localPluginAssemblies)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var dllFile in dllFiles)
            {
                try
                {
                    if (!processedAssemblyPaths.Add(dllFile))
                    {
                        continue;
                    }

                    if (IsPluginDependencyAssemblyToSkip(dllFile) ||
                        IsInSupersededPluginVersion(dllFile, SystemConstants.PLUGINS_BINARIES_DIRECTORY, latestPluginVersionDirectories))
                    {
                        continue;
                    }

                    var assembly = LoadAssemblyForScan(dllFile, pluginLoadContexts);
                    var types = GetHandlerTypesFromAssembly(assembly);
                    handlerTypes.AddRange(types);
                    agentProviderTypes.AddRange(GetAgentProviderTypes(assembly));
                }
                catch (Exception ex)
                {
                    // Log but continue - some assemblies might not load
                    Console.WriteLine($"Warning: Could not load assembly {Path.GetFileName(dllFile)}: {ex.Message}");
                }
            }

            return handlerTypes;
        }

        private static Assembly LoadAssemblyForScan(
            string dllFile,
            IDictionary<string, PluginAssemblyLoadContext> pluginLoadContexts)
        {
            // Installed and local plugins both load in their own isolated context, which resolves the plugin's
            // dependencies from its own folder.
            if (!dllFile.StartsWith(SystemConstants.PLUGINS_BINARIES_DIRECTORY, StringComparison.OrdinalIgnoreCase) &&
                !IsLocalPluginAssembly(dllFile))
            {
                return Assembly.LoadFrom(dllFile);
            }

            var pluginDirectory = Path.GetDirectoryName(dllFile);
            if (string.IsNullOrWhiteSpace(pluginDirectory))
            {
                return Assembly.LoadFrom(dllFile);
            }

            if (!pluginLoadContexts.TryGetValue(pluginDirectory, out var loadContext))
            {
                loadContext = new PluginAssemblyLoadContext(dllFile);
                pluginLoadContexts[pluginDirectory] = loadContext;
            }

            return loadContext.LoadPluginAssembly(dllFile);
        }

        private const string PluginAssemblyPrefix = "BYO.Plugin.";

        /// <summary>Assembly metadata key the project file sets in Debug builds only: the folder holding the local plugins.</summary>
        private const string LocalPluginsDirectoryMetadataKey = "LocalPluginsDirectory";

        /// <summary>
        /// The folder of local plugins the scan loads instead of the installed plugins, or null to load the installed
        /// plugins. It starts as the folder the project file embeds in Debug builds only (see the CLI project file), so a
        /// Debug build loads local plugins only, and none when the folder is missing, while Release builds load installed
        /// plugins only. Tests set it to null to stay independent from the developer's checkout.
        /// </summary>
        internal static string? LocalPluginsDirectory { get; set; } = ReadLocalPluginsDirectorySetting();

        private static string? ReadLocalPluginsDirectorySetting()
        {
            var directory = typeof(CommandsScanner).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == LocalPluginsDirectoryMetadataKey)?.Value;

            return string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory);
        }

        /// <summary>
        /// The plugin assemblies built in <paramref name="localPluginsDirectory"/>: for each plugin folder in it, the
        /// <c>BYO.Plugin.*</c> assemblies its project files produce (the project's AssemblyName, else the project file
        /// name), taken from its <c>bin/Debug/&lt;tfm&gt;</c> output. Other <c>BYO.Plugin.*.dll</c> files there are
        /// leftovers of earlier builds (a plugin that was split or merged keeps the old assembly, which would register its
        /// commands twice), so they are ignored; a folder without a project file contributes every <c>BYO.Plugin.*.dll</c>
        /// of its output. When more than one target framework was built, the most recently built copy of an assembly wins.
        /// </summary>
        internal static IReadOnlyList<string> FindLocalPluginAssemblies(string? localPluginsDirectory)
        {
            var assemblies = new List<string>();
            if (string.IsNullOrWhiteSpace(localPluginsDirectory) || !Directory.Exists(localPluginsDirectory))
            {
                return assemblies;
            }

            foreach (var pluginDirectory in Directory.GetDirectories(localPluginsDirectory))
            {
                try
                {
                    var outputDirectory = Path.Combine(pluginDirectory, "bin", "Debug");
                    if (!Directory.Exists(outputDirectory))
                    {
                        continue;
                    }

                    var pluginAssemblyNames = GetProducedAssemblyNames(pluginDirectory)?
                        .Where(name => name.StartsWith(PluginAssemblyPrefix, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    assemblies.AddRange(Directory.GetDirectories(outputDirectory)
                        .SelectMany(directory => pluginAssemblyNames == null
                            ? Directory.EnumerateFiles(directory, $"{PluginAssemblyPrefix}*.dll", SearchOption.TopDirectoryOnly)
                            : pluginAssemblyNames.Select(name => Path.Combine(directory, $"{name}.dll")).Where(File.Exists))
                        .GroupBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                        .Select(group => group.OrderByDescending(path => File.GetLastWriteTimeUtc(path)).First())
                        .Select(path => Path.GetFullPath(path)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An unreadable plugin folder: leave it out.
                }
            }

            return assemblies;
        }

        /// <summary>
        /// The assembly names the project files directly in <paramref name="pluginDirectory"/> build: their AssemblyName
        /// property when it is a plain value, else the project file name. Null when the folder has no project file.
        /// </summary>
        private static List<string>? GetProducedAssemblyNames(string pluginDirectory)
        {
            var projectFiles = Directory.GetFiles(pluginDirectory, "*.csproj", SearchOption.TopDirectoryOnly);
            if (projectFiles.Length == 0)
            {
                return null;
            }

            var names = new List<string>();
            foreach (var projectFile in projectFiles)
            {
                string? assemblyName = null;
                try
                {
                    // Matched by local name, so project files in the legacy MSBuild namespace are read too.
                    assemblyName = XDocument.Load(projectFile)
                        .Descendants()
                        .Where(element => element.Name.LocalName == "AssemblyName")
                        .Select(element => element.Value.Trim())
                        .FirstOrDefault(value => value.Length > 0 && !value.Contains("$(", StringComparison.Ordinal));
                }
                catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
                {
                    // An unreadable project file: fall back to its file name.
                }

                names.Add(assemblyName ?? Path.GetFileNameWithoutExtension(projectFile));
            }

            return names;
        }

        /// <summary>
        /// The local plugin folder (a folder directly inside <see cref="LocalPluginsDirectory"/>) that
        /// <paramref name="assemblyPath"/> was built in, or null when the assembly is not a local plugin build.
        /// </summary>
        internal static string? GetLocalPluginDirectory(string assemblyPath)
        {
            var localPluginsDirectory = LocalPluginsDirectory;
            if (localPluginsDirectory == null || string.IsNullOrWhiteSpace(assemblyPath))
            {
                return null;
            }

            var relativePath = Path.GetRelativePath(localPluginsDirectory, assemblyPath);
            if (Path.IsPathRooted(relativePath) || relativePath.StartsWith("..", StringComparison.Ordinal))
            {
                return null;
            }

            var pluginFolder = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], 2)[0];
            return Path.Combine(localPluginsDirectory, pluginFolder);
        }

        private static bool IsLocalPluginAssembly(string assemblyPath) => GetLocalPluginDirectory(assemblyPath) != null;

        private static bool IsInstalledPluginAssembly(string assemblyPath) =>
            assemblyPath.StartsWith(SystemConstants.PLUGINS_BINARIES_DIRECTORY, StringComparison.OrdinalIgnoreCase);

        private static bool IsPluginAssembly(Assembly assembly) =>
            assembly.GetName().Name?.StartsWith(PluginAssemblyPrefix, StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>
        /// The concrete <see cref="IAgentProvider"/> types with a parameterless constructor in <paramref name="assembly"/>.
        /// Types that fail to load are skipped; the handler scan of the same assembly reports them.
        /// </summary>
        internal static IReadOnlyList<Type> GetAgentProviderTypes(Assembly assembly)
        {
            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                types = exception.Types;
            }
            catch (Exception)
            {
                return [];
            }

            return types
                .Where(type => type is { IsClass: true, IsAbstract: false }
                    && typeof(IAgentProvider).IsAssignableFrom(type)
                    && type.GetConstructor(Type.EmptyTypes) != null)
                .Select(type => type!)
                .ToArray();
        }

        /// <summary>Creates each plugin's agent providers and hands them to the SDK, which reads their agents when first needed.</summary>
        internal static void RegisterAgentProviders(IEnumerable<Type> providerTypes)
        {
            var providers = new List<(string Plugin, IAgentProvider Provider)>();
            foreach (var type in providerTypes)
            {
                try
                {
                    providers.Add((type.Assembly.GetName().Name ?? type.Assembly.FullName ?? type.FullName!, (IAgentProvider)Activator.CreateInstance(type)!));
                }
                catch (Exception exception)
                {
                    UserInterfaceService.ShowWarning($"Warning: Could not create agent provider {type.FullName}: {exception.InnerException?.Message ?? exception.Message}");
                }
            }

            AgentService.SetProviders(providers);
        }

        private static bool IsPluginDependencyAssemblyToSkip(string dllFile)
        {
            if (!dllFile.StartsWith(SystemConstants.PLUGINS_BINARIES_DIRECTORY, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var fileName = Path.GetFileNameWithoutExtension(dllFile);

            // Only scan the plugin's own entry assembly for handler types. Every other DLL sitting
            // next to it is a transitive dependency (e.g. Refit, Newtonsoft.Json, Azure/Graph SDKs).
            // Force-loading those directly - instead of letting the plugin's isolated
            // AssemblyLoadContext resolve them lazily on demand - can bind to a different copy/version
            // of a shared dependency than the one the plugin's own code was compiled against, which
            // manifests as an intermittent MissingMethodException/TypeLoadException even when the
            // plugin and CLI target the exact same BYO.SDK version.
            if (!fileName.StartsWith(PluginAssemblyPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Finds the newest version folder (<c>bin/&lt;package&gt;/&lt;version&gt;</c>) of every installed plugin package,
        /// keyed by the package folder. Only version folders that still hold a plugin assembly count.
        /// </summary>
        internal static IReadOnlyDictionary<string, string> GetLatestPluginVersionDirectories(string binariesDirectory)
        {
            var latest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(binariesDirectory) || !Directory.Exists(binariesDirectory))
            {
                return latest;
            }

            foreach (var packageDirectory in Directory.GetDirectories(binariesDirectory))
            {
                try
                {
                    var newest = Directory.GetDirectories(packageDirectory)
                        .Where(directory => Directory.EnumerateFiles(directory, $"{PluginAssemblyPrefix}*.dll", SearchOption.TopDirectoryOnly).Any())
                        .OrderBy(directory => Path.GetFileName(directory), NuGetVersionHelper.Comparer)
                        .LastOrDefault();

                    if (newest != null)
                    {
                        latest[Path.GetFullPath(packageDirectory)] = Path.GetFullPath(newest);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An unreadable package folder: leave it out, so its assemblies are scanned as before.
                }
            }

            return latest;
        }

        /// <summary>
        /// True when <paramref name="assemblyPath"/> lies in a version folder of a plugin package that has a newer
        /// version installed (see <see cref="GetLatestPluginVersionDirectories"/>).
        /// </summary>
        internal static bool IsInSupersededPluginVersion(
            string assemblyPath,
            string binariesDirectory,
            IReadOnlyDictionary<string, string> latestPluginVersionDirectories)
        {
            if (string.IsNullOrWhiteSpace(binariesDirectory) || latestPluginVersionDirectories.Count == 0)
            {
                return false;
            }

            var relativePath = Path.GetRelativePath(binariesDirectory, assemblyPath);
            if (Path.IsPathRooted(relativePath) || relativePath.StartsWith("..", StringComparison.Ordinal))
            {
                return false;
            }

            var segments = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 3)
            {
                // Not in a bin/<package>/<version>/ folder.
                return false;
            }

            var packageDirectory = Path.GetFullPath(Path.Combine(binariesDirectory, segments[0]));
            if (!latestPluginVersionDirectories.TryGetValue(packageDirectory, out var latestVersionDirectory))
            {
                return false;
            }

            var versionDirectory = Path.Combine(packageDirectory, segments[1]);
            return !string.Equals(versionDirectory, latestVersionDirectory, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class PluginAssemblyLoadContext : AssemblyLoadContext
        {
            private readonly AssemblyDependencyResolver? _resolver;
            private readonly string _pluginDirectory;
            private readonly Lazy<IReadOnlyList<string>> _pluginPackageGraphDirectories;

            // A local plugin build never takes a dependency from the installed plugins, as it never loads them either.
            private readonly bool _isLocalPlugin;

            internal PluginAssemblyLoadContext(string mainAssemblyPath)
                : base($"plugin:{Path.GetFileNameWithoutExtension(mainAssemblyPath)}", isCollectible: false)
            {
                _pluginDirectory = Path.GetDirectoryName(mainAssemblyPath) ?? string.Empty;
                _isLocalPlugin = IsLocalPluginAssembly(mainAssemblyPath);
                _pluginPackageGraphDirectories = new Lazy<IReadOnlyList<string>>(GetPluginPackageGraphDirectories);

                if (!string.IsNullOrWhiteSpace(mainAssemblyPath) && File.Exists(mainAssemblyPath))
                {
                    _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
                }
                else
                {
                    _resolver = null;
                }
            }

            public Assembly LoadPluginAssembly(string assemblyPath)
            {
                return LoadFromAssemblyPath(assemblyPath);
            }

            protected override Assembly? Load(AssemblyName assemblyName)
            {
                var assemblySimpleName = assemblyName.Name;
                if (string.IsNullOrWhiteSpace(assemblySimpleName))
                {
                    return null;
                }

                var alreadyLoaded = FindLoadedAssembly(assemblySimpleName);
                if (alreadyLoaded != null)
                {
                    return alreadyLoaded;
                }

                try
                {
                    var assemblyByIdentity = Assembly.Load(assemblyName);
                    if (assemblyByIdentity != null)
                    {
                        return assemblyByIdentity;
                    }
                }
                catch
                {
                    // Ignore missing identity and continue resolving from the host/plugin directories.
                }

                var hostAssembly = FindHostAssembly(assemblySimpleName);
                if (hostAssembly != null)
                {
                    return hostAssembly;
                }

                var resolvedPath = _resolver?.ResolveAssemblyToPath(assemblyName);
                if (resolvedPath == null)
                {
                    var candidatePath = Path.Combine(_pluginDirectory, $"{assemblySimpleName}.dll");
                    if (File.Exists(candidatePath))
                    {
                        resolvedPath = candidatePath;
                    }
                    else if (!_isLocalPlugin)
                    {
                        resolvedPath = TryResolveFromPluginBinaryCache(assemblySimpleName)
                            ?? TryResolveFromPluginPackageGraph(assemblySimpleName, ".dll")
                            ?? TryResolveFromPluginPackageCache(assemblySimpleName, ".dll");
                    }
                }

                if (resolvedPath != null)
                {
                    return LoadFromAssemblyPath(resolvedPath);
                }

                return null;
            }

            protected override nint LoadUnmanagedDll(string unmanagedDllName)
            {
                var resolvedPath = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName)
                    ?? TryResolveNativeFromPluginDirectory(unmanagedDllName)
                    ?? (_isLocalPlugin
                        ? null
                        : TryResolveFromPluginPackageGraph(unmanagedDllName, GetNativeLibraryExtension())
                            ?? TryResolveFromPluginPackageCache(unmanagedDllName, GetNativeLibraryExtension()));

                if (!string.IsNullOrWhiteSpace(resolvedPath))
                {
                    return LoadUnmanagedDllFromPath(resolvedPath);
                }

                return base.LoadUnmanagedDll(unmanagedDllName);
            }

            private static Assembly? FindLoadedAssembly(string assemblySimpleName)
            {
                foreach (var context in GetAssemblyContextsToSearch())
                {
                    foreach (var assembly in context.Assemblies)
                    {
                        if (string.Equals(assembly.GetName().Name, assemblySimpleName, StringComparison.OrdinalIgnoreCase))
                        {
                            return assembly;
                        }
                    }
                }

                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (string.Equals(assembly.GetName().Name, assemblySimpleName, StringComparison.OrdinalIgnoreCase))
                    {
                        return assembly;
                    }
                }

                return null;
            }

            private static Assembly? FindHostAssembly(string assemblySimpleName)
            {
                var candidates = new[]
                {
                    typeof(CommandsScanner).Assembly,
                    typeof(BaseCommandHandler).Assembly,
                    AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, assemblySimpleName, StringComparison.OrdinalIgnoreCase))
                };

                foreach (var candidate in candidates)
                {
                    if (candidate != null && string.Equals(candidate.GetName().Name, assemblySimpleName, StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }

                foreach (var assembly in AssemblyLoadContext.Default.Assemblies)
                {
                    if (string.Equals(assembly.GetName().Name, assemblySimpleName, StringComparison.OrdinalIgnoreCase))
                    {
                        return assembly;
                    }
                }

                var baseDirectory = AppContext.BaseDirectory;
                var directPath = Path.Combine(baseDirectory, $"{assemblySimpleName}.dll");
                if (File.Exists(directPath))
                {
                    try
                    {
                        return Assembly.LoadFrom(directPath);
                    }
                    catch
                    {
                        // Ignore if the file is already loaded or cannot be loaded from the host path.
                    }
                }

                var scannerLocation = typeof(CommandsScanner).Assembly.Location;
                if (!string.IsNullOrWhiteSpace(scannerLocation))
                {
                    var siblingPath = Path.Combine(Path.GetDirectoryName(scannerLocation) ?? string.Empty, $"{assemblySimpleName}.dll");
                    if (File.Exists(siblingPath))
                    {
                        try
                        {
                            return Assembly.LoadFrom(siblingPath);
                        }
                        catch
                        {
                            // Ignore duplicate-load conditions and keep falling back to the plugin cache.
                        }
                    }
                }

                return null;
            }

            private static IEnumerable<AssemblyLoadContext> GetAssemblyContextsToSearch()
            {
                if (AssemblyLoadContext.Default != null)
                {
                    yield return AssemblyLoadContext.Default;
                }

                foreach (var context in AssemblyLoadContext.All)
                {
                    if (!ReferenceEquals(context, AssemblyLoadContext.Default))
                    {
                        yield return context;
                    }
                }
            }

            private string? TryResolveFromPluginBinaryCache(string assemblySimpleName)
            {
                if (!Directory.Exists(SystemConstants.PLUGINS_BINARIES_DIRECTORY))
                {
                    return null;
                }

                var candidatePaths = Directory
                    .EnumerateFiles(SystemConstants.PLUGINS_BINARIES_DIRECTORY, $"{assemblySimpleName}.dll", SearchOption.AllDirectories)
                    .Where(path => !string.Equals(Path.GetDirectoryName(path), _pluginDirectory, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                return candidatePaths.FirstOrDefault();
            }

            private string? TryResolveNativeFromPluginDirectory(string libraryName)
            {
                var fileName = libraryName.EndsWith(GetNativeLibraryExtension(), StringComparison.OrdinalIgnoreCase)
                    ? libraryName
                    : libraryName + GetNativeLibraryExtension();

                var candidatePath = Path.Combine(_pluginDirectory, fileName);
                return File.Exists(candidatePath) ? candidatePath : null;
            }

            private string? TryResolveFromPluginPackageGraph(string libraryName, string extension)
            {
                var fileName = libraryName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                    ? libraryName
                    : libraryName + extension;

                foreach (var extractedDirectory in _pluginPackageGraphDirectories.Value)
                {
                    var candidatePath = Directory
                        .EnumerateFiles(extractedDirectory, fileName, SearchOption.AllDirectories)
                        .OrderByDescending(GetPackageAssetPathScore)
                        .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();

                    if (candidatePath != null)
                    {
                        return candidatePath;
                    }
                }

                return null;
            }

            private IReadOnlyList<string> GetPluginPackageGraphDirectories()
            {
                if (!TryGetPluginPackageIdentity(out var packageId, out var version))
                {
                    return [];
                }

                var directories = new List<string>();
                var visitedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                AddPackageGraphDirectories(packageId, version, directories, visitedPackages);
                return directories;
            }

            private static void AddPackageGraphDirectories(
                string packageId,
                string version,
                ICollection<string> directories,
                ISet<string> visitedPackages)
            {
                var packageKey = $"{packageId}|{version}";
                if (!visitedPackages.Add(packageKey))
                {
                    return;
                }

                var extractedDirectory = PluginInstallationService.TryGetExtractedPackageDirectory(packageId, version);
                if (extractedDirectory == null)
                {
                    return;
                }

                directories.Add(extractedDirectory);

                foreach (var dependency in PluginInstallationService.ReadPackageDependencies(extractedDirectory))
                {
                    AddPackageGraphDirectories(dependency.Id, dependency.Version, directories, visitedPackages);
                }
            }

            private bool TryGetPluginPackageIdentity(out string packageId, out string version)
            {
                packageId = string.Empty;
                version = string.Empty;

                if (string.IsNullOrWhiteSpace(_pluginDirectory) ||
                    string.IsNullOrWhiteSpace(SystemConstants.PLUGINS_BINARIES_DIRECTORY) ||
                    !Path.IsPathRooted(_pluginDirectory))
                {
                    return false;
                }

                // A plugin outside the installed binaries (a local plugin build) has no package identity; on another
                // drive the relative path comes back rooted rather than starting with "..".
                var relativePath = Path.GetRelativePath(SystemConstants.PLUGINS_BINARIES_DIRECTORY, _pluginDirectory);
                if (Path.IsPathRooted(relativePath) || relativePath.StartsWith("..", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var segments = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length < 2)
                {
                    return false;
                }

                packageId = segments[0];
                version = segments[1];
                return true;
            }

            private string? TryResolveFromPluginPackageCache(string libraryName, string extension)
            {
                if (!Directory.Exists(SystemConstants.PLUGINS_PACKAGES_DIRECTORY))
                {
                    return null;
                }

                var fileName = libraryName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                    ? libraryName
                    : libraryName + extension;

                var candidatePaths = Directory
                    .EnumerateFiles(SystemConstants.PLUGINS_PACKAGES_DIRECTORY, fileName, SearchOption.AllDirectories)
                    .Where(path => path.Contains($"{Path.DirectorySeparatorChar}extracted{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(GetPackageAssetPathScore)
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return candidatePaths.FirstOrDefault();
            }

            private static int GetPackageAssetPathScore(string path)
            {
                var normalizedPath = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                var score = 0;
                var nativeExtension = GetNativeLibraryExtension();
                var fileName = Path.GetFileName(path);

                if (normalizedPath.Contains($"{Path.DirectorySeparatorChar}runtimes{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    score += 100;
                }

                foreach (var runtimeIdentifier in GetPreferredRuntimeIdentifiers())
                {
                    if (normalizedPath.Contains($"{Path.DirectorySeparatorChar}{runtimeIdentifier}{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 50;
                        break;
                    }
                }

                if (normalizedPath.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}net10.0{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    score += 40;
                }
                else if (normalizedPath.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}net9.0{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    score += 35;
                }
                else if (normalizedPath.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}net8.0{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    score += 30;
                }
                else if (normalizedPath.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}netstandard2.1{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    score += 20;
                }
                else if (normalizedPath.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}netstandard2.0{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    score += 15;
                }

                if (string.Equals(Path.GetExtension(fileName), nativeExtension, StringComparison.OrdinalIgnoreCase))
                {
                    score += 10;
                }

                return score;
            }

            private static IEnumerable<string> GetPreferredRuntimeIdentifiers()
            {
                var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

                if (OperatingSystem.IsWindows())
                {
                    return [$"win-{architecture}", "win", "any"];
                }

                if (OperatingSystem.IsMacOS())
                {
                    return [$"osx-{architecture}", "osx", "unix", "any"];
                }

                if (OperatingSystem.IsLinux())
                {
                    return [$"linux-{architecture}", "linux", "unix", "any"];
                }

                return ["any"];
            }

            private static string GetNativeLibraryExtension()
            {
                if (OperatingSystem.IsWindows())
                {
                    return ".dll";
                }

                if (OperatingSystem.IsMacOS())
                {
                    return ".dylib";
                }

                return ".so";
            }
        }

        /// <summary>
        /// Gets all types implementing BaseCommandHandler from a specific assembly
        /// </summary>
        private static List<Type> GetHandlerTypesFromAssembly(Assembly assembly)
        {
            var handlerTypes = new List<Type>();
            IEnumerable<string>? loaderMessages = null;
            var incompatibleHandlers = new List<string>();

            Type[] assemblyTypes;
            try
            {
                assemblyTypes = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Some types failed to load (e.g. a transitive dependency could not be resolved).
                // Keep the types that did load instead of dropping every handler in this assembly.
                assemblyTypes = ex.Types.Where(t => t != null).ToArray()!;

                loaderMessages = ex.LoaderExceptions
                    .Where(e => e != null)
                    .Select(e => e!.Message)
                    .Distinct();
            }
            catch (Exception ex)
            {
                UserInterfaceService.ShowError($"Warning: Error getting types from assembly {assembly.GetName().Name}: {ex.Message}");
                return handlerTypes;
            }

            try
            {
                var types = assemblyTypes
                    .Where(t => t.IsClass
                             && !t.IsAbstract
                             && typeof(BaseCommandHandler).IsAssignableFrom(t)
                             && t.IsDefined(typeof(CommandAttribute), inherit: false))
                    .ToList();

                foreach (var type in types)
                {
                    if (IsHandlerCompatible(type, out var compatibilityError))
                    {
                        handlerTypes.Add(type);
                    }
                    else
                    {
                        incompatibleHandlers.Add($"{type.FullName}: {compatibilityError}");
                    }
                }

                // ReflectionTypeLoadException can occur for non-command types in plugin assemblies.
                // If command handlers were discovered successfully, suppress this noisy warning.
                if (loaderMessages != null && handlerTypes.Count == 0)
                {
                    UserInterfaceService.ShowWarning(
                        $"Warning: Some types in assembly {assembly.GetName().Name} could not be loaded: {string.Join("; ", loaderMessages)}");
                }

                if (incompatibleHandlers.Count > 0)
                {
                    UserInterfaceService.ShowWarning(
                        $"Warning: Ignored incompatible handler types in assembly {assembly.GetName().Name}: {string.Join("; ", incompatibleHandlers)}");
                }
            }
            catch (Exception ex) when (PluginCompatibilityHelper.IsCompatibilityException(ex))
            {
                // Typically a plugin built against an older BYO.SDK, whose command attributes no longer exist.
                UserInterfaceService.ShowError(PluginCompatibilityHelper.BuildErrorMessage(ex, assembly));
            }
            catch (Exception ex)
            {
                UserInterfaceService.ShowError($"Warning: Error inspecting types from assembly {assembly.GetName().Name}: {ex.Message}");
            }

            return handlerTypes;
        }

        private static bool IsHandlerCompatible(Type handlerType, out string? error)
        {
            try
            {
                var ctor = handlerType.GetConstructor(Type.EmptyTypes);
                if (ctor == null)
                {
                    error = "Missing parameterless constructor.";
                    return false;
                }

                error = null;
                return true;
            }
            catch (Exception ex) when (ex is MissingMethodException || ex is TypeLoadException)
            {
                error = ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
