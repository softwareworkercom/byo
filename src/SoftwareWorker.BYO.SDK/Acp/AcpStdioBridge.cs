using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Reflection;
using System.Text.Json;

namespace SoftwareWorker.BYO.SDK.Acp
{
    // ACP has no stdio-server working-directory field. A private relay preserves BYO's launch settings.
    internal static class AcpStdioBridge
    {
        public const string Argument = "--byo-acp-mcp-stdio";
        internal const string ConfigurationVariable = "BYO_ACP_MCP_LAUNCH";

        internal sealed record Launch(string Command, string[] Arguments, string WorkingDirectory);

        /// <summary>The BYO CLI assembly, whose entry point answers <see cref="Argument"/> by running <see cref="RunAsync"/>.</summary>
        private const string HostAssemblyName = "byo";

        public static (string Command, string[] Arguments) GetInvocation()
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the BYO executable.");
            var isDotnet = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
            var host = GetHostAssembly();
            if (!isDotnet && Assembly.GetEntryAssembly() == host)
            {
                return (executable, [Argument]);
            }

            var assembly = host.Location;
            if (string.IsNullOrEmpty(assembly))
            {
                throw new InvalidOperationException("Cannot locate the BYO assembly for the MCP relay.");
            }

            var dotnet = isDotnet ? executable : FindDotnet();
            return (dotnet, [assembly, Argument]);
        }

        public static async Task<int> RunAsync()
        {
            try
            {
                var configuration = Environment.GetEnvironmentVariable(ConfigurationVariable)
                    ?? throw new InvalidOperationException("Missing ACP MCP relay launch configuration.");
                var launch = JsonSerializer.Deserialize<Launch>(configuration)
                    ?? throw new InvalidDataException("Invalid ACP MCP relay launch configuration.");
                var factory = AcpTransport.Create(new StdioClientTransportOptions
                {
                    Command = launch.Command,
                    Arguments = launch.Arguments,
                    WorkingDirectory = launch.WorkingDirectory,
                    EnvironmentVariables = new Dictionary<string, string?> { [ConfigurationVariable] = null },
                    StandardErrorLines = Console.Error.WriteLine,
                    ShutdownTimeout = TimeSpan.FromSeconds(2)
                });
                using var cancellation = new CancellationTokenSource();
                await using var transport = await factory.ConnectAsync(cancellation.Token);
                await using var upstream = new StdioServerTransport("BYO ACP MCP relay", null);
                var input = ForwardAsync(upstream, transport, cancellation.Token);
                var output = ForwardAsync(transport, upstream, cancellation.Token);
                try
                {
                    await await Task.WhenAny(input, output);
                }
                finally
                {
                    await cancellation.CancelAsync();
                    try
                    {
                        await Task.WhenAll(input, output);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                    }
                }

                return 0;
            }
            catch (Exception exception)
            {
                await Console.Error.WriteLineAsync($"BYO ACP MCP relay failed: {exception.Message}");
                return 1;
            }
        }

        private static async Task ForwardAsync(ITransport source, ITransport destination, CancellationToken cancellationToken)
        {
            await foreach (var message in source.MessageReader.ReadAllAsync(cancellationToken))
            {
                await destination.SendMessageAsync(message, cancellationToken);
            }
        }

        /// <summary>
        /// The relay re-launches the BYO CLI, not the SDK. The CLI and its plugins already have it loaded; other hosts,
        /// such as tests, load it from beside them.
        /// </summary>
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
                throw new InvalidOperationException("Local MCP servers are relayed through the BYO CLI (byo), which this process cannot load.", exception);
            }
        }

        private static string FindDotnet()
        {
            var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
                .Select(directory => Path.Combine(directory, name)).FirstOrDefault(File.Exists)
                ?? throw new FileNotFoundException("Cannot locate dotnet for the BYO MCP relay.");
        }
    }
}
