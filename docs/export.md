# CLI Storage

BYO CLI stores configuration and user data locally in your home directory, using JSON files and agent package folders.

## Table of Contents

- [Storage Location](#storage-location)
- [File Structure](#file-structure)
- [File Formats](#file-formats)
  - [Secrets](#secrets)
  - [Commands](#commands)
  - [Settings](#settings)
  - [Files](#files)
  - [Pipelines](#pipelines)
  - [MCP Servers](#mcp-servers)
  - [AI Agents](#ai-agents)

## Storage Location

BYO CLI stores all data in your local home directory under `byo`:

**Windows**

```powershell
$env:USERPROFILE\byo
# Typically: C:\Users\<YourUsername>\byo
```

**macOS / Linux**

```bash
~/byo
# Typically: /home/<YourUsername>/byo
```

Relative paths in [`{{File:path}}` tokens](token-replacement.md#file-tokens) are resolved against this folder, so you can keep the files they read here, in a folder of your own such as `~/byo/prompts/`.

## File Structure

The `byo` folder contains the following files and directories:

```
~/byo/
├── commands.json      # All saved shell commands
├── settings.json      # All saved settings (non-sensitive key-value pairs)
├── workflows.json     # All saved multi-step pipelines
├── secrets.json       # Encrypted secrets (encrypted at rest)
├── approvals.json     # The commands, settings and MCP servers a person approved to receive secrets (signed)
├── seal.json          # Only while secrets are sealed: their key, encrypted under your passphrase
├── files.json         # Paths of text files saved with `byo configuration files set`, by key (no contents)
├── mcp.json           # MCP server definitions and Secrets key references (no credentials)
├── agents.json        # Installed AI agents: runtime, instructions, MCP servers, base agent and bookmark
├── agents/            # Installed Hub-and-Spoke agent packages, one folder per agent
├── shell_history.txt  # Interactive shell history (lines that look sensitive are not saved)
└── plugins/           # Installed plugins
    ├── packages/      # Downloaded NuGet packages
    └── bin/           # Extracted plugin assemblies, scanned at startup
```

## File Formats

### Secrets

**File:** `secrets.json`

**Format:**

Secrets are stored in encrypted JSON format. The file contains key-value pairs where values are encrypted using hybrid encryption:

```json
{
  "Demo:DataGovApiKey": "encrypted-base64-value",
  "Database:Password": "encrypted-base64-value"
}
```

**Encryption Details:**

For small values (≤ 446 bytes):
- **Algorithm:** RSA-OAEP with SHA-256
- **Key Size:** 4096-bit RSA key
- **Padding:** OAEP with SHA-256

For larger values (> 446 bytes):
- **Hybrid Encryption:** AES-GCM + RSA-OAEP
- **AES:** 256-bit key, GCM mode with 96-bit nonce
- **RSA:** 4096-bit key (encrypts the AES key)
- **Authentication:** 128-bit authentication tag

**Key Management:**

- The RSA private key is generated on first use and stored in the operating system credentials store for maximum security
- The key is kept only in that store. If the store cannot be read or written, every command that uses a secret fails with an error that names the store; the key is never written to a file. On Linux the store needs `secret-tool` (package `libsecret-tools`) and a running Secret Service such as GNOME Keyring
- The key is bound to the machine using hardware identifiers
- Key derivation uses PBKDF2 with SHA-256 (600,000 iterations)
- Each encryption operation uses a random salt for additional security

**Security Notes:**

- Secrets are encrypted at rest using a machine-bound RSA key
- `byo configuration secrets list` shows keys only. `byo configuration secrets show` decrypts and displays one secret, for a person; see [Who can read a secret](secrets.md#who-can-read-a-secret)
- Secrets are decrypted when referenced during pipeline execution via token replacement, in commands a person approved
- The credentials store is readable by any program that runs as you. `byo configuration secrets seal` moves the key out of it into `seal.json`, encrypted under a passphrase, and then only BYO's secrets broker holds it, while you have secrets unlocked; see [Sealing secrets](secrets.md#sealing-secrets). While secrets are sealed, the store holds the marker `byo:sealed` in place of the key
- The encryption key is machine-bound and cannot be transferred to another machine. To use secrets on another computer, move them with `byo configuration secrets export` and `byo configuration secrets import`; see [Sharing secrets with another computer](secrets.md#sharing-secrets-with-another-computer)
- Access to secrets requires access to the local machine where the key is stored
- To inspect the stored key, open the operating system vault (its credentials store) and look for `byo-key`:
  - **Windows:** Open **Credential Manager** from Start, then check **Windows Credentials** and **Generic Credentials**.
  - **macOS:** Open **Keychain Access** from Applications > Utilities, then search for `byo-key`.
  - **Linux:** Open your desktop keyring or secret service manager, then search for `byo-key`.

### Commands

**File:** `commands.json`

**Format:**

```json
[
  {
    "Name": "Build Solution",
    "Executable": "dotnet build",
    "Directory": "C:\\Projects\\MySolution",
    "Shell": 7,
    "Bookmark": "DevOps/Build",
    "CreatedAt": "2025-01-15T10:30:00Z",
    "UpdatedAt": null
  },
  {
    "Name": "API Health Check",
    "Executable": "curl.exe -H 'Authorization: Bearer {{ApiToken}}' '{{ApiBaseUrl}}/health'",
    "Directory": null,
    "Shell": 0,
    "Bookmark": "Monitoring/API",
    "CreatedAt": "2025-01-15T11:00:00Z",
    "UpdatedAt": null
  }
]
```

**Key Fields:**

- `Name` (string): Display name of the saved command
- `Executable` (string): The shell command to execute (may include `{{tokenName}}` placeholders)
- `Directory` (string|null): Working directory for command execution
- `Shell` (number|null): Shell type: `0` Windows PowerShell, `1` Cmd, `2` Wsl, `3` Mxc, `4` Bash, `5` Zsh, `6` Sh, `7` cross-platform PowerShell (`pwsh`). `null` uses the platform default: Windows PowerShell on Windows, zsh on macOS, bash on Linux. Pipeline `ExecuteCommand` steps store `CommandShell` the same way
- `Bookmark` (string|null): Hierarchical folder path (e.g., `DevOps/Deploy`)
- `CreatedAt` / `UpdatedAt` (ISO 8601 datetime): When the command was created and last updated

### Settings

**File:** `settings.json`

**Format:**

```json
{
  "Database:Host": "localhost",
  "Database:Port": "5432",
  "Demo:DataGovApiBaseUrl": "https://www.data.gov.au/data/api/3/action",
  "Environment": "development",
  "ApiBaseUrl": "https://api.example.com"
}
```

**Notes:**

- Settings are stored as a flat key-value dictionary
- Keys use dot notation for logical grouping (e.g., `Database:Host`, `Database:Port`)
- Values are strings and unencrypted
- Use hierarchical naming conventions for organization
- Keys under the `System:` prefix configure `byo` itself: for example `System:Alias` and `System:SkipAliasPrompt` (see [alias](alias.md)) and `System:Plugins:Sources` (see [plugins](plugins.md#package-sources))

### Files

**File:** `files.json`

**Format:**

```json
{
  "Demo:SearchBody": "C:\\Projects\\Example\\requests\\search.json",
  "Prompts:ReleaseReview": "C:\\Users\\<YourUsername>\\prompts\\release-review.md"
}
```

**Notes:**

- Files saved with [`byo configuration files set`](files.md) are stored as a flat dictionary of key to the file's full path, like settings
- Only the path is stored. The file is read each time a `{{Key}}` token uses it, so it must stay at that path; moving it needs `configuration files set` again
- A file's contents are not encrypted or treated as secrets; keep sensitive values in secrets
- A key is unique across `settings.json`, `secrets.json` and `files.json`
- Earlier versions of BYO stored a copy of the file's contents as the value. Such a value is never read as a path: delete the key and save the path again

### Pipelines

**File:** `workflows.json`

**Format:**

```json
[
  {
    "name": "Deploy to Production",
    "bookmark": "DevOps/Deployment",
    "steps": [
      {
        "stepType": "Message",
        "prompt": "Starting production deployment",
        "color": "Cyan",
        "waitForEnter": false
      },
      {
        "stepType": "YesNoQuestion",
        "prompt": "Proceed with production deployment?",
        "interruptOnNo": true
      },
      {
        "stepType": "InputAsSetting",
        "prompt": "Enter deployment version",
        "storageKey": "Deploy:Version"
      },
      {
        "stepType": "ExecuteCommand",
        "commandName": "Build Solution",
        "commandExecutable": null,
        "commandDirectory": null,
        "commandShell": null,
        "runAsync": false
      }
    ],
    "createdAt": "2025-01-15T14:30:00Z"
  }
]
```

**Step Types:**

- `Message`: Display text with optional color and pause
- `YesNoQuestion`: Ask for confirmation; optionally interrupt on "No"
- `InputAsSetting`: Prompt for input and save as a setting
- `InputAsSecret`: Prompt for input and save securely (encrypted)
- `ExecuteCommand`: Run a saved or inline command

### MCP Servers

**File:** `mcp.json` (created when the SDK saves a server definition)

```json
{
  "mcpServers": {
    "remote": {
      "type": "http",
      "url": "https://mcp.example.com/mcp",
      "headerSecrets": {
        "Authorization": "Mcp:Example:Authorization"
      }
    },
    "local": {
      "type": "stdio",
      "command": "my-mcp-server",
      "args": ["--read-only"],
      "env": { "LOG_LEVEL": "warning" },
      "envSecrets": { "API_TOKEN": "Mcp:Local:Token" }
    }
  }
}
```

Server names are case-insensitive. `type` accepts `stdio` (the default), `http` (Streamable HTTP), or `sse` (legacy HTTP+SSE). Stdio also accepts an optional `workingDirectory`. HTTP URLs must use HTTPS, except for loopback addresses. HTTP and stdio options cannot be mixed; unknown configuration fields are rejected.

This file is **not encrypted**. `headerSecrets` and `envSecrets` contain exact keys in the encrypted `secrets.json` store, not credentials or `{{Token}}` expressions. Header secrets hold complete header values, such as `Bearer <token>`. Use a pipeline `InputAsSecret` step for masked input, or `SecretsService.Update` from a secure input flow. Use `env` only for non-sensitive values; do not put authentication data in URLs or arguments. Missing or empty secrets fail the connection rather than falling back to anonymous access.

Add server definitions with [`byo agents mcp add`](mcp.md). See [Connecting to MCP tools](mcp.md#connecting-to-mcp-tools) for the SDK API that connects to configured servers.

### AI Agents

**File:** `agents.json` (created when the first agent is installed)
**Directory:** `agents/` (one folder per installed Hub-and-Spoke package)

```json
{
  "agents": {
    "agent-architect": {
      "description": "Designs, specifies, scaffolds and verifies subagents.",
      "bookmark": "Factory",
      "runtime": { "tool": "claude", "model": "sonnet" },
      "mcpServers": [],
      "instructions": "",
      "package": true
    },
    "team-base": {
      "description": "Team conventions for every agent.",
      "runtime": { "tool": "claude" },
      "mcpServers": ["github"],
      "instructions": "Follow the team handbook."
    },
    "release-reviewer": {
      "description": "Reviews a release candidate against the checklist.",
      "bookmark": "Release",
      "extends": "team-base",
      "runtime": { "tool": "copilot", "command": "C:\\Tools\\copilot.cmd", "args": ["--acp"] },
      "mcpServers": [],
      "instructions": "# Release review\n\nReport blockers first."
    }
  }
}
```

Agent names are the keys and use lowercase letters, digits, and single hyphens. `description` is required; every other field is optional. `bookmark` places the agent in the bookmark hierarchy. `extends` names another installed agent. `runtime` needs a `tool` ID, a `command`, or both; `args` replaces the launcher's default arguments, and `model` is the model ID to select (see [Models](agents.md#models)). `mcpServers` holds names from `mcp.json`, or `"*"` for all of them. The definitions hold references only, never credentials. Unknown fields are rejected. See [composition rules](agents.md#how-composition-works).

`"package": true` marks a [Hub-and-Spoke package](agents.md#hub-and-spoke-packages) installed at `agents/<name>/`, whose hub `agents/<name>/<name>.md` is the source of its description and instructions; its stored `instructions` stay empty. Run options for agents live in `settings.json` under `System:Agents:`. See [Run settings](agents.md#run-settings).
