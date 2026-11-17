# CLI Agents over ACP

Use `byo agents run` to send a prompt to an installed CLI agent through the [Agent Client Protocol (ACP)](https://agentclientprotocol.com/). BYO starts a fresh stdio session, supplies its configured MCP servers and skill instructions, streams the agent's response, and closes the connection when the turn ends.

## Quick start

Install and authenticate your agent or ACP adapter first. BYO does not install agents, download adapters, or sign you into providers automatically.

```powershell
byo agents list
byo agents run --agent copilot --prompt 'Use the release skill to review this project.'
byo agents run --agent claude --file '.\prompt.md' --directory 'C:\Projects\Example'
byo agents run --agent codex --prompt 'Summarize this repository.' --timeout 600
```

`--agent` uses the same case-insensitive IDs as `byo skills targets`. Skill-directory support does **not** mean every tool implements ACP: targets without a built-in launcher require an installed ACP adapter supplied through `--command`.

### Detecting installed agents

`byo agents list` shows every target with a **Status**:

- **Installed** (listed first): the target's built-in launcher (see below) was found on `PATH`. The `Found at` column shows the resolved file. On Windows the search honours `PATHEXT`, so npm-style `.cmd` shims count.
- **Supported**: the launcher was not found, or the target has no built-in launcher and needs `--command`. It can still be used once its agent or adapter is installed.

Detection only checks for the launcher executable. It does not start the agent, so it does not verify sign-in, version, or ACP compatibility, and it never reports a target without a built-in launcher as installed. For example, having the `claude` CLI installed does not make `claude` show as Installed until the `claude-agent-acp` adapter is on `PATH`. An agent installed outside `PATH` still works with `--command` even though it is listed as Supported.

### Built-in launchers

| Target ID | Command |
| --- | --- |
| `claude` | `claude-agent-acp` (the ACP adapter, not `claude`) |
| `codex` | `codex-acp` (the ACP adapter, not `codex`) |
| `copilot` | `copilot --acp` |
| `gemini` | `gemini --acp` |
| `qwen` | `qwen --acp` |
| `opencode` | `opencode acp` |
| `cline` | `cline --acp` |
| `augment` | `auggie --acp` |
| `amp` | `amp-acp` (ACP adapter) |
| `cursor` | `cursor-agent acp` |
| `devin` | `devin acp` |
| `droid` | `droid exec --output-format acp-daemon` |
| `goose` | `goose acp` |
| `junie` | `junie --acp=true` |
| `kilo` | `kilo acp` |
| `kimi` | `kimi acp` |
| `kiro` | `kiro-cli acp` |
| `mistral-vibe` | `vibe-acp` |

Launch conventions follow the [ACP agent registry](https://agentclientprotocol.com/registry) and vendor documentation. Availability and platform support depend on the installed agent version. An executable must be on `PATH`, or supplied as a path. You can override any target's launcher and arguments:

```powershell
byo agents run --agent claude --command 'C:\Tools\claude-agent-acp.exe' --prompt 'Review this code.'
byo agents run --agent windsurf --command my-installed-acp-adapter --args '["--stdio","argument with spaces"]' --prompt 'Review this project.'
```

An override must actually speak ACP v1 over stdio. BYO never falls back to a plain-text CLI invocation. `--command` is one executable, not a shell command string. `--args` is a JSON string array that replaces, rather than appends to, built-in arguments. With a custom `--command`, arguments default to an empty array. Quoting must pass the JSON as one argument; the examples use PowerShell single quotes, also suitable for bash/zsh.

## Options

| Option | Description |
| --- | --- |
| `--agent` | Required target ID from `agents list` |
| `--prompt` | Prompt text; supply exactly one of `--prompt` or `--file` |
| `--file` | UTF-8 prompt file, resolved from the current directory |
| `--directory` | Existing session working directory; defaults to the current directory |
| `--command` | Installed ACP executable/adapter override |
| `--args` | JSON array of launcher argument strings |
| `--auth` | ACP authentication method ID advertised by the agent |
| `--permissions` | `prompt`, `deny`, or `allow`; see below |
| `--timeout` | Positive integer seconds for the run, up to 4294967; default `300` |

## Reusing BYO configuration

### MCP tools

Every definition from BYO's [MCP configuration](mcp.md) is supplied in `session/new`. Stdio arguments, working directories, environment values, and Secrets references are preserved. BYO uses a private stdio relay for local servers because ACP does not have a per-server working-directory field. Relative server working directories are resolved against the session directory. The relay starts the configured executable using BYO's existing MCP transport, including its Windows command-shim handling.

HTTP and SSE servers are passed using their ACP transport definitions. BYO checks the agent's advertised transport capabilities and fails explicitly if a configured transport is unsupported; it never silently leaves out a server. MCP connection, discovery, and tool execution are performed by the agent. Supplying a definition does not guarantee that the agent successfully connects to that server; inspect its output and tool updates.

`EnvSecrets` and `HeaderSecrets` are resolved only for the run, using the exact encrypted Secrets keys. Resolved credentials are delivered to the agent over its private stdio connection, not placed in the model prompt, launcher arguments, vendor configuration, or BYO configuration files. Only run trusted agents/adapters: they receive these credentials, skill content, and workspace access, and their provider may receive your prompt, skill instructions, and tool results. Missing or empty secrets fail the run rather than falling back to settings or unauthenticated access.

### Skills

Every skill in the [BYO library](skills.md) contributes its name, description, full Markdown instructions, and absolute bundle directory as ACP text context, before the exact user prompt. ACP has no standard skills-installation field, so this works independently of vendor-specific skill discovery. No `skills install` step is required and existing vendor skills/configuration are not changed.

Supporting scripts, references, and assets remain in the original bundle directory. The prompt tells the agent to resolve relative resources there; agents advertising ACP additional-directory support also receive the BYO skills root as an additional workspace root. Reading those resources depends on the agent's own filesystem tools and permissions. BYO does not execute bundled scripts itself. All library instructions count toward the agent's context budget; provider context-limit errors are reported rather than silently dropping skills.

## Permissions, authentication, and cancellation

Interactive terminals default to `--permissions prompt`: BYO displays the agent's operation details and asks before selecting an `allow_once` option. Scripts and redirected sessions default to `deny`, never block for approval, and display denied operations. `--permissions prompt` is rejected without an interactive terminal.

For trusted unattended automation, explicitly opt in:

```powershell
byo agents run --agent copilot --prompt 'Run the release checks.' --permissions allow
```

`allow` approves offered one-time operations for this run. BYO never selects `allow_always` or `reject_always`; if a compatible one-time option is absent, it responds with a cancelled permission outcome. This policy applies to ACP permission requests, not to an agent's own preapproved operations, native configuration, or sandbox. BYO advertises no client filesystem or terminal capabilities; the agent uses its own tools, and unsupported client requests receive a JSON-RPC method-not-found response.

Existing CLI authentication is normally reused. If an agent supports an ACP authentication flow that does not require client terminal support, `--auth <advertised-method-id>` invokes it before creating the session. Otherwise log in using the agent's normal CLI and retry. Authentication failures include guidance instead of triggering an automatic login flow.

Ctrl+C or the timeout sends `session/cancel` when a session exists, then closes the transport and shuts down the agent process. Protocol-version mismatches, agent errors, unexpected disconnections, malformed responses, and stop reasons other than `end_turn` are reported as failed runs. Sessions are not persisted or resumed by these commands.
