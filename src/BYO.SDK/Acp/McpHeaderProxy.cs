using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// A loopback HTTP proxy in front of one remote MCP server. The agent is given the proxy's address and a token
    /// made for this run; the proxy adds the server's secret headers and passes everything else through, streaming.
    /// The agent can use the server, but the credentials never reach it, its configuration or its logs.
    /// </summary>
    /// <remarks>
    /// The proxy listens on 127.0.0.1 only and answers only requests that carry the run's token, so another program
    /// on the machine cannot borrow the credentials. The token is worth nothing once the run ends.
    /// </remarks>
    internal sealed class McpHeaderProxy : IAsyncDisposable
    {
        /// <summary>The header the agent sends the run's token in.</summary>
        public const string TokenHeader = "X-BYO-Run-Token";

        private const int StartAttempts = 5;

        // Headers that describe one connection, not the message, and are never forwarded.
        private static readonly HashSet<string> ConnectionHeaders = new(StringComparer.OrdinalIgnoreCase)
        {
            "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "Proxy-Connection", "TE", "Trailer",
            "Transfer-Encoding", "Upgrade", "Host", "Content-Length"
        };

        private readonly HttpListener _listener;
        private readonly HttpClient _client = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        private readonly CancellationTokenSource _stopping = new();
        private readonly Uri _server;
        private readonly IReadOnlyDictionary<string, string> _headers;
        private readonly byte[] _token;
        private readonly Task _loop;

        private McpHeaderProxy(HttpListener listener, int port, Uri server, IReadOnlyDictionary<string, string> headers)
        {
            _listener = listener;
            _server = server;
            _headers = headers;
            Token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            _token = Encoding.ASCII.GetBytes(Token);
            Endpoint = new Uri($"http://127.0.0.1:{port}{server.PathAndQuery}");
            _loop = Task.Run(ServeAsync);
        }

        /// <summary>The address to give the agent in place of the server's: the same path and query, on this machine.</summary>
        public Uri Endpoint { get; }

        /// <summary>What the agent must send in <see cref="TokenHeader"/>.</summary>
        public string Token { get; }

        public static McpHeaderProxy Start(Uri server, IReadOnlyDictionary<string, string> headers)
        {
            for (var attempt = 1; ; attempt++)
            {
                var port = GetFreePort();
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                try
                {
                    listener.Start();
                    return new McpHeaderProxy(listener, port, server, headers);
                }
                catch (HttpListenerException) when (attempt < StartAttempts)
                {
                    // Another program took the port between finding it and listening on it.
                    listener.Close();
                }
            }
        }

        private async Task ServeAsync()
        {
            while (!_stopping.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    // The listener was stopped.
                    return;
                }

                // Each request on its own, because an event stream stays open while other requests come and go.
                _ = Task.Run(() => ForwardAsync(context));
            }
        }

        private async Task ForwardAsync(HttpListenerContext context)
        {
            var response = context.Response;
            try
            {
                var given = Encoding.ASCII.GetBytes(context.Request.Headers[TokenHeader] ?? string.Empty);
                if (!CryptographicOperations.FixedTimeEquals(given, _token))
                {
                    response.StatusCode = (int)HttpStatusCode.Forbidden;
                    return;
                }

                using var request = CreateRequest(context.Request);
                using var answer = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _stopping.Token);
                response.StatusCode = (int)answer.StatusCode;
                foreach (var (name, values) in answer.Headers.Concat(answer.Content.Headers))
                {
                    if (ConnectionHeaders.Contains(name))
                    {
                        continue;
                    }

                    foreach (var value in values)
                    {
                        try
                        {
                            response.AppendHeader(name, value);
                        }
                        catch (ArgumentException)
                        {
                            // A header the listener sets itself.
                        }
                    }
                }

                if (answer.Content.Headers.ContentLength is { } length)
                {
                    response.ContentLength64 = length;
                }
                else
                {
                    response.SendChunked = true;
                }

                await using var body = await answer.Content.ReadAsStreamAsync(_stopping.Token);
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = await body.ReadAsync(buffer, _stopping.Token)) > 0)
                {
                    await response.OutputStream.WriteAsync(buffer.AsMemory(0, read), _stopping.Token);

                    // Flushed at once: an event stream must reach the agent as it is produced.
                    await response.OutputStream.FlushAsync(_stopping.Token);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException
                or HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                try
                {
                    response.StatusCode = (int)HttpStatusCode.BadGateway;
                }
                catch (Exception inner) when (inner is InvalidOperationException or ObjectDisposedException)
                {
                    // The answer had already started; the agent sees it cut short.
                }
            }
            finally
            {
                try
                {
                    response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException)
                {
                    // The agent closed the connection first.
                }
            }
        }

        private HttpRequestMessage CreateRequest(HttpListenerRequest incoming)
        {
            var target = new Uri(new Uri(_server.GetLeftPart(UriPartial.Authority)), incoming.RawUrl ?? "/");
            var request = new HttpRequestMessage(new HttpMethod(incoming.HttpMethod), target);
            if (incoming.HasEntityBody)
            {
                request.Content = new StreamContent(incoming.InputStream);
                if (incoming.ContentLength64 >= 0)
                {
                    request.Content.Headers.ContentLength = incoming.ContentLength64;
                }
            }

            foreach (var name in incoming.Headers.AllKeys)
            {
                // The token is for this proxy only, and a header BYO supplies is never the agent's to set.
                if (name == null || ConnectionHeaders.Contains(name) || name.Equals(TokenHeader, StringComparison.OrdinalIgnoreCase)
                    || _headers.Keys.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var values = incoming.Headers.GetValues(name) ?? [];
                if (!request.Headers.TryAddWithoutValidation(name, values))
                {
                    request.Content?.Headers.TryAddWithoutValidation(name, values);
                }
            }

            foreach (var (name, value) in _headers)
            {
                if (!request.Headers.TryAddWithoutValidation(name, value))
                {
                    request.Content?.Headers.TryAddWithoutValidation(name, value);
                }
            }

            return request;
        }

        private static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stopping.CancelAsync();
            try
            {
                _listener.Stop();
                _listener.Close();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
            {
                // Already stopped.
            }

            try
            {
                await _loop.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (TimeoutException)
            {
                // The loop ends with the listener; nothing else holds it.
            }

            // The cancellation source is left to the collector: requests still unwinding read its token.
            _client.Dispose();
        }
    }
}
