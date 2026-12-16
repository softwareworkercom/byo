# BYO CLI Adoption Skill

Use this skill when a user wants help adopting BYO CLI, turning repeated terminal work into saved commands or pipelines, running an AI agent from BYO, or deciding whether a capability belongs in a BYO plugin.

## Goal

Help the user get from a natural-language task to a working BYO setup quickly, with the fewest moving parts that still fit the job.

## What BYO is for

- Save repeatable shell commands with `byo bookmarks set`
- Store reusable configuration with `byo configuration settings set`
- Store sensitive values with `byo configuration secrets set` or pipeline secret input steps
- Refer to reusable text files, such as request bodies, scripts and prompts, by key with `byo configuration files set`. BYO saves only the path and reads the file each time `{{Key}}` uses it
- Orchestrate multi-step automation with `byo pipelines set`
- Define AI agents with `byo agents set`, including Hub-and-Spoke agent packages, and the MCP servers they use with `byo agents mcp add`
- Run saved commands, pipelines, or agents with `byo run`
- Extend the CLI with NuGet plugins built against `BYO.SDK`

## Agent behavior

1. Start from the user's outcome, not from BYO features.
2. Prefer the simplest BYO building block that solves the problem:
   - one repeatable shell command -> saved command
   - multiple repeatable steps -> pipeline
   - a task that needs an AI coding agent's judgement, with set instructions and tools -> agent
   - new executable capability with its own command surface -> plugin
3. Ask only the questions needed to produce correct commands:
   - what task should become reusable
   - whether the task is one command or many steps
   - which shell should run the saved command (`WindowsPowerShell`, `CrossPlatformPowerShell` for PowerShell 7+, `Cmd`, or `Wsl`)
   - which values should become settings or secrets
   - whether the user wants an interactive pipeline or a plugin
4. Produce concrete `byo` commands the user can run immediately.
5. End with verification steps such as `byo bookmarks list`, `byo pipelines list`, `byo agents list`, `byo plugins list`, or a `byo run` command.

## Decision guide

### Use a saved command when

- The user already has a shell command that works
- The main problem is remembering flags, paths, or arguments
- Token replacement with `{{Key}}` is enough to parameterize it

Typical pattern:

```bash
byo bookmarks set --name "<name>" --folder "<bookmark>" --shell WindowsPowerShell --executable "<command with {{Tokens}}>"
```

### Use a pipeline when

- The task has multiple steps
- The user needs messages, confirmation, or secret collection
- Several saved commands must run in sequence

Typical flow:

1. Save any repeatable shell commands first.
2. Create the pipeline with `byo pipelines set`.
3. Add steps in the order the task should run.
4. Run it with `byo run pipeline`.

### Use an agent when

- The task needs judgement, such as reviewing, triaging or drafting, rather than a fixed script
- The user has an AI coding tool that speaks ACP, such as Copilot or Gemini, or one BYO reaches through an ACP adapter, such as Claude Code or Codex, or wants the task to stay on their machine, which BYO's built-in `local` tool does with a downloaded model
- The same role, instructions and MCP tools should be reused, or the user already has a Hub-and-Spoke agent folder (a hub `<name>/<name>.md` with playbooks, templates and scripts)

Typical flow:

