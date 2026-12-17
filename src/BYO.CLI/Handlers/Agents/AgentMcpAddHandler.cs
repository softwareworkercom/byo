using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using System.Text.Json;

namespace SoftwareWorker.BYO.CLI.Handlers.Agents
{
    [Command("agents", "AI agent management (run agents with 'byo run agent')")]
    [Command("mcp", "MCP servers that agents and SDK consumers connect to", Level = 2)]
    [Command("add", "Add an MCP server without connecting to it", Level = 3)]
    [Parameter("name", "Unique MCP server name", true, null)]
    [Parameter("type", "Transport type (defaults to stdio)", false, "stdio|http|sse")]
    [Parameter("url", "HTTP or SSE server URL", false, null)]
    [Parameter("command", "Stdio server executable", false, null)]
    [Parameter("args", "Stdio arguments as a JSON string array", false, null)]
    [Parameter("directory", "Stdio working directory", false, null)]
    [Parameter("env", "Non-sensitive stdio environment variables as a JSON object", false, null)]
    [Parameter("envsecrets", "Stdio environment variable names mapped to Secrets keys as a JSON object", false, null)]
    [Parameter("headersecrets", "HTTP header names mapped to Secrets keys as a JSON object (not credential values)", false, null)]
    internal sealed class AgentMcpAddHandler : BaseCommandHandler
    {
        public string? Name { get; set; }
        public string? Type { get; set; }
        public string? Url { get; set; }
        public string? Command { get; set; }
        public string? Args { get; set; }
        public string? Directory { get; set; }
        public string? Env { get; set; }
        public string? EnvSecrets { get; set; }
        public string? HeaderSecrets { get; set; }

        public override Task ExecuteAsync()
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                throw new ArgumentException("--name is required.");
            }

            var type = Type ?? "stdio";
            if (!Enum.TryParse<McpTransportType>(type, ignoreCase: true, out var transport) ||
                !Enum.GetNames<McpTransportType>().Contains(type, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException("--type must be stdio, http, or sse.");
            }

            if (McpService.GetByName(Name) != null)
            {
                throw new InvalidOperationException($"MCP server '{Name}' already exists. Choose a different name or update its configuration in mcp.json.");
            }

            var server = new McpServerConfiguration
            {
                Type = transport,
                Url = Url,
                Command = Command,
                Args = ParseJson<List<string>>(Args, "args") ?? [],
                WorkingDirectory = Directory,
                Env = ParseJson<Dictionary<string, string>>(Env, "env") ?? [],
                EnvSecrets = ParseJson<Dictionary<string, string>>(EnvSecrets, "envsecrets") ?? [],
                HeaderSecrets = ParseJson<Dictionary<string, string>>(HeaderSecrets, "headersecrets") ?? []
            };

            McpService.Update(Name, server);
            UserInterfaceService.ShowGreen("MCP server added successfully! Authentication values will be read from Secrets when connecting.");
            if (server.EnvSecrets.Count > 0 || server.HeaderSecrets.Count > 0)
            {
                // The server will receive secrets, which BYO gives only to a definition a person approved.
                UserInterfaceService.ShowGrey($"It uses secrets, so a person must approve it before it is used: byo configuration secrets approve --mcp {Name}");
            }

            return Task.CompletedTask;
        }

        private static T? ParseJson<T>(string? value, string option) where T : class
        {
            if (value == null)
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<T>(value)
                    ?? throw new ArgumentException($"--{option} must not be JSON null.");
            }
            catch (JsonException)
            {
                var shape = typeof(T) == typeof(List<string>) ? "a JSON string array" : "a JSON object with string values";
                throw new ArgumentException($"--{option} must be {shape}.");
            }
        }
    }
}
