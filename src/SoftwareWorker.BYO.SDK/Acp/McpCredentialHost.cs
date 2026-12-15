using SoftwareWorker.BYO.SDK.Helpers;
using SoftwareWorker.BYO.SDK.Secrets;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// What stands between one agent run and the credentials of its MCP servers. The agent is handed only references
    /// that are worth nothing outside the run, and this host, inside the <c>byo</c> that started the agent, turns them
    /// into credentials where the agent cannot see them:
    /// <list type="bullet">
    /// <item>A local (stdio) server becomes a grant. BYO's relay redeems it over a private pipe for the command to
    /// start and its environment, secrets included; see <see cref="AcpStdioBridge"/>.</item>
    /// <item>A remote server with secret headers becomes a loopback proxy that adds them; see <see cref="McpHeaderProxy"/>.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// A grant is answered only for the <c>byo</c> executable (see <see cref="PipePeer"/>), and what it starts is fixed
    /// here, so redeeming one can start the approved server and nothing else. Grants last for the run, not for one
    /// use, because an agent may start a server more than once.
    /// </remarks>
    internal sealed class McpCredentialHost(bool proxyRemoteServers) : IAsyncDisposable
    {
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

        private readonly List<McpHeaderProxy> _proxies = [];
        private readonly Dictionary<string, AcpStdioBridge.Launch> _grants = new(StringComparer.Ordinal);
        private readonly CancellationTokenSource _stopping = new();
        private readonly string _pipeName = $"byo-mcp-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12))}";
        private Task? _server;

        /// <summary>
        /// True when remote servers go through a proxy. False only for BYO's own agent, which runs inside this process
        /// and so may hold the headers itself.
        /// </summary>
        public bool ProxyRemoteServers => proxyRemoteServers;

        /// <summary>Registers what a relay may start, and returns the ticket to give the agent in its place.</summary>
        public AcpStdioBridge.Ticket AddLaunch(AcpStdioBridge.Launch launch)
        {
            var grant = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            lock (_grants)
            {
                _grants[grant] = launch;
                _server ??= Task.Run(ServeAsync);
            }

            return new AcpStdioBridge.Ticket(_pipeName, grant);
        }

        /// <summary>Starts a proxy in front of <paramref name="server"/> that adds <paramref name="headers"/> to every request.</summary>
        public McpHeaderProxy AddProxy(Uri server, IReadOnlyDictionary<string, string> headers)
        {
            var proxy = McpHeaderProxy.Start(server, headers);
            _proxies.Add(proxy);
            return proxy;
        }

        private async Task ServeAsync()
        {
            await using var listener = new PipeListener(_pipeName);
            while (!_stopping.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = await listener.AcceptAsync(_stopping.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                    request.CancelAfter(RequestTimeout);
                    var untrusted = PipePeer.Verify(pipe);
                    var message = await PipeMessages.ReadAsync(pipe, request.Token);
                    await PipeMessages.WriteAsync(pipe, Answer(message, untrusted), request.Token);
                }
                catch (Exception exception) when (exception is IOException or OperationCanceledException or JsonException
                    or InvalidDataException or InvalidOperationException or ObjectDisposedException)
                {
                    // One bad or abandoned request must not stop the others.
                }
                finally
                {
                    listener.Release();
                }
            }
        }

        private JsonObject Answer(JsonObject message, string? untrusted)
        {
            if (untrusted != null)
            {
                return new JsonObject { ["ok"] = false, ["error"] = $"Only BYO's own relay may start this MCP server: {untrusted}." };
            }

            AcpStdioBridge.Launch? launch;
            lock (_grants)
            {
                _grants.TryGetValue(message["grant"]?.GetValue<string>() ?? string.Empty, out launch);
            }

            return launch == null
                ? new JsonObject { ["ok"] = false, ["error"] = "This MCP server is not part of a running agent." }
                : new JsonObject { ["ok"] = true, ["launch"] = JsonSerializer.SerializeToNode(launch) };
        }

        public async ValueTask DisposeAsync()
        {
            await _stopping.CancelAsync();
            lock (_grants)
            {
                _grants.Clear();
            }

            if (_server != null)
            {
                try
                {
                    await _server.WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (TimeoutException)
                {
                    // Still unwinding a request; it ends with the cancellation.
                }
            }

            foreach (var proxy in _proxies)
            {
                await proxy.DisposeAsync();
            }

            _proxies.Clear();
        }
    }
}
