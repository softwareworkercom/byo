using ModelContextProtocol.Client;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Helpers;
using SoftwareWorker.BYO.SDK.Model;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.SDK.Services
{
    public static class McpService
    {
        private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false
        });

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            RespectNullableAnnotations = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new JsonStringEnumConverter<McpTransportType>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
        };

        public static string McpFilePath { get; set; } = SystemConstants.STORAGE_MCP_FILE;

        public static Dictionary<string, McpServerConfiguration> GetList()
        {
            if (!File.Exists(McpFilePath))
            {
                return new(StringComparer.OrdinalIgnoreCase);
            }

            var configuration = JsonSerializer.Deserialize<McpConfiguration>(FileHelper.ReadFile(McpFilePath), JsonOptions)
                ?? throw new JsonException("MCP configuration must be a JSON object.");
            var servers = new Dictionary<string, McpServerConfiguration>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, server) in configuration.McpServers)
            {
                Validate(name, server);
                if (!servers.TryAdd(name, server))
                {
                    throw new InvalidOperationException($"MCP server '{name}' is configured more than once.");
                }
            }

            return servers;
        }

        public static McpServerConfiguration? GetByName(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return GetList().GetValueOrDefault(name);
        }

        public static void Update(string name, McpServerConfiguration server)
        {
            Validate(name, server);
            var servers = GetList();
            servers[name] = server;
            Save(servers);
        }

        public static void Delete(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            var servers = GetList();
            if (!servers.Remove(name))
            {
                throw new KeyNotFoundException($"MCP server '{name}' was not found.");
            }

            Save(servers);
        }

        /// <summary>Connects to a configured server. The caller must asynchronously dispose the returned client.</summary>
        public static Task<McpClient> ConnectAsync(string name, CancellationToken cancellationToken = default)
        {
            return ConnectCoreAsync(name, null, cancellationToken);
        }

        /// <summary>Connects using a caller-owned HTTP client, which is not disposed with the MCP connection.</summary>
        public static Task<McpClient> ConnectAsync(string name, HttpClient httpClient, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(httpClient);
            return ConnectCoreAsync(name, httpClient, cancellationToken);
        }

        private static async Task<McpClient> ConnectCoreAsync(string name, HttpClient? httpClient, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var server = GetByName(name) ?? throw new KeyNotFoundException($"MCP server '{name}' was not found.");
            IClientTransport transport;
            if (server.Type == McpTransportType.Stdio)
            {
                if (httpClient != null)
                {
                    throw new ArgumentException("An HTTP client cannot be used with a stdio MCP server.", nameof(httpClient));
                }

                var environment = new Dictionary<string, string?>(server.Env);
                foreach (var (variable, key) in server.EnvSecrets)
                {
                    environment.Add(variable, ResolveSecret(name, server, key));
                }

                transport = new StdioClientTransport(new StdioClientTransportOptions
                {
                    Name = name,
                    Command = server.Command!,
                    Arguments = server.Args,
                    WorkingDirectory = server.WorkingDirectory,
                    EnvironmentVariables = environment
                });
            }
            else
            {
                var options = new HttpClientTransportOptions
                {
                    Name = name,
                    Endpoint = new Uri(server.Url!),
                    TransportMode = server.Type == McpTransportType.Sse ? HttpTransportMode.Sse : HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = server.HeaderSecrets.ToDictionary(pair => pair.Key, pair => ResolveSecret(name, server, pair.Value))
                };
                transport = new HttpClientTransport(options, httpClient ?? SharedHttpClient, ownsHttpClient: false);
            }

            return await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Reads a secret that a server's <c>EnvSecrets</c> or <c>HeaderSecrets</c> name. The server receives the value,
        /// so a person must have approved the server's definition: otherwise anything that can edit mcp.json could
        /// point a secret at a command or URL of its own.
        /// </summary>
        /// <exception cref="InvalidOperationException">The secret is missing or empty.</exception>
        /// <exception cref="SecretAccessDeniedException">No person approved the definition, or secrets are sealed and locked.</exception>
        internal static string ResolveSecret(string name, McpServerConfiguration server, string key)
        {
            var secrets = server.EnvSecrets.Values.Concat(server.HeaderSecrets.Values).Distinct(StringComparer.Ordinal).ToArray();
            var value = SecretsService.GetForInjection(key, DescribeForApproval(server), $"MCP server '{name}'", secrets);
            if (string.IsNullOrWhiteSpace(value))
            {
                if (value == null)
                {
                    UserInterfaceService.ShowError($"Error: Key '{key}' was not found in Secrets.");
                }

                throw new InvalidOperationException($"MCP authentication secret '{key}' is missing or empty.");
            }

            return value;
        }

        /// <summary>
        /// A server's definition as the text a person approves: everything that decides where its secrets go, in a
        /// fixed order, and not its name. Any change to it needs a new approval.
        /// </summary>
        internal static string DescribeForApproval(McpServerConfiguration server)
        {
            static SortedDictionary<string, string> Sorted(Dictionary<string, string> values) => new(values, StringComparer.Ordinal);

            return "MCP server " + JsonSerializer.Serialize(new
            {
                type = server.Type.ToString().ToLowerInvariant(),
                command = server.Command,
                args = server.Args,
                workingDirectory = server.WorkingDirectory,
                url = server.Url,
                env = Sorted(server.Env),
                envSecrets = Sorted(server.EnvSecrets),
                headerSecrets = Sorted(server.HeaderSecrets)
            }, ApprovalJsonOptions);
        }

        private static readonly JsonSerializerOptions ApprovalJsonOptions = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static void Save(Dictionary<string, McpServerConfiguration> servers)
        {
            FileHelper.SaveFile(McpFilePath, JsonSerializer.Serialize(new McpConfiguration { McpServers = servers }, JsonOptions));
        }

        private static void Validate(string name, McpServerConfiguration server)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(server);
            if (!Enum.IsDefined(server.Type))
            {
                throw new ArgumentException($"MCP server '{name}' has an unsupported transport.");
            }

            ArgumentNullException.ThrowIfNull(server.Args);
            ValidateEntries(server.Env, allowEmptyValues: true);
            ValidateEntries(server.EnvSecrets);
            ValidateEntries(server.HeaderSecrets);
            if (server.Args.Any(argument => argument == null))
            {
                throw new ArgumentException($"MCP server '{name}' has a null argument.");
            }

            if (server.Type == McpTransportType.Stdio)
            {
                if (string.IsNullOrWhiteSpace(server.Command) || server.Url != null || server.HeaderSecrets.Count > 0)
                {
                    throw new ArgumentException($"Stdio MCP server '{name}' requires a command and cannot use a URL or HTTP headers.");
                }

                if (server.Env.Keys.Intersect(server.EnvSecrets.Keys, StringComparer.OrdinalIgnoreCase).Any())
                {
                    throw new ArgumentException($"MCP server '{name}' defines the same environment variable in env and envSecrets.");
                }
            }
            else
            {
                if (!Uri.TryCreate(server.Url, UriKind.Absolute, out var endpoint) ||
                    (endpoint.Scheme != Uri.UriSchemeHttps && !(endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)) ||
                    !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Fragment))
                {
                    throw new ArgumentException($"HTTP MCP server '{name}' requires an HTTPS URL (HTTP is allowed for loopback only), without user information or a fragment.");
                }

                if (server.Command != null || server.Args.Count > 0 || server.WorkingDirectory != null || server.Env.Count > 0 || server.EnvSecrets.Count > 0)
                {
                    throw new ArgumentException($"HTTP MCP server '{name}' cannot use stdio command or environment options.");
                }
            }
        }

        private static void ValidateEntries(Dictionary<string, string> entries, bool allowEmptyValues = false)
        {
            ArgumentNullException.ThrowIfNull(entries);
            foreach (var (key, value) in entries)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(key);
                ArgumentNullException.ThrowIfNull(value);
                if (!allowEmptyValues && string.IsNullOrWhiteSpace(value))
                {
                    throw new ArgumentException($"MCP configuration entry '{key}' must not be empty.");
                }
            }
        }

        private sealed class McpConfiguration
        {
            [JsonRequired]
            public Dictionary<string, McpServerConfiguration> McpServers { get; set; } = [];
        }
    }
}
