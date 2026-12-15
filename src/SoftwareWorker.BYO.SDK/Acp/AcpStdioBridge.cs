using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SoftwareWorker.BYO.SDK.Helpers;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// A private relay between an agent and a local (stdio) MCP server. The agent starts the relay, and the relay
    /// starts the server.
    /// </summary>
    /// <remarks>
    /// It exists for two reasons. ACP has no working-directory field for a stdio server, so the relay carries BYO's
    /// launch settings. And the agent must never hold the server's credentials: the agent is given only a
    /// <see cref="Ticket"/>, which the relay redeems with the <c>byo</c> that started the agent for the command to run
    /// and its environment, secrets included. The values go from that process to the relay over a private pipe and
    /// into the server's environment; they are never in what the agent is told. See <see cref="McpCredentialHost"/>.
    /// </remarks>
    internal static class AcpStdioBridge
    {
        public const string Argument = "--byo-acp-mcp-stdio";
        internal const string ConfigurationVariable = "BYO_ACP_MCP_LAUNCH";

        /// <summary>How long a relay waits for the <c>byo</c> that started the agent. Tests shorten it.</summary>
        internal static int ConnectTimeoutMilliseconds { get; set; } = 10_000;
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

        /// <summary>What a relay starts: kept by the <c>byo</c> that started the agent, and sent only to the relay.</summary>
        internal sealed record Launch(string Command, string[] Arguments, string WorkingDirectory, Dictionary<string, string> Environment);

        /// <summary>What the agent is given in place of a <see cref="Launch"/>: where to ask for it, and the grant to ask with.</summary>
        internal sealed record Ticket(string Pipe, string Grant);

        public static (string Command, string[] Arguments) GetInvocation() => ByoHost.GetInvocation(Argument);

        public static async Task<int> RunAsync()
        {
            try
            {
                var configuration = Environment.GetEnvironmentVariable(ConfigurationVariable)
                    ?? throw new InvalidOperationException("Missing ACP MCP relay launch configuration.");
                var ticket = JsonSerializer.Deserialize<Ticket>(configuration)
                    ?? throw new InvalidDataException("Invalid ACP MCP relay launch configuration.");
                var launch = await RedeemAsync(ticket);
                var environment = launch.Environment.ToDictionary(pair => pair.Key, pair => (string?)pair.Value);

                // The server has no use for the relay's own configuration.
                environment[ConfigurationVariable] = null;
                var factory = AcpTransport.Create(new StdioClientTransportOptions
                {
                    Command = launch.Command,
                    Arguments = launch.Arguments,
                    WorkingDirectory = launch.WorkingDirectory,
                    EnvironmentVariables = environment,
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

        /// <summary>Asks the <c>byo</c> that started the agent what a ticket stands for.</summary>
        /// <exception cref="InvalidOperationException">The agent run has ended, or the grant was refused.</exception>
        internal static async Task<Launch> RedeemAsync(Ticket ticket)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ticket.Pipe);
            await using var pipe = new NamedPipeClientStream(".", ticket.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync(ConnectTimeoutMilliseconds);
            }
            catch (Exception exception) when (exception is TimeoutException or IOException)
            {
                throw new InvalidOperationException(
                    "The agent run this MCP server belongs to has ended, so BYO no longer starts it. MCP servers are started by 'byo run agent'.", exception);
            }

            using var timeout = new CancellationTokenSource(RequestTimeout);
            await PipeMessages.WriteAsync(pipe, new JsonObject { ["grant"] = ticket.Grant }, timeout.Token);
            var response = await PipeMessages.ReadAsync(pipe, timeout.Token);
            if (response["ok"]?.GetValue<bool>() != true)
            {
                throw new InvalidOperationException(response["error"]?.GetValue<string>() ?? "BYO refused to start this MCP server.");
            }

            return response["launch"].Deserialize<Launch>() ?? throw new InvalidDataException("BYO did not say how to start this MCP server.");
        }

        private static async Task ForwardAsync(ITransport source, ITransport destination, CancellationToken cancellationToken)
        {
            await foreach (var message in source.MessageReader.ReadAllAsync(cancellationToken))
            {
                await destination.SendMessageAsync(message, cancellationToken);
            }
        }
    }
}
