using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.IO.Pipelines;
using System.Threading.Channels;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// Connects an ACP client to an agent that runs inside this process. The two talk over in-memory streams with the
    /// newline-delimited JSON-RPC framing a stdio agent uses, so the agent is an ordinary ACP agent and the client
    /// treats it like any other.
    /// </summary>
    internal static class AcpLoopback
    {
        private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Starts <paramref name="runAgent"/> on the agent's end of the connection and returns the client's end.
        /// Disposing the returned transport stops the agent and waits for it to release what it holds.
        /// </summary>
        public static async Task<ITransport> ConnectAsync(string name, Func<ITransport, CancellationToken, Task> runAgent,
            CancellationToken cancellationToken)
        {
            var toAgent = new Pipe();
            var toClient = new Pipe();
            var stopping = new CancellationTokenSource();
            var agentTransport = new StreamServerTransport(toAgent.Reader.AsStream(), toClient.Writer.AsStream(), name);
            var agent = Task.Run(async () =>
            {
                try
                {
                    await runAgent(agentTransport, stopping.Token);
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                }
                catch (Exception exception)
                {
                    // What a stdio agent would write to standard error before exiting. The client then sees a disconnect.
                    await Console.Error.WriteLineAsync($"{name} stopped unexpectedly: {exception.Message}");
                }
                finally
                {
                    await agentTransport.DisposeAsync();
                }
            }, CancellationToken.None);

            try
            {
                var client = await new StreamClientTransport(toAgent.Writer.AsStream(), toClient.Reader.AsStream()).ConnectAsync(cancellationToken);
                return new Connection(client, agent, stopping);
            }
            catch
            {
                await stopping.CancelAsync();
                throw;
            }
        }

        private sealed class Connection(ITransport client, Task agent, CancellationTokenSource stopping) : ITransport
        {
            public string? SessionId => client.SessionId;

            public ChannelReader<JsonRpcMessage> MessageReader => client.MessageReader;

            public Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default) =>
                client.SendMessageAsync(message, cancellationToken);

            public async ValueTask DisposeAsync()
            {
                await stopping.CancelAsync();
                try
                {
                    await agent.WaitAsync(ShutdownTimeout);
                    stopping.Dispose();
                }
                catch (TimeoutException)
                {
                    // The agent is still unwinding and still observes the token, so the source is left to the collector.
                }

                await client.DisposeAsync();
            }
        }
    }
}
