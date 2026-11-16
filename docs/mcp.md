# MCP Server Configuration

Use `byo mcp add` to save a server for SDK consumers to connect to with `McpService.ConnectAsync`. Definitions are stored in `~/byo/mcp.json` alongside the other BYO files. Adding a server does not start a process, connect to the endpoint, or read authentication secrets.

## HTTP server

```powershell
byo mcp add --name example --type http --url https://mcp.example.com/mcp --headersecrets '{"Authorization":"Mcp:Example:Authorization"}'
```

`--headersecrets` maps header names to **Secrets keys**, not credential values. Store the complete header value, including its authentication scheme, under the referenced key using a workflow `InputAsSecret` step or the SDK's `SecretsService.Update` from a secure input flow. Secrets can be provisioned before or after adding the server; they must exist when connecting.

Use `--type sse` for a legacy HTTP+SSE server. Remote endpoints require HTTPS; HTTP is allowed for loopback addresses only.

## Stdio server

```powershell
byo mcp add --name local --command my-mcp-server --args '["--read-only","argument with spaces"]' --env '{"LOG_LEVEL":"warning"}' --envsecrets '{"API_TOKEN":"Mcp:Local:Token"}'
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

HTTP options cannot be combined with stdio options. Invalid definitions are rejected without saving. Existing names are never overwritten by `add`; edit `mcp.json` or use the SDK's `McpService.Update` to change a definition.

The configuration file is **plaintext**. Never put credentials in the URL, command, arguments, or `--env`, and never pass credential values in the Secrets-reference options. Only configure trusted endpoints and executables.

See the [storage format](export.md#mcp-servers) and [SDK connection example](building-a-plugin.md#connecting-to-mcp-tools).
