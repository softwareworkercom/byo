# MCP Server Configuration

Use `byo agents mcp add` to save a server for SDK consumers to connect to with `McpService.ConnectAsync`. Definitions are stored in `~/byo/mcp.json` alongside the other BYO files. Adding a server does not start a process, connect to the endpoint, or read authentication secrets.

[AI agents](agents.md) use these definitions by name: an agent receives only the servers it is composed from when you run it with `byo run agent`. Secret references are resolved for the run, and unsupported agent transport capabilities fail explicitly rather than omitting servers. An agent is given a way to reach each server, never its credentials; see [What reaches the agent](agents.md#mcp-tools).

A server that names secrets receives them only after a person approved its definition:

```bash
byo configuration secrets approve --mcp example
```

The approval covers the command or URL, the arguments, the working directory, the environment and the secrets the definition names, so any change to them needs a new approval. Without this, anything that can edit `mcp.json` could point a secret at a command or address of its own. Using an unapproved server in a terminal asks you to approve it on the spot; a script or an agent is refused. See [Who can read a secret](secrets.md#who-can-read-a-secret).

## HTTP server

```powershell
byo agents mcp add --name example --type http --url https://mcp.example.com/mcp --headersecrets '{"Authorization":"Mcp:Example:Authorization"}'
```

`--headersecrets` maps header names to **Secrets keys**, not credential values. Store the complete header value, including its authentication scheme, under the referenced key using a pipeline `InputAsSecret` step or the SDK's `SecretsService.Update` from a secure input flow. Secrets can be provisioned before or after adding the server; they must exist when connecting.

Use `--type sse` for a legacy HTTP+SSE server. Remote endpoints require HTTPS; HTTP is allowed for loopback addresses only.

## Stdio server

```powershell
byo agents mcp add --name local --command my-mcp-server --args '["--read-only","argument with spaces"]' --env '{"LOG_LEVEL":"warning"}' --envsecrets '{"API_TOKEN":"Mcp:Local:Token"}'
```

The default transport is `stdio`. `--command` is the executable, not a shell command line. Supply arguments as a JSON string array and optionally use `--directory` for the working directory. `--env` contains non-sensitive environment values. `--envsecrets` maps environment variable names to Secrets keys; credentials are decrypted only when starting the server process.

The examples use PowerShell single-quoted JSON arguments (also suitable for bash/zsh). JSON must reach BYO as one argument; use the quoting rules of your shell.

## Options

| Option | Description |
| --- | --- |
| `--name` | Required unique server name (case-insensitive) |
| `--type` | `stdio` (default), `http`, or `sse` |
| `--url` | Required for HTTP/SSE |
| `--command` | Required for stdio |
| `--args` | JSON array of stdio argument strings |
| `--directory` | Stdio working directory |
| `--env` | JSON object of non-sensitive stdio environment values |
| `--envsecrets` | JSON object mapping stdio environment names to Secrets keys |
| `--headersecrets` | JSON object mapping HTTP header names to Secrets keys |

HTTP options cannot be combined with stdio options. Invalid definitions are rejected without saving. Existing names are never overwritten by `agents mcp add`; edit `mcp.json` or use the SDK's `McpService.Update` to change a definition.

The configuration file is **plaintext**. Never put credentials in the URL, command, arguments, or `--env`, and never pass credential values in the Secrets-reference options. Only configure trusted endpoints and executables.

See the [storage format](export.md#mcp-servers) for the configuration schema.

## Connecting to MCP tools

`McpService` uses the official MCP C# client. Server definitions live in `~/byo/mcp.json`, alongside settings, secrets, commands and pipelines, not in the plugin directory. Add definitions from the command line with `byo agents mcp add`, or use the SDK below.

Store the complete authentication header value in Secrets, for example through a pipeline `InputAsSecret` step with storage key `Mcp:Example:Authorization`, or with `SecretsService.Update` from your own secure input flow. Configure the server from your handler or edit `mcp.json`:

```csharp
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;

McpService.Update("example", new McpServerConfiguration
{
    Type = McpTransportType.Http,
    Url = "https://mcp.example.com/mcp",
    HeaderSecrets = new() { ["Authorization"] = "Mcp:Example:Authorization" }
});

using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
await using var client = await McpService.ConnectAsync("example", cancellation.Token);
var tools = await client.ListToolsAsync(cancellationToken: cancellation.Token);
var result = await client.CallToolAsync("search", new Dictionary<string, object?>
{
    ["query"] = "example"
}, cancellationToken: cancellation.Token);
```

`GetList`, `GetByName`, `Update` (upsert), and `Delete` manage server definitions. Names are case-insensitive. Configuration reads never decrypt credentials; connecting resolves the exact Secrets keys without token replacement or logging their values, and only for a definition a person approved (`byo configuration secrets approve --mcp <name>`). Missing/empty secrets, an unapproved definition (`SecretAccessDeniedException`), invalid configuration, connection failures, and cancellation propagate as exceptions for the handler to report. Dispose the returned client with `await using` to close the connection and stop a stdio child process.

Supported transports are `http` (Streamable HTTP), `sse` (legacy HTTP+SSE), and `stdio`. HTTP requires HTTPS, except for loopback servers. `HeaderSecrets` maps header names to Secrets keys containing complete values (including the authentication scheme when needed). For stdio, set `Command`, optional `Args` and `WorkingDirectory`, non-sensitive `Env`, and `EnvSecrets` mapping environment variable names to Secrets keys. Secret environment variables are passed to the child process, not installed in the parent environment. The child also inherits the current process environment. Only configure trusted commands and endpoints.

Never put credentials in URLs, arguments, or `Env`; those fields are plaintext. Authentication belongs in `HeaderSecrets` or `EnvSecrets` references. A caller-owned `HttpClient` can be supplied with `ConnectAsync(name, httpClient, cancellationToken)` for custom HTTP handling; it remains owned by the caller.

See the [plugin development guide](building-a-plugin.md) for using SDK services in a handler.