1. Make sure the tool's ACP command is installed and signed in; BYO does not install it. Claude Code and Codex need a separate adapter (`npm install -g @agentclientprotocol/claude-agent-acp` or `@agentclientprotocol/codex-acp`). `byo agents model list --harness <id>` checks that it starts. The `local` tool is built in and needs only a model downloaded with `byo agents model download --model <id>`. See the Runtimes table in docs/agents.md for every tool.
2. Add any MCP servers the agent needs with `byo agents mcp add`, keeping credentials in secrets.
3. Create the agent with `byo agents set`, or install a Hub-and-Spoke package with `byo agents set --path`.
4. Put run options in settings under `System:Agents:<name>:` (`Directory`, `Permissions`, `Timeout`, `MaxTurns` and `MaxCostUsd` budgets, and `Prompt` or `PromptFile` as the default request for scheduled runs). The harness and model are not settings: each run names them. Each run ends with a `Run:` line of the turns, tokens, cost and time it used. List the models a harness offers with `byo agents model list --harness <id>`.
5. Ask it for a task with `byo run agent --name <name> --harness <id> --model <id> --task "<what to do>"`. `--harness` and `--model` are required on every run (`--model default` keeps the harness's own model).

### Use a plugin when

- The user wants a new BYO command group
- The capability should be discoverable in `byo --help`
- Shelling out is not the right abstraction
- The logic belongs in .NET code and should use SDK services
- The plugin should ship AI agents for users to run: implement `IAgentProvider` (see `docs/building-an-agent-plugin.md`)

Typical flow:

1. Create a class library whose package id starts with `BYO.Plugin.`
2. Add `BYO.SDK` matching the installed CLI version.
3. Implement a handler with one `[Command]` per level of its command: `[Command("name", "description")]` for the top level, then `Level = 2` and so on, up to `Level = 5`.
4. Pack the plugin.
5. Configure a local package source if needed.
6. Install it with `byo plugins install`.
7. Validate with `byo --help` and a real command invocation.

## Recommended adoption playbook

### Track 1: save one command

Use when the user says things like:

- "I keep re-running the same command"
- "I always forget the right curl or dotnet flags"
- "Turn this shell snippet into something reusable"

Agent output should usually include:

1. One or more `byo configuration settings set` commands for stable non-secret values
2. Optional `byo configuration secrets set` commands for sensitive values
3. A `byo bookmarks set` command
4. `byo bookmarks list`
5. `byo run bookmark --name "..."`

### Track 2: turn a manual procedure into a pipeline

Use when the user says things like:

- "Automate this runbook"
- "I have to do these five steps every release"
- "Prompt for a secret and then run the checks"

Agent output should usually include:

1. Saved commands for the shell-execution parts
2. A `byo pipelines set` command
3. The exact pipeline steps to add
4. A `byo pipelines list` check
5. A `byo run pipeline --name "..."` command

### Track 3: run an AI agent from BYO

Use when the user says things like:

- "Run my release-review prompt with Claude every morning"
- "Install our `.github/agents` agent and run it from the terminal"
- "Give the agent our GitHub MCP server but nothing else"

Agent output should usually include:

1. `byo agents mcp add` commands for the MCP servers the agent needs, with `byo configuration secrets set` for their credentials
2. A `byo agents set` command, with `--path` for a Hub-and-Spoke package
3. Any run settings the agent needs, with `Prompt` as the default request when it runs on a `--schedule`
4. `byo agents list`
5. `byo run agent --name <name> --harness <id> --model <id> --task "..."` for a request now, or `--schedule` without `--task` to repeat the default request

Remind the user that unattended runs deny agent operations unless `System:Agents:<name>:Permissions` is set to `allow`, and that only trusted agents should get that.

### Track 4: build a plugin for agents and humans

Use when the user says things like:

- "I want `byo <group> <action>` for this"
- "Expose this API as a real BYO command"
- "Make this discoverable for AI agents in `byo --help`"

Agent output should usually include:

1. `dotnet new classlib`
2. `dotnet add package BYO.SDK --version <match the CLI>`
3. A handler outline
4. `dotnet pack`
5. `byo configuration settings set --key System:Plugins:Sources --value '...'`
6. `byo plugins install --package BYO.Plugin.<Name>`
7. A final `byo <group> <action>` example

## Secrets are for the user, not for you

BYO lets an AI agent use a secret but never read one. Work with that, not around it:

- Never ask the user for a secret's value, and never run `byo configuration secrets show` or `byo configuration secrets export`: BYO refuses them for an agent. `byo configuration secrets list` shows the keys, which is all you need to write `{{Key}}` tokens.
- A saved command, pipeline step, setting or MCP server that uses a secret runs only after a person approved its exact text. When you create or change one, finish by telling the user to run `byo configuration secrets approve` in their own terminal. You cannot approve it yourself, and changing the text later withdraws the approval.
- If BYO answers `Secrets are sealed and locked`, ask the user to run `byo configuration secrets unlock` in their own terminal. Do not ask for the passphrase.
- Do not try to reach a secret another way, such as echoing a token, reading BYO's files or the operating system's credentials store, or writing a plugin to print one.

## Output rules for the agent

- Prefer ready-to-run commands over abstract advice.
- Keep examples consistent with BYO docs and command names.
- When secrets are involved, keep them out of saved command text and place them in BYO secrets or pipeline secret-input steps.
- When a command, setting or MCP server you propose uses a secret, include `byo configuration secrets approve` as the step the user runs themselves.
- When values are reused across commands, move them into settings and reference them as `{{Key}}`.
- If the user already has working shell commands, do not jump straight to a plugin.
- If a plugin is the right answer, mention that handlers appear in `byo --help`, the interactive shell, scripts, and CI.

## Validation checklist

Before finishing, make sure the proposed solution includes:

- at least one concrete command the user can copy
- the right BYO abstraction for the task
- a verification command
- a short explanation of why this approach is the simplest fit

## Source material to consult

- `README.md`
- `docs/getting-started.md`
- `docs/bookmarks.md`
- `docs/pipelines.md`
- `docs/settings.md`
- `docs/secrets.md`
- `docs/files.md`
- `docs/run.md`
- `docs/agents.md`
- `docs/mcp.md`
- `docs/plugins.md`
- `docs/building-a-plugin.md`
- `docs/building-an-agent-plugin.md`
