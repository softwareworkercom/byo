# AI Agents

An AI agent in BYO is a named, composable definition: an ACP runtime, Markdown instructions, chosen MCP servers, and optionally a base agent it extends. An agent can also be a **Hub-and-Spoke package**: a folder whose hub holds the agent's instructions and whose spokes (playbooks, templates, scripts, tests) the agent reads when the hub tells it to.

You manage agents with `byo agents` the same way you manage saved commands and pipelines, and plugins and other SDK consumers install them with `AgentService`. `byo run agent` finds an agent by its name and asks it to do the task you give with `--task`, through the [Agent Client Protocol (ACP)](https://agentclientprotocol.com/). It supplies exactly the MCP servers and packages the agent is composed from, streams the response, and closes the connection when the turn ends. Every run names the harness (the AI tool that runs the agent, such as Claude Code, Copilot or Codex) and the model with the required `--harness` and `--model` options; everything else about a run comes from [settings](#run-settings).

## Quick start

BYO does not install AI tools or sign you in to them. Before the first run, install what the agent's runtime needs from the [Runtimes](#runtimes) table and sign in to the tool. This example uses Claude Code, which BYO reaches through a separate ACP adapter, so installing Claude Code alone is not enough:

```powershell
npm install -g @agentclientprotocol/claude-agent-acp
byo agents model list --harness claude    # checks that the adapter starts and you are signed in
byo agents mcp add --name github --type http --url https://api.githubcopilot.com/mcp/ --headersecrets '{"Authorization":"Mcp:GitHub:Authorization"}'
byo agents set --path 'C:\Projects\Example\.github\agents\agent-architect' --folder Factory --harness claude --mcpservers github
byo run agent --name agent-architect --harness claude --model sonnet --task 'Design an agent that triages support tickets.'
```

To run agents on your own machine with no AI tool to install or sign in to, use the built-in `local` tool. See [Local models](#local-models).

## Managing agents

| Command | Purpose |
| --- | --- |
| `byo agents set` | Create an agent, or install a Hub-and-Spoke package with `--path`; when the name exists, confirm to replace it |
| `byo agents list` | List agents grouped by bookmark, showing packages and flagging any agent that cannot run |
| `byo agents delete` | Pick an agent through its bookmarks, confirm, and delete it with its package |
| `byo agents mcp add` | Add an MCP server agents can use. See [MCP Server Configuration](mcp.md) |
| `byo agents model list` | List the models an AI tool offers, by asking it over ACP. See [Models](#models) |
| `byo agents model download` | Download a model for the built-in `local` tool. See [Local models](#local-models) |

`set` options:

| Option | Description |
| --- | --- |
| `--path` | A Hub-and-Spoke package folder, or its hub `<name>.md`. The hub supplies the name, description and instructions |
| `--name` | Lowercase letters, digits, and single hyphens, unique across bookmarks. Required without `--path`; with it, must match the hub |
| `--description` | What the agent does, up to 1024 characters; the model sees it as the agent's role. Required without `--path` |
| `--folder` | Bookmark folder that organises the agent, such as `DevOps/Release` |
| `--instructions` / `--file` | Markdown instructions, inline or from a UTF-8 file. At most one, and not with `--path` |
| `--extends` | An existing base agent |
| `--harness` | Harness ID the agent is meant for. Runs on that harness keep `--command` and `--args`. See [Runtimes](#runtimes) |
| `--command` | ACP executable or adapter that runs the agent, instead of the tool's built-in launcher |
| `--args` | Launcher arguments as a JSON string array; replaces the default arguments |
| `--model` | Model ID meant for the agent, which `set` suggests in its run command; requires `--harness` or `--command`. Runs select the model they name with `--model`. See [Models](#models) |
| `--mcpservers` | Comma-separated MCP server names, or `*` for every server |

In an interactive terminal, `set` asks for a missing name or description. Replacing an existing agent asks for confirmation and replaces the whole definition: an option you leave out is cleared, not kept. Scripts cannot replace an agent; delete it first. The base agent must already exist. Missing MCP servers are accepted but reported, because the agent cannot run until they exist; `list` reports the same problems. `delete` is interactive, like deleting a command or pipeline, and an agent that others extend cannot be deleted until they are deleted or changed. Deleting an agent removes its installed package, never its MCP servers or base agent. Agents that plugins register are listed with their plugin and cannot be deleted; uninstall the plugin to remove them, or set an agent with the same name to override one. See [Building an agent plugin](building-an-agent-plugin.md).

## Hub-and-Spoke packages

A Hub-and-Spoke package is a folder named after its agent, in the layout Claude Code subagents use:

```
agent-architect/
├── agent-architect.md      # the hub: frontmatter plus the agent's instructions
├── playbooks/              # spokes, read on demand
├── templates/
├── scripts/
└── tests/
```

The hub starts with YAML frontmatter. BYO reads `name` (which must match the file name) and `description`, and uses the Markdown body as the agent's instructions. Claude Code-only fields such as `tools`, `model` and `version` are left in the hub and do not affect BYO runs.

`byo agents set --path` copies the whole package into the BYO library at `~/byo/agents/<name>/`, so the agent keeps working if the source folder moves. The installed hub is the single source of the agent's description and instructions: editing it there changes the agent, and `agents.json` stores only the BYO parts (bookmark, runtime, base agent, MCP servers). To pick up changes from the source folder, run `set --path` again. Symbolic links and junctions inside a package are refused.

When a packaged agent runs, BYO tells it where its package is and to read spokes only when the hub says to, resolving the hub's relative paths against the package folder, including paths written as `.claude/agents/<name>/...` or `.github/agents/<name>/...`. Agents that advertise ACP additional-directory support also receive the package folder as a workspace root, and no other library folder. Reading spokes and running their scripts use the agent's own tools and are subject to its permissions.

## Running agents

```powershell
byo run agent --name agent-architect --harness claude --model sonnet --task 'Design an agent that triages support tickets.'
byo run agent --name release-reviewer --harness codex --model gpt-5 --task "Review the $branch branch and list the blockers."
byo run agent
```

`--name` finds the agent. Names are unique across bookmarks, so `run agent` takes no `--folder`. In an interactive terminal, leave out `--name` to pick an agent through its bookmarks. Scripts must supply `--name`. The interactive shell completes agent names and the `--harness` IDs.

`--harness` and `--model` are required: every run names the harness that runs the agent and the model it selects, whatever the agent was saved with. A script that leaves either out fails before anything starts; an interactive run asks for them.

- `--harness` names a harness from the [runtime list](#runtimes) and starts that harness's built-in launcher. When the agent's own runtime is for the same harness, its `Command` and `Args` are kept, so a custom launcher still works.
- `--model` names one of the models the harness offers; `byo agents model list --harness <id>` lists them. `--model default` keeps the harness's own default model, for a harness that does not let clients choose one. See [Models](#models).

While the agent works, BYO streams its reply and shows each tool call on one grey line: `Tool: <title>` once the call's input is known, and `Tool failed: <title>` if it fails. The run ends with the [run meter](#run-meter-and-budgets) line.

### Asking for a task

`--task` is the request: what you want the agent to do in this run. It is sent to the agent exactly as written, after the agent's role and instructions, so quoted template syntax such as `{{name}}` reaches it unchanged; use your shell's variables to fill in values.

Without `--task`, the run uses the agent's `Prompt` or `PromptFile` [run setting](#run-settings), which suits scheduled and repeated runs. With neither, an interactive run asks what the agent should do, and a script fails with a message naming `--task`.

### Run settings

Besides `--name`, `byo run agent` takes only `--task` and the required `--harness` and `--model`. Everything else about a run is read from `System:Agents:<agent>:<Option>`, then from the shared default `System:Agents:<Option>`, so you can set a default for every agent and override it for one. Blank values count as unset.

| Option | Description |
| --- | --- |
| `Prompt` | The request to use when `--task` is not given, such as the task of a scheduled run. Set this or `PromptFile` |
| `PromptFile` | UTF-8 file holding the request to use when `--task` is not given |
| `Directory` | Existing session working directory; defaults to the current directory |
| `Auth` | ACP authentication method ID advertised by the agent |
| `Permissions` | `prompt`, `deny`, or `allow`; `allow` also runs GitHub Copilot in its Autopilot mode. See [Permissions](#permissions-authentication-and-cancellation) |
| `Timeout` | Positive integer seconds for the run, up to 4294967; default `3600` (one hour). See [cancellation](#permissions-authentication-and-cancellation) |
| `MaxTurns` | Positive whole number: the most turns the agent may take. See [Run meter and budgets](#run-meter-and-budgets) |
| `MaxCostUsd` | Positive amount of US dollars, such as `2.50`: the most the run may cost, as the agent reports it. See [Run meter and budgets](#run-meter-and-budgets) |

The harness and model are not run settings: every run names them with `--harness` and `--model`. A run that still finds the earlier `Tool` or `Model` setting ignores it and warns, naming the key to remove.

```powershell
byo configuration settings set --key System:Agents:Permissions --value deny
byo configuration settings set --key System:Agents:release-reviewer:PromptFile --value 'C:\Prompts\release-review.md'
byo configuration settings set --key System:Agents:release-reviewer:Directory --value 'C:\Projects\Example'
byo configuration settings set --key System:Agents:release-reviewer:MaxCostUsd --value 2.50
byo run agent --name release-reviewer --harness claude --model sonnet --schedule 1d
```

The scheduled run above has no `--task`, so it uses the `PromptFile` setting each day. Settings values go through [token replacement](token-replacement.md), so a `Prompt` setting can use `{{Key}}` tokens from settings, secrets, built-in values, and `--Key value` overrides on the `run` command line, and `{{File:path}}` tokens that insert a file; `--task` text is not replaced. Errors name the setting key that held the bad value. A setting whose value names a secret sends that secret to the agent, so, like a command that uses one, it must be approved with [`byo configuration secrets approve`](secrets.md#configuration-secrets-approve).

### Run meter and budgets

Each run ends with a line that says what it used:

```text
Run: 7 turns · 45,210 tokens (1,002 in, 4,208 out, 40,000 cached) · $0.3812 · 1m 23s
```

BYO reads each number where the agent reports it over ACP, and says `not reported` for one the agent does not report:

| Number | Where it comes from |
| --- | --- |
| Turns | The times the agent asked its model. The built-in `local` agent counts its own. For other agents, BYO counts a turn each time the agent starts answering again after its tool calls have all finished |
| Tokens | The `usage` the agent returns when the prompt ends (input, output, reasoning and cached tokens), or the `_meta.quota` token count that the Claude and Codex adapters add to it. Tokens arrive only at the end of the run |
| Cost | The cost in the agent's `usage_update` notifications, which is the session's total so far, in US dollars or the agent's own unit, such as credits. The `local` agent reports `$0.00`, since the model runs on your machine. GitHub Copilot sends no cost over ACP, so when the prompt ends BYO asks its `/usage` command and takes the AI credits it states, such as `0.18 AI Credits`. The answer is not shown, and it costs nothing, since Copilot answers it without its model |
| Time | BYO's own clock, from starting the agent to the end of the run |

The `MaxTurns` and `MaxCostUsd` [run settings](#run-settings) set a budget for a run. BYO checks the budget against the agent's reports as they arrive:

- When the agent begins one turn more than `MaxTurns`, or reports a cost above `MaxCostUsd`, BYO sends `session/cancel`, refuses the agent's further permission requests, and waits up to 10 seconds for the agent to end its turn, so that the meter still gets its final report. Then the run fails with a message that names the setting, such as `BYO stopped the agent: turn 21 began and 'System:Agents:MaxTurns' allows 20 turns.`
- A budget can only stop a run when the agent reports what it limits during the run. Claude Code's adapter reports its cost only when the prompt ends, so `MaxCostUsd` cannot stop a Claude run part way through. When an agent finishes over its budget, the run keeps its result and BYO warns that it went over.
- When an agent reports no cost, or reports it in another unit, BYO warns that `MaxCostUsd` was not checked.

## Composing agents

An agent is stored in `~/byo/agents.json` and built from parts BYO already manages. Each part is optional except the name and description:

| Part | What it is |
| --- | --- |
| Runtime | The ACP agent that runs it: an AI tool ID, an ACP adapter command, or both, with optional arguments |
| Instructions | Markdown that defines the agent's role and how it works; a package's hub body |
| MCP servers | Names of servers in the [MCP configuration](mcp.md), or `*` for all of them |
| Extends | Another installed agent to build on |
| Bookmark | Where the agent sits in the bookmark hierarchy |

MCP servers are references, not copies: credentials stay in Secrets, and an update to a server reaches every agent that uses it. Servers can be added before or after the agent. A server that uses secrets must be approved before an agent can use it, and again after its definition changes: `byo configuration secrets approve --mcp <name>`.

### How composition works

When an agent runs, BYO follows its `extends` chain to the root base agent and combines the definitions:

- **Runtime:** the nearest one wins. An agent that defines a runtime replaces its base's runtime entirely. Fields are not merged.
- **Instructions:** all of them, base first, each under a heading with its agent's name, so later agents can refine earlier ones. A packaged agent's section also says where its package is.
- **MCP servers:** the union, base first, without duplicates. Composition only adds; an agent cannot remove something its base includes.
- **`*`** expands when the agent runs, so it includes servers added after the agent was installed.

A missing base agent, package hub, or MCP server fails the run with its name, instead of running without it. Circular chains are rejected when installed and when run.

Every run names its harness with `--harness`, so an agent with no runtime anywhere in its chain is portable: each teammate runs it on the harness they have installed.

### Installing agents from the SDK

Plugins and other SDK consumers install agents with `AgentService`, in `SoftwareWorker.BYO.SDK.Services`. To ship agents with a plugin so they are available as soon as it is installed, register them with an `IAgentProvider` instead; see [Building an agent plugin](building-an-agent-plugin.md). For example, a plugin's setup command can register the MCP server it needs, then install a Hub-and-Spoke package it ships, or a plain agent:

```csharp
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;

McpService.Update("tickets", new McpServerConfiguration
{
    Type = McpTransportType.Http,
    Url = "https://tickets.example.com/mcp",
    HeaderSecrets = new() { ["Authorization"] = "Tickets:Authorization" }
});

// A Hub-and-Spoke package: the hub supplies the name, description and instructions.
var triager = AgentService.ReadPackage(Path.Combine(pluginDirectory, "agents", "ticket-triager"));
triager.Bookmark = "Support";                            // optional; organises the agent like commands and pipelines
triager.Extends = "team-base";                           // optional; must already be installed
triager.Runtime = new AgentRuntime { Tool = "claude", Model = "sonnet" };  // optional; runs still name their tool and model
triager.McpServers = ["tickets"];
AgentService.Install(triager, overwrite: true);

// A plain agent defined in code.
AgentService.Install(new Agent
{
    Name = "release-notes",
    Description = "Drafts release notes from merged pull requests.",
    Runtime = new AgentRuntime { Tool = "copilot" },
    Instructions = "# Release notes\n\nGroup changes by area. Never publish."
}, overwrite: true);
```

Users then ask them for tasks with `byo run agent --name ticket-triager --harness claude --model sonnet --task 'Triage the new tickets.'`.

| Member | Purpose |
| --- | --- |
| `ReadPackage(path)` | Reads a package folder or hub into an `Agent` with its name, description, instructions and `DirectoryPath`, without installing it |
| `Install(agent, overwrite)` | Validates and saves a definition, copying its package into the library when `DirectoryPath` is set. It throws when the agent exists and `overwrite` is false, when the runtime names an unknown AI tool, when the description or instructions differ from the hub, when the base agent is not installed, or when the chain would be circular |
| `GetList()` / `GetByName(name)` | Read installed definitions. `GetByName` returns `null` when the agent is absent. A packaged agent's `DirectoryPath` is its library folder |
| `Compose(name)` | Returns a `ComposedAgent`: the lineage from the root base agent, the effective runtime, and the resolved MCP server definitions that a run supplies |
| `Delete(name)` | Removes an agent and its installed package. It throws when the agent is absent or another agent extends it |
| `GetTools()` | The AI tool IDs a runtime can name, with the launcher each one starts. `IsBuiltIn` marks the tool BYO runs itself, `local` |

Agent names use lowercase letters, digits, and single hyphens. `Agent.All` is the `*` wildcard. Each definition is an independent copy, so changing a returned object does not change storage until you install it again; reinstalling an installed packaged agent keeps its package. See [the storage format](export.md#ai-agents) for `agents.json`.

Installed agents are trusted configuration. Their instructions and package files are given to the model as trusted context, and they can name any MCP server you have configured. Only install agents from plugins and people you trust.

## Runtimes

The `--harness` option of `byo run agent`, and a runtime's `Tool`, name one of these harness IDs. Each starts the command shown, which BYO talks to over ACP. BYO does not install any of them: install what the third column lists, make sure the command is on `PATH`, and sign in with the tool before the first run. The last row, `local`, is the exception: it is BYO's own ACP agent for [local models](#local-models), so there is nothing to install or sign in to.

Most tools speak ACP from their own CLI. Claude Code, Codex and Amp do not: BYO reaches them through an **ACP adapter**, a separate program that translates between ACP and the tool, so their rows install the adapter. The `npm` installs need [Node.js](https://nodejs.org/).

| Tool ID | Command | What to install |
| --- | --- | --- |
| `claude` | `claude-agent-acp` | Adapter: `npm install -g @agentclientprotocol/claude-agent-acp`. It includes Claude Code and uses the same Claude sign-in |
| `codex` | `codex-acp` | Adapter: `npm install -g @agentclientprotocol/codex-acp`. It includes Codex and signs in with ChatGPT or an API key (`CODEX_API_KEY` or `OPENAI_API_KEY`) |
| `copilot` | `copilot --acp` | GitHub Copilot CLI: `npm install -g @github/copilot` |
| `gemini` | `gemini --acp` | Gemini CLI: `npm install -g @google/gemini-cli` |
| `qwen` | `qwen --acp` | Qwen Code: `npm install -g @qwen-code/qwen-code` |
| `opencode` | `opencode acp` | OpenCode, from [opencode.ai](https://opencode.ai) |
| `cline` | `cline --acp` | Cline CLI: `npm install -g cline` |
| `augment` | `auggie --acp` | Auggie CLI: `npm install -g @augmentcode/auggie` |
| `amp` | `amp-acp` | Adapter: `npm install -g amp-acp`, plus the [Amp CLI](https://ampcode.com/manual#get-started), signed in with `amp login` |
| `cursor` | `cursor-agent acp` | Cursor CLI; see [Cursor's ACP documentation](https://cursor.com/docs/cli/acp) |
| `devin` | `devin acp` | Devin CLI; see [docs.devin.ai/cli](https://docs.devin.ai/cli) |
| `droid` | `droid exec --output-format acp-daemon` | Factory Droid: `npm install -g droid` |
| `goose` | `goose acp` | goose, from [block.github.io/goose](https://block.github.io/goose/) |
| `junie` | `junie --acp=true` | Junie's ACP build, from [JetBrains/junie-acp-release](https://github.com/JetBrains/junie-acp-release/releases) |
| `kilo` | `kilo acp` | Kilo CLI: `npm install -g @kilocode/cli` |
| `kimi` | `kimi acp` | Kimi Code: `npm install -g @moonshot-ai/kimi-code` |
| `kiro` | `kiro-cli acp` | Kiro CLI; see [kiro.dev](https://kiro.dev/docs/cli/acp/). The ACP registry lists macOS and Linux builds only |
| `mistral-vibe` | `vibe-acp` | Mistral Vibe, which includes `vibe-acp`: `uv tool install --python 3.14 mistral-vibe` (needs [uv](https://docs.astral.sh/uv/)) |
| `local` | Built into BYO | Nothing. Download a model with `byo agents model download`. See [Local models](#local-models) |

To check a runtime before using it in an agent, run `byo agents model list --harness <id>`: it starts the command, opens a session and lists the tool's models without sending a prompt. If the shell reports that the command is not recognized, or BYO reports that the agent disconnected while waiting for `initialize`, the command is not installed or not on `PATH`; a failure after that point usually means you are not signed in. Sign in with the tool's own CLI, or name an ACP authentication method with the `Auth` [run setting](#run-settings).

Commands and packages follow the [ACP agent registry](https://agentclientprotocol.com/registry) as of 5 December 2026, and vendor documentation. Availability and platform support depend on the installed version.

A runtime's `Command` replaces the tool's launcher with one executable (a path or a name on `PATH`, never a shell command string), and `Args` replaces the default arguments; a custom command defaults to none. Its optional `Model` records the model meant for the agent, which `byo agents set` suggests in its run command; runs select the model they name with `--model`. See [Models](#models). A runtime can also be a `Command` alone, for an ACP adapter that is not in the list, but `byo run agent` only starts a runtime's `Command` when the run names the runtime's `Tool`. The command must speak ACP v1 over stdio; BYO never falls back to a plain-text CLI invocation. A run on any other tool starts that tool's built-in launcher instead.

### Local models

The `local` tool is BYO's own ACP agent. It is part of BYO: there is no AI tool, adapter or server to install, and no account to sign in to. It runs models inside the BYO process on Microsoft's [Foundry Local](https://learn.microsoft.com/azure/foundry-local/) runtime, which ships inside `byo`. The prompt, the agent's instructions and the files the agent reads stay on your machine. BYO uses the network only to read the model catalog and to download a model, and what an MCP server receives is up to that server.

```powershell
byo agents model list --harness local            # the models you can download, and the ones you have
byo agents model download --model qwen3-4b    # once; about 3 GB
byo agents set --name local-helper --description 'Answers on this machine.' --harness local --model qwen3-4b
byo run agent --name local-helper --harness local --model qwen3-4b --task 'Summarise README.md in five lines.'
```

Models come from the Foundry Local model catalog. BYO lists the chat models that support tools, because an agent needs tools to read files and use MCP servers; each row shows whether the model is downloaded, its size, and its context window. A model ID is the catalog's alias, such as `qwen3-4b` or `phi-4-mini`. Name one with `--model` when you run an agent, as for any other tool, or use `--model default` for the `System:Local:Model` setting below; see [Models](#models).

Models are gigabytes in size, so BYO downloads one only when you run `byo agents model download`, never as a side effect of a run. A run on a model that is not downloaded fails with the command to run. In an interactive terminal, leave out `--model` to pick from the models you do not have yet. Downloads are kept in `~/byo/local/models`; delete a model's folder there to remove it. Each run loads its model into memory and frees it when the run ends.

These settings configure the tool for every agent that uses it. All are optional:

| Setting | Description |
| --- | --- |
| `System:Local:Model` | The model to use when a run selects none. Defaults to the model you downloaded last, so set it to keep runs on the same model after you download another |
| `System:Local:Acceleration` | `cpu`, the default, or `gpu`. With `gpu`, the first use downloads a GPU runtime of about 30 MB, and models run in their GPU builds, which are separate downloads: run `byo agents model download` again after you change this |
| `System:Local:ModelDirectory` | Where downloaded models are kept, instead of `~/byo/local/models` |

The model works with these tools:

- `read_file` and `list_directory` read text files and folders in the session's working directory and in the agent's own Hub-and-Spoke package folders. They do not ask for permission, and they refuse every other path.
- `write_file` creates or replaces a file in the working directory only, and asks for permission each time. An agent cannot change its installed package.
- `byo` runs one BYO command in the working directory and gives the model what it prints, so a local model can run the `byo ...` commands its instructions name, such as `byo factory board search`, as Claude and Copilot do in their shells. The model writes the command as you would type it at the `byo>` prompt. Each call asks for permission, and the request shows the command. The command gets no input, so it cannot stop to ask a question, and it runs as an agent's command, so it refuses to show a secret. Its output is cut short to fit the model's context window, and a command that fails gives the model its output and exit code. This tool is not a shell: it runs only BYO, without pipes or redirections.
- Every tool of the MCP servers the agent is composed from, offered to the model as `<server>__<tool>`. Each call asks for permission. A server that cannot be reached fails the run before the model is loaded.

Permission requests follow your [permission policy](#permissions-authentication-and-cancellation). When an operation is denied, the model is told, and it carries on without it. Apart from BYO commands, the agent cannot run commands, and it does not take images.

Things to know about local models:

- **Model size.** Small models are quick to download and start, but the smallest, such as `qwen3-0.6b`, often misuse tools or reason in circles. Use them to check your setup, and a model of about 4 billion parameters or more for real tasks.
- **Context window.** Each model has its own, shown in the model list. A conversation that outgrows it fails the run with an error that says so; nothing is dropped to make it fit. BYO returns long files and tool results to the model in parts sized for the model's window.
- **Reply length.** BYO puts no limit on the tokens of a reply: before each reply it gives the model all the room the conversation leaves in the context window, instead of the shorter default the runtime uses, such as 2048 tokens. The model writes until it is done, and a reply that fills the window fails the run rather than passing as complete.
- **Speed.** Models run on the processor unless `System:Local:Acceleration` is `gpu`. Runs stop after the `Timeout` run setting, one hour by default, so raise it for large models or long tasks.
- **Turns.** The agent reports each turn as it begins, with the tokens the runtime counted and a cost of `$0.00`, so the [run meter](#run-meter-and-budgets) shows exact numbers and `MaxTurns` stops the model as soon as it begins one turn more than the limit. Without `MaxTurns`, a prompt stops after 50 turns.
- **Platforms.** Windows and Linux on x64 and ARM64, and macOS on Apple silicon. On an Intel Mac the tool reports that local models are not available.
- **Telemetry.** BYO turns off the runtime's non-essential telemetry.
- **Launcher.** `local` has no launcher, so a runtime that names it cannot have `Args`. A runtime with a `Command` runs that command as the ACP agent instead of the built-in one.

## Models

Each AI tool decides which models it offers, so model IDs are specific to a tool. List them by asking the tool:

```powershell
byo agents model list --harness claude
byo agents model list --name release-reviewer
```

`--harness` asks a harness from the [runtime list](#runtimes). `--name` asks the agent's saved runtime, with its `Auth` and `Directory` [run settings](#run-settings); it fails for an agent without one. In an interactive terminal, leave out both to pick a harness. The command starts the harness, opens an ACP session, prints each model's ID, name and description, marks the harness's default, and closes the session; it sends no prompt. The tool must be installed and signed in, as for a run; see [Runtimes](#runtimes) for what each tool needs.

Every run names its model with the required `--model`, next to the `--harness` it belongs to:

```powershell
byo run agent --name release-reviewer --harness claude --model haiku --task 'Summarise the release notes.'
byo run agent --name release-reviewer --harness copilot --model default --task 'Summarise the release notes.'
```

A model saved with the agent's runtime (`byo agents set --harness claude --model sonnet`) only records what the agent is meant for: `set` prints it in the run command it suggests, and runs never fall back to it. `--model default` keeps the harness's own default model, which is the only choice for a harness that does not let clients choose a model.

BYO selects the model on the session before sending the prompt, using ACP session config options (the option with category `model`), or the `models` field and `session/set_model` request of agents built on the earlier protocol. The run fails before the prompt is sent when the tool does not offer the model, listing the models it does offer, or when the tool does not let clients choose a model at all. A model the tool already uses by default is not set again.

## What reaches the agent

An agent receives its role and instructions, then the prompt, plus exactly the MCP servers and package folders it is composed from.

### Instructions

The agent's role and instructions come first. ACP has no system prompt field, so they are sent as leading text context that tells the model it is acting as that agent. All instructions count toward the agent's context budget; provider context-limit errors are reported rather than silently dropping instructions. A packaged agent's spokes are not sent up front; the agent reads them when its hub says to.

### MCP tools

Every MCP server the agent composes is supplied in `session/new`. The agent is given a way to reach each server, never the server's credentials:

- **A local (stdio) server** is given as BYO's private relay and a ticket made for the run. The agent starts the relay, and the relay redeems the ticket with the `byo` that started the agent, over a private pipe, for the command to run, its arguments, working directory and environment, `EnvSecrets` included. The values go from that `byo` to the relay and into the server's environment. The relay also carries the working directory, which ACP has no field for: relative server working directories are resolved against the session directory. It starts the configured executable using BYO's existing MCP transport, including its Windows command-shim handling.
- **A remote (HTTP or SSE) server with `HeaderSecrets`** is given as an address on this machine (`http://127.0.0.1:<port>` with the server's own path) and a token made for the run. A proxy inside `byo` adds the secret headers and passes everything else through, streaming. It answers only requests that carry the token, and it stops when the run ends. A remote server without secret headers is given as it is.

A ticket is answered only for the `byo` executable, and what it starts is decided by `byo`, not by what the agent passes on. A ticket or token is worth nothing once the run ends. BYO's own `local` agent runs inside `byo`, so it alone connects to remote servers directly.

BYO checks the agent's advertised transport capabilities and fails explicitly if a configured transport is unsupported; it never silently leaves out a server. MCP connection, discovery, and tool execution are performed by the agent. Supplying a definition does not guarantee that the agent successfully connects to that server; inspect its output and tool updates. A legacy SSE server that answers with an absolute message address, rather than a relative one, sends the agent past the proxy, and the agent's requests then reach it without the secret headers.

`EnvSecrets` and `HeaderSecrets` are resolved only for the run, using the exact encrypted Secrets keys, and only for a server definition that a person approved with [`byo configuration secrets approve`](secrets.md#configuration-secrets-approve): otherwise anything that can edit `mcp.json` could point a secret at a command or address of its own. Missing or empty secrets, and unapproved definitions, fail the run rather than falling back to settings or unauthenticated access.

An agent can still use every tool of the servers it is given, with your credentials, so compose an agent only from the servers it needs. Only run trusted agents and adapters: they receive package content and workspace access, and their provider may receive your prompt, instructions, and tool results. See [Who can read a secret](secrets.md#who-can-read-a-secret) for what an agent that runs `byo` can and cannot do.

## Permissions, authentication, and cancellation

Interactive terminals default to the `prompt` permission policy: BYO displays the agent's operation details and asks before selecting an `allow_once` option. Scripts and redirected sessions default to `deny`, never block for approval, and display denied operations. `prompt` is rejected without an interactive terminal.

For trusted unattended automation, explicitly opt in for one agent or for all of them:

```powershell
byo configuration settings set --key System:Agents:release-reviewer:Permissions --value allow
```

`allow` approves offered one-time operations for the run. BYO never selects `allow_always` or `reject_always`; if a compatible one-time option is absent, it responds with a cancelled permission outcome. This policy applies to ACP permission requests, not to an agent's own preapproved operations, native configuration, or sandbox. An agent definition cannot change the policy.

Under `allow`, BYO also switches a tool that has a mode for working without asking into that mode, since every operation would be approved anyway. GitHub Copilot's is **Autopilot**: Copilot then runs the task to completion without sending permission requests, and the run shows `Using GitHub Copilot's Autopilot mode`. If the session does not offer the mode, or Copilot refuses the switch (for example, because a managed policy disables bypass modes), the run goes on in Copilot's own mode, and BYO approves each request. Under `prompt` and `deny`, Copilot stays in its Agent mode and asks, and BYO answers as the policy says. BYO advertises no client filesystem or terminal capabilities; the agent uses its own tools, and unsupported client requests receive a JSON-RPC method-not-found response.

Existing CLI authentication is normally reused. If an agent supports an ACP authentication flow that does not require client terminal support, the `Auth` setting names the advertised method to invoke before creating the session. Otherwise log in using the agent's normal CLI and retry. Authentication failures include guidance instead of triggering an automatic login flow.

Ctrl+C or the timeout stops the agent the way a [budget](#run-meter-and-budgets) stop does: once a session exists, BYO sends `session/cancel`, refuses the agent's further permission requests, and waits up to 10 seconds for the agent to end its turn, so that the run meter still gets its final report. Then it closes the transport and shuts down the agent process. A timeout fails the run with a message that names the `Timeout` setting to raise. Protocol-version mismatches, agent errors, unexpected disconnections, malformed responses, budget stops, and stop reasons other than `end_turn` are reported as failed runs. Sessions are not persisted or resumed.
