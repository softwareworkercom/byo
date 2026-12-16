# Building an agent plugin

A plugin can ship AI agents that users run with `byo run agent`. You define the agents in code with an `IAgentProvider`, and BYO registers them when it loads the plugin: there is no setup command for users to run and nothing is written to their `agents.json`. When the plugin is uninstalled, its agents go with it.

This guide builds `BYO.Plugin.TriageAgents`, which ships a ticket triage agent, from an empty folder to a working run. It assumes you know the basics of [building a plugin](building-a-plugin.md) and of [AI agents](agents.md).

## Table of Contents

- [How it works](#how-it-works)
- [Quick start](#quick-start)
  - [1) Create the project](#1-create-the-project)
  - [2) Register an agent](#2-register-an-agent)
  - [3) Pack and install](#3-pack-and-install)
  - [4) Run it](#4-run-it)
- [Shipping a Hub-and-Spoke package](#shipping-a-hub-and-spoke-package)
- [Defining an agent](#defining-an-agent)
- [MCP servers](#mcp-servers)
- [How BYO treats plugin agents](#how-byo-treats-plugin-agents)
- [Registering or installing](#registering-or-installing)
- [Troubleshooting](#troubleshooting)

## How it works

1. Your plugin contains a public class that implements `SoftwareWorker.BYO.SDK.Abstractions.IAgentProvider` and has a parameterless constructor.
2. Every `byo` command scans installed `BYO.Plugin.*` assemblies for command handlers. The same scan finds your provider; no registration call, manifest or attribute is needed.
3. The first time a command needs agents, BYO calls `GetAgents()` once and validates what it returns.
4. Your agents then behave like installed ones: `byo agents list` shows them with their plugin, `byo run agent` runs them, and `byo agents model list --name` asks their runtime for models.

A plugin can register agents, add [commands](building-a-plugin.md), or both. A plugin that only registers agents needs no command handler.

## Quick start

### 1) Create the project

Create a class library whose name starts with `BYO.Plugin.` and reference the `BYO.SDK` version that matches your CLI (`byo --version`). Agent providers need `BYO.SDK` 0.47.0 or later.

```bash
dotnet new classlib -n BYO.Plugin.TriageAgents
cd BYO.Plugin.TriageAgents
dotnet add package BYO.SDK --version 0.50.0
```

### 2) Register an agent

Replace the generated `Class1.cs` with a provider:

```csharp
using SoftwareWorker.BYO.SDK.Abstractions;
using SoftwareWorker.BYO.SDK.Model;

namespace BYO.Plugin.TriageAgents;

public sealed class TriageAgents : IAgentProvider
{
    public IEnumerable<Agent> GetAgents()
    {
        yield return new Agent
        {
            Name = "ticket-triager",
            Description = "Triages new support tickets and proposes an owner for each.",
            Bookmark = "Support",
            Runtime = new AgentRuntime { Tool = "claude", Model = "sonnet" },
            McpServers = ["tickets"],
            Instructions = """
                # Ticket triage

                For each new ticket, add a label and propose an owner. Never close a ticket.
                Report the tickets you could not triage at the end.
                """
        };
    }
}
```

`GetAgents` can return as many agents as the plugin ships. Agents can [extend](agents.md#how-composition-works) one another, or agents the user installed.

### 3) Pack and install

Pack into a local folder that is configured as a [package source](plugins.md#package-sources), then install from it, exactly as for any plugin:

```bash
byo configuration settings set --key System:Plugins:Sources --value '["<local feed folder>"]'
dotnet pack -c Release -o <local feed folder>
byo plugins install --package BYO.Plugin.TriageAgents
```

The install output lists `BYO.Plugin.TriageAgents.TriageAgents (agent provider)` under the detected handlers.

If you also build the CLI from source, a Debug build of it registers your agents straight from the plugin's build output, with no pack or install step. See [Testing local builds with a Debug CLI](building-a-plugin.md#testing-local-builds-with-a-debug-cli).

### 4) Run it

```bash
byo agents list
byo run agent --name ticket-triager --harness claude --model sonnet --task 'Triage the tickets opened today.'
```

`byo agents list` shows the agent in the `Support` bookmark with `Plugin: BYO.Plugin.TriageAgents`. `--task` is what the user asks the agent to do in that run; your instructions describe how it works, and the task says what to do now. For scheduled runs, users put a default request in the agent's `Prompt` setting instead. The working directory, permission policy and other run options come from [run settings](agents.md#run-settings), which users set for your agent as for any other. The run needs what the runtime's tool requires installed and signed in on the user's machine. Here that is Claude Code's ACP adapter, `npm install -g @agentclientprotocol/claude-agent-acp`, because Claude Code alone does not speak ACP; [Runtimes](agents.md#runtimes) lists what every tool needs, so tell your users which one your agents use.

## Shipping a Hub-and-Spoke package

Larger agents are easier to maintain as a [Hub-and-Spoke package](agents.md#hub-and-spoke-packages): a hub `<name>.md` with the agent's instructions, and spokes such as playbooks, templates and scripts that the agent reads when the hub says to. Ship the package folder inside the plugin and read it with `AgentService.ReadPackage`.

Put the package in the project:

```
BYO.Plugin.TriageAgents/
├── BYO.Plugin.TriageAgents.csproj
├── TriageAgents.cs
└── agents/
    └── ticket-triager/
        ├── ticket-triager.md
        └── playbooks/
            └── triage.md
```

Copy it next to the assembly, and into the same folder of the package:

```xml
<ItemGroup>
  <None Include="agents\**\*" CopyToOutputDirectory="PreserveNewest" Pack="true" PackagePath="lib\net10.0\agents" />
</ItemGroup>
```

`PackagePath` must name the `lib` folder of your target framework; the subfolders under `agents` are kept. `byo plugins install` copies that whole folder, subfolders included, into the plugin's install folder.

Read the package from beside the assembly:

```csharp
using SoftwareWorker.BYO.SDK.Abstractions;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Services;

namespace BYO.Plugin.TriageAgents;

public sealed class TriageAgents : IAgentProvider
{
    public IEnumerable<Agent> GetAgents()
    {
        var folder = Path.GetDirectoryName(typeof(TriageAgents).Assembly.Location)!;
        var triager = AgentService.ReadPackage(Path.Combine(folder, "agents", "ticket-triager"));
        triager.Bookmark = "Support";
        triager.Runtime = new AgentRuntime { Tool = "claude" };
        yield return triager;
    }
}
```

The hub's frontmatter supplies the name and description, and its body the instructions; set only the BYO parts (bookmark, runtime, base agent, MCP servers). BYO uses the package where the plugin installed it, without copying it into the agent library. When the agent runs, it is told where the package is and to resolve the hub's relative paths against it.

## Defining an agent

| Property | Purpose |
| --- | --- |
| `Name` | Required. Lowercase letters, digits and single hyphens. Pick a name unlikely to clash with other plugins, for example with a prefix |
| `Description` | Required, up to 1024 characters. Shown in listings and given to the model as the agent's role |
| `Bookmark` | Where the agent appears in the bookmark hierarchy, such as `Support` |
| `Runtime` | The AI tool that runs it: `Tool` (an ID from [Runtimes](agents.md#runtimes)), optionally `Command` and `Args` for a custom ACP launcher, and `Model` (see [Models](agents.md#models)). Users name the harness and model on every run with `--harness` and `--model`, so a runtime only records what the agent is meant for and keeps its `Command` and `Args` for runs on its own harness. Leave it null for an agent that runs on any tool |
| `Instructions` | Markdown instructions. Packages take them from the hub |
| `McpServers` | MCP server names from the user's configuration, or `Agent.All` for every server |
| `Extends` | Another agent to build on, installed or registered |

`AgentService.GetTools()` lists the valid tool IDs. Prefer a `Tool` over a hard-coded `Command`, so the agent runs with whichever installation of that tool the user has.

## MCP servers

Agents reference MCP servers by name, and the definitions, with their credentials, live in the user's MCP configuration. A provider cannot add servers. Either tell users which servers to add with [`byo agents mcp add`](mcp.md), or give your plugin a setup command that adds them with `McpService.Update` and asks for their secrets. An agent that names a missing server is listed with the problem, and its runs fail with the server's name instead of running without it.

## How BYO treats plugin agents

- **Validation:** every agent goes through the same checks as an installed one. An invalid agent is skipped with a warning naming your plugin; the others still register.
- **Failures:** if `GetAgents` throws, the plugin's agents are skipped with a warning and the CLI carries on.
- **Name clashes:** when two plugins register the same name, the first is used and a warning names both.
- **User overrides:** an agent the user installs with the same name, with `byo agents set`, takes precedence over yours. That is how users customise a plugin's agent; deleting their agent brings yours back.
- **Deleting:** `byo agents delete` does not offer plugin agents. They are removed by uninstalling the plugin.
- **Timing:** `GetAgents` runs once per `byo` process, when agents are first needed, and its results are kept. Keep it fast and free of side effects: read files the plugin ships, but do not call services or ask for input.

## Registering or installing

Plugins have two ways to give users agents:

| | `IAgentProvider` (register) | `AgentService.Install` (install) |
| --- | --- | --- |
| When it happens | Automatically, whenever the plugin is installed | When your code calls it, for example from a setup command |
| Where the agent lives | In memory, from the plugin | In the user's `agents.json` and agent library |
| On plugin upgrade | The new version's agents replace the old ones | Stays as installed until installed again |
| On plugin uninstall | Removed | Stays |
| User changes | Override with an agent of the same name | Edit with `byo agents set` |

Register agents that belong to the plugin and should track its versions. Install an agent when it is a starting point the user takes over.

## Troubleshooting

- **The agent does not appear in `byo agents list`.** Check that the assembly name starts with `BYO.Plugin.`, that the provider class is public and concrete with a parameterless constructor, and that the plugin references a `BYO.SDK` version with `IAgentProvider`. Look for warnings above the list, which name your plugin when an agent was skipped.
- **The plugin fails to install.** The install requires at least one command handler or agent provider in the `BYO.Plugin.*` assembly.
- **`No Hub-and-Spoke agent hub was found`.** The package folder did not reach the install folder. Check the `None` item's `PackagePath`, and that the hub is named after the agent (`agents/<name>/<name>.md`).
- **`Model '...' is not offered`.** Model IDs belong to a harness; list them with `byo agents model list --harness <id>`.

See [AI Agents](agents.md) for runtimes, composition, run settings, and what reaches the agent, and [Building a plugin](building-a-plugin.md) for commands and packaging.
