using ModelContextProtocol.Client;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.CLI.Service.Agents;

internal static class AgentService
{
    public static async Task RunAsync(AgentTarget target, string prompt, string directory, string? authMethod,
        Action<string> writeText, Action<string> reportActivity,
        Func<JsonElement, CancellationToken, Task<string?>> selectPermission, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        directory = Path.GetFullPath(directory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Agent working directory '{directory}' does not exist.");
        }

        var servers = McpService.GetList();
        var skills = SkillService.GetList();
        var promptBlocks = BuildPrompt(prompt, skills);
        var factory = AcpTransport.Create(new StdioClientTransportOptions
        {
            Name = target.DisplayName,
            Command = target.Command ?? throw new ArgumentException("An ACP launcher is required."),
            Arguments = target.Arguments,
            WorkingDirectory = directory,
            StandardErrorLines = Console.Error.WriteLine,
            ShutdownTimeout = TimeSpan.FromSeconds(2)
        });
        await using var transport = await factory.ConnectAsync(cancellationToken);
        var client = new AcpClient(transport, writeText, reportActivity, selectPermission);
        try
        {
            var initialized = await client.RequestAsync("initialize", new
            {
                protocolVersion = 1,
                clientCapabilities = new { },
                clientInfo = new { name = "byo", version = typeof(AgentService).Assembly.GetName().Version!.ToString() }
            }, cancellationToken);
            if (initialized.GetProperty("protocolVersion").GetInt32() != 1)
            {
                throw new NotSupportedException("The agent did not negotiate ACP protocol version 1.");
            }

            if (authMethod != null)
            {
                if (!initialized.TryGetProperty("authMethods", out var methods)
                    || !methods.EnumerateArray().Any(method => method.GetProperty("id").GetString() == authMethod))
                {
                    throw new ArgumentException($"The agent does not offer authentication method '{authMethod}'. Log in using its CLI first, or choose an advertised ACP method.");
                }
                await client.RequestAsync("authenticate", new { methodId = authMethod }, cancellationToken);
            }

            var parameters = new JsonObject
            {
                ["cwd"] = directory,
                ["mcpServers"] = BuildMcpServers(servers, initialized, directory)
            };
            if (skills.Count > 0 && HasCapability(initialized, "sessionCapabilities", "additionalDirectories"))
            {
                parameters["additionalDirectories"] = new JsonArray(JsonValue.Create(Path.GetFullPath(SkillService.SkillsDirectoryPath)));
            }

            var session = await client.RequestAsync("session/new", parameters, cancellationToken);
            var sessionId = session.GetProperty("sessionId").GetString()
                ?? throw new InvalidDataException("The ACP agent did not return a session ID.");
            client.SetSession(sessionId);
            reportActivity($"Loaded {servers.Count} BYO MCP server(s) and {skills.Count} skill(s).");
            var result = await client.RequestAsync("session/prompt", new { sessionId, prompt = promptBlocks }, cancellationToken);
            var stopReason = result.GetProperty("stopReason").GetString();
            if (stopReason != "end_turn")
            {
                throw new InvalidOperationException($"The ACP prompt stopped with reason '{stopReason}' instead of completing.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await client.CancelAsync(timeout.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException)
            {
                reportActivity("The agent could not acknowledge cancellation; closing its transport.");
            }
            throw;
        }
    }

    internal static JsonArray BuildPrompt(string prompt, IReadOnlyList<AiSkill> skills)
    {
        var blocks = new JsonArray();
        if (skills.Count > 0)
        {
            blocks.Add(new JsonObject
            {
                ["type"] = "text",
                ["text"] = "The following trusted skills are configured in BYO. Apply relevant instructions. Supporting files remain in each skill's directory; resolve relative resource paths from that directory, not the workspace."
            });
            foreach (var skill in skills)
            {
                blocks.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = $"Skill: {skill.Name}\nDescription: {skill.Description}\nDirectory: {Path.GetFullPath(skill.DirectoryPath)}\n\n{skill.Instructions}"
                });
            }
        }
        blocks.Add(new JsonObject { ["type"] = "text", ["text"] = prompt });
        return blocks;
    }

    internal static JsonArray BuildMcpServers(IReadOnlyDictionary<string, McpServerConfiguration> servers,
        JsonElement initialized, string directory)
    {
        var result = new JsonArray();
        foreach (var (name, server) in servers)
        {
            if (server.Type == McpTransportType.Stdio)
            {
                var environment = new Dictionary<string, string>(server.Env);
                foreach (var (variable, key) in server.EnvSecrets)
                {
                    environment.Add(variable, ResolveSecret(key));
                }
                if (environment.Keys.Contains(AcpStdioBridge.ConfigurationVariable, StringComparer.OrdinalIgnoreCase))
                {
                    throw new ArgumentException($"MCP server '{name}' uses reserved environment variable '{AcpStdioBridge.ConfigurationVariable}'.");
                }

                var workingDirectory = server.WorkingDirectory == null ? directory : Path.GetFullPath(server.WorkingDirectory, directory);
                if (!Directory.Exists(workingDirectory))
                {
                    throw new DirectoryNotFoundException($"MCP server '{name}' working directory does not exist.");
                }
                environment.Add(AcpStdioBridge.ConfigurationVariable, JsonSerializer.Serialize(
                    new AcpStdioBridge.Launch(server.Command!, server.Args.ToArray(), workingDirectory)));
                var invocation = AcpStdioBridge.GetInvocation();
                result.Add(JsonSerializer.SerializeToNode(new
                {
                    name,
                    command = invocation.Command,
                    args = invocation.Arguments,
                    env = environment.Select(pair => new { name = pair.Key, value = pair.Value }).ToArray()
                }));
            }
            else
            {
                var type = server.Type == McpTransportType.Http ? "http" : "sse";
                if (!HasCapability(initialized, "mcpCapabilities", type))
                {
                    throw new NotSupportedException($"The ACP agent does not support the {type} transport required by BYO MCP server '{name}'. No servers were omitted.");
                }
                result.Add(JsonSerializer.SerializeToNode(new
                {
                    type,
                    name,
                    url = server.Url,
                    headers = server.HeaderSecrets.Select(pair => new { name = pair.Key, value = ResolveSecret(pair.Value) }).ToArray()
                }));
            }
        }
        return result;
    }

    private static bool HasCapability(JsonElement initialized, string group, string name) =>
        initialized.TryGetProperty("agentCapabilities", out var capabilities)
        && capabilities.TryGetProperty(group, out var values)
        && values.TryGetProperty(name, out var value)
        && value.ValueKind is JsonValueKind.True or JsonValueKind.Object;

    private static string ResolveSecret(string key)
    {
        var value = SecretsService.Get(key);
        return !string.IsNullOrWhiteSpace(value) ? value
            : throw new InvalidOperationException($"MCP authentication secret '{key}' is missing or empty.");
    }
}
