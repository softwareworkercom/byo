# 🚨 Testers Needed: Linux and macOS

We are currently looking for testers on **Linux** and **macOS**. If you can help validate the CLI behavior on these platforms, please open an issue or share feedback.

# BYO CLI

### Your tools. Your workflows. Your CLI.

Save the commands you trust, chain them into pipelines, hand the rest to the AI tool you already use, and call the whole thing by your own name.

[![CI](https://github.com/softwareworkercom/byo/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/softwareworkercom/byo/actions/workflows/ci.yml)
[![.NET](https://img.shields.io/badge/.NET-10-blueviolet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)
[![Issues](https://img.shields.io/github/issues/softwareworkercom/byo)](https://github.com/softwareworkercom/byo/issues)
[![Stars](https://img.shields.io/github/stars/softwareworkercom/byo?style=social)](https://github.com/softwareworkercom/byo/stargazers)

⭐ **Give us a star to support the project**

[Get Started](#get-started-in-seconds) · [Building a plugin](#building-a-plugin) · [Documentation](#documentation) · [Getting Started Guide](docs/getting-started.md)

---

## Your tools

BYO works with what you already have instead of replacing it.

- **Your shell.** Each [saved command](docs/bookmarks.md) runs in the shell you choose for it: Windows PowerShell, PowerShell 7, Cmd, WSL or MXC.
- **Your AI coding tool.** [AI agents](docs/agents.md) run on Claude Code, GitHub Copilot, Codex, Gemini CLI and [more](docs/agents.md#runtimes), over the [Agent Client Protocol](https://agentclientprotocol.com/), with the sign-in you already have.
- **Your local model.** The built-in `local` tool runs agents on [local models](docs/agents.md#local-models) inside BYO itself, with nothing else to install or sign in to.
- **Your MCP servers.** Combine instructions, [MCP servers](docs/mcp.md) and other agents into an agent, or install a Hub-and-Spoke package. An agent reaches exactly the servers you give it, and credentials come from your encrypted secrets, never the prompt.
- **Your package feeds.** Install [plugins](docs/plugins.md) from NuGet.org, from your own feeds such as Azure Artifacts or GitHub Packages, or from a local folder.
- **Your machine.** Commands, settings and secrets stay in your home folder, secrets [encrypted at rest](docs/secrets.md). No account, no sync service, no hosted backend.

## Your workflows

Save what you already do by hand, run it by name, and hand the steps no script covers to an AI agent.

- **Never lose a command again.** Save the exact [commands](docs/bookmarks.md) that worked and run them by name. No more digging through notes, Slack messages or shell history to remember flags and scripts.
- **Automate the boring stuff.** Turn repetitive setup, deployment and debugging steps into [pipelines](docs/pipelines.md) that run in a single invocation.
- **Hand off the rest.** When a step can't be scripted, tell an [AI agent](docs/agents.md) what to do in your own words and it works out the steps. Your permission policy decides whether each operation asks you first, is denied or is allowed.
- **Runs on its own.** Repeat a command, pipeline or agent [on a schedule](docs/schedule.md), or run it [in the background](docs/async.md).
- **Runs like everything else.** Agents sit in your bookmarks next to your commands and pipelines, and run by name like them.
- **Secrets stay local.** Sensitive values are [encrypted at rest](docs/secrets.md) on your machine and filled in when a command runs.

## Your CLI

Give it your own name, add your own commands and agents, and let the SDK do the plumbing.

- **Your name.** An [alias](docs/alias.md) gives the CLI your product's or team's name, in every shell it finds on your machine.
- **Your commands.** [Plugins](#building-a-plugin) add your own command groups and agents, so your software is ready for developers, automation and AI agents alike.

Building a production-ready CLI from scratch means repeatedly solving the same problems:

- Authentication
- Configuration
- Secrets
- Command parsing
- Validation
- Logging
- Error handling
- Output formatting
- Updates
- Platform support

The BYO SDK takes care of the infrastructure so you can focus on what actually matters: **your software's capabilities.** The `byo` CLI is itself built with the SDK, and is the reference for what you get.

## AI is only as reliable as its tools

An agent reasons, but tools do the work, and they have to behave the same way every time. A good CLI is already built for what agents need:

- **Discoverable.** Agents can understand commands and capabilities.
- **Composable.** Commands can be combined into pipelines.
- **Automatable.** CLIs work naturally with scripts, CI/CD and automation.
- **Deterministic.** The same command produces predictable results.
- **Readable by machines.** Structured JSON output makes results easy for software and agents to consume.
- **Local and secure.** CLIs can run alongside the developer, their code and their existing authentication environment.
- **Cheaper in tokens.** Agents discover a CLI on demand through `--help` and can filter its output before it reaches the model. A typical MCP setup loads every tool definition into the context up front and passes every result through it.

Anthropic's engineering team describes those two costs, and the same remedy of on-demand discovery and filtering results before they reach the model, in [Code execution with MCP](https://www.anthropic.com/engineering/code-execution-with-mcp).

The CLI isn't going away. It's evolving.

## Automate the known. Master the unknown.

One automation platform combining deterministic execution and AI-powered reasoning to handle the entire spectrum of business processes. Every process sits somewhere between fully known and entirely new: run the known exactly as written, hand the rest to an agent that reasons through it, and keep your commands, settings and secrets on your own machine.

*Precision where it matters. Intelligence where it counts.*

---

## Get Started in Seconds

Run a single command to install. Works across all major platforms.

**macOS / Linux**

```bash
curl -fsSL https://github.com/softwareworkercom/byo/releases/latest/download/install.sh | bash
```

**Windows (PowerShell)**

```powershell
iwr -useb https://github.com/softwareworkercom/byo/releases/latest/download/install.ps1 | iex
```

> The installers detect your OS/architecture, download the matching binary, verify its SHA256 checksum, and add it to your PATH.

Then run:

```bash
byo --help
```

## Building a plugin

A plugin is a NuGet package that adds your own command groups to `byo`. Write command handlers against `BYO.SDK`, pack, install, and your commands appear in `byo --help`, the interactive shell, scripts and CI alongside the built-in ones.

- **[Building a plugin](docs/building-a-plugin.md)**: Quick start, the command model, parameters, SDK services, packaging and troubleshooting
- **[Building an agent plugin](docs/building-an-agent-plugin.md)**: Ship AI agents in a plugin, registered in code, for users to run with `byo run agent`
- **[AI agent skill](docs/ai-agent-skill.md)**: A reusable skill file that helps agents guide users to the right BYO commands, pipelines, or plugins

## Documentation

BYO CLI is built around six command groups:

- **[run](docs/run.md)**: Execute saved commands, pipelines, or installed [AI agents](docs/agents.md)
- **[bookmarks](docs/bookmarks.md)**: Manage saved shell commands, organised in bookmarks
- **[pipelines](docs/pipelines.md)**: Manage multi-step automation pipelines
- **configuration**: Everything `byo` keeps for your commands to use, and its own name
  - **[configuration settings](docs/settings.md)**: Manage configuration key-value pairs
  - **[configuration secrets](docs/secrets.md)**: Manage encrypted sensitive values
  - **[configuration files](docs/files.md)**: Save the paths of text files under a key, such as request bodies, scripts and prompts, and insert their current contents with `{{Key}}`
  - **[configuration alias](docs/alias.md)**: Give the CLI your own name
- **[plugins](docs/plugins.md)**: Discover, install, and uninstall plugins from NuGet.org, your own NuGet feeds or local folders
- **[agents](docs/agents.md#managing-agents)**: Create, list, and delete AI agents, install Hub-and-Spoke agent packages, list the models AI tools offer, and add the [MCP servers](docs/mcp.md) they use

Prefer to stay in BYO? Run **[byo](docs/shell.md)** without arguments to open an interactive shell with autocompletion, syntax highlighting and history.

**[Token replacement](docs/token-replacement.md)** resolves `{{Key}}` against settings, secrets, saved files, built-in values, and command-line overrides when a command runs, and `{{File:path}}` inserts the contents of a file on disk.

### Built-in flags

These flags are available on executable commands where applicable:

- **[schedule](docs/schedule.md)**: Repeat a command on a schedule
- **[async](docs/async.md)**: Run a command in the background

### SDK guides

- **[MCP](docs/mcp.md#connecting-to-mcp-tools)**: Connect to configured servers, discover tools, and call them from SDK handlers
- **[AI Agents](docs/agents.md#installing-agents-from-the-sdk)**: Install composable agents and Hub-and-Spoke packages that users run with `byo run agent`

### Data Storage

- **[storage](docs/export.md)**: Learn where BYO CLI stores your data and understand the file formats

Secrets can be set directly with `byo configuration secrets set`, or collected during a run by a pipeline `InputAsSecret` step. Either way they are encrypted at rest and referenced with token replacement. To use them on another computer, on any operating system, move them with [`byo configuration secrets export` and `byo configuration secrets import`](docs/secrets.md#sharing-secrets-with-another-computer).

All commands follow a consistent pattern: `byo <group> <action> [options]`

For a complete walkthrough with a practical example check out the [Getting Started Guide](docs/getting-started.md). For agent-led onboarding, use the [AI agent skill](docs/ai-agent-skill.md).

## Community

- 🐞 Report bugs and request features in [Issues](https://github.com/softwareworkercom/byo/issues)
- 💬 Share ideas in [Discussions](https://github.com/softwareworkercom/byo/discussions)

## License

This project is licensed under the [MIT License](LICENSE).
