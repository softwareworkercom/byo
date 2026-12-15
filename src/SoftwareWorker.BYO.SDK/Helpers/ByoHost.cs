using System.Reflection;

namespace SoftwareWorker.BYO.SDK.Helpers
{
    /// <summary>
    /// How to start another copy of the BYO CLI, for one of its private jobs, such as the MCP relay or the secrets
    /// broker, or for a command the local agent runs. The CLI and its plugins already have it loaded; other hosts, such
    /// as tests, load it from beside them.
    /// </summary>
    internal static class ByoHost
    {
        /// <summary>The BYO CLI assembly, whose entry point answers the private arguments.</summary>
        private const string HostAssemblyName = "byo";

        /// <summary>The command and arguments that run the BYO CLI with <paramref name="arguments"/>.</summary>
        public static (string Command, string[] Arguments) GetInvocation(params string[] arguments)
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the BYO executable.");
            var isDotnet = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
            var host = GetHostAssembly();
            if (!isDotnet && Assembly.GetEntryAssembly() == host)
            {
                return (executable, [.. arguments]);
            }

            var assembly = host.Location;
            if (string.IsNullOrEmpty(assembly))
            {
                throw new InvalidOperationException("Cannot locate the BYO assembly.");
            }

            var dotnet = isDotnet ? executable : FindDotnet();
            return (dotnet, [assembly, .. arguments]);
        }

        private static Assembly GetHostAssembly()
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly => assembly.GetName().Name == HostAssemblyName);
            if (loaded != null)
            {
                return loaded;
            }

            try
            {
                return Assembly.Load(new AssemblyName(HostAssemblyName));
            }
            catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                throw new InvalidOperationException("This needs the BYO CLI (byo), which this process cannot load.", exception);
            }
        }

        private static string FindDotnet()
        {
            var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
                .Select(directory => Path.Combine(directory, name)).FirstOrDefault(File.Exists)
                ?? throw new FileNotFoundException("Cannot locate dotnet to start the BYO CLI.");
        }
    }
}
