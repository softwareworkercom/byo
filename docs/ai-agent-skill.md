# AI agent skill

This skill helps an AI agent turn a user's request into the right BYO CLI setup with as little friction as possible.

It is aimed at adoption: taking a natural-language task such as "save this command", "automate this runbook", or "make this API callable by agents" and mapping it to the simplest BYO building block that fits.

## Where the skill lives

The reusable skill file is:

- `skills/byo-cli-adoption/SKILL.md`

Use it as grounding for any agent that should help users adopt BYO CLI.

## What the skill teaches the agent to do

- Prefer a saved command when one shell command is enough
- Prefer a pipeline when the task has multiple steps or needs secret collection
- Prefer an AI agent when the task needs an AI coding tool's judgement with set instructions and tools
- Prefer a plugin when the user needs a real `byo <group> <action>` capability
- Turn repeated values into settings and sensitive values into secrets
- Use secrets without reading them: BYO refuses to show an agent a secret's value, so the skill tells the agent to write `{{Key}}` tokens and to hand `byo configuration secrets approve` and `byo configuration secrets unlock` to the user — see [Who can read a secret](secrets.md#who-can-read-a-secret)
- End with concrete verification commands

## Fast path by scenario

### Save one command

Use this when the user already has a command that works and wants to stop retyping it.

Typical output from the agent should include:

```bash
byo bookmarks set --name "Build solution" --folder "Development" --shell WindowsPowerShell --executable "dotnet build"
byo bookmarks list
byo run bookmark --name "Build solution" --folder "Development"
```

See also: [bookmarks](bookmarks.md), [run](run.md), and [Token replacement](token-replacement.md).

### Turn a runbook into a pipeline

Use this when the task has several steps, or when the flow should prompt for a secret and then execute saved commands.

Typical output from the agent should include:

```bash
byo pipelines set --name "Release smoke test" --folder "Operations"
byo pipelines list
byo run pipeline --name "Release smoke test" --folder "Operations"
```

The agent should also list the pipeline steps to add in the order they should run.

See also: [pipelines](pipelines.md), [run](run.md), [settings](settings.md), and [secrets](secrets.md).

### Run an AI agent

Use this when the task needs an AI coding tool such as Claude Code, Copilot or Codex, with a reusable role, instructions and MCP tools, or when the user already has a Hub-and-Spoke agent folder.

Typical output from the agent should include:

```bash
byo agents mcp add --name github --type http --url https://api.githubcopilot.com/mcp/ --headersecrets '{"Authorization":"Mcp:GitHub:Authorization"}'
byo agents model list --harness claude
byo agents set --path ".github/agents/code-reviewer-agent" --folder "Review" --harness claude --model sonnet --mcpservers github
byo agents list
byo run agent --name code-reviewer-agent --harness claude --model sonnet --task "Review the current branch."
```

See also: [AI Agents](agents.md), [MCP](mcp.md), and [run](run.md).

### Build a plugin for humans and agents

Use this when shelling out is not the right abstraction and the user wants a discoverable BYO command group.

Typical output from the agent should include:

```bash
dotnet new classlib -n BYO.Plugin.Example
dotnet add package BYO.SDK --version <match the installed BYO CLI>
byo configuration settings set --key System:Plugins:Sources --value '["<local feed folder>"]'
byo plugins install --package BYO.Plugin.Example
```

See also: [Building a plugin](building-a-plugin.md) and [plugins](plugins.md).

## Recommended agent pipeline

1. Identify the user outcome.
2. Decide whether the answer is a saved command, pipeline, AI agent, or plugin.
3. Move reused values into settings and secrets.
4. Produce ready-to-run `byo` commands.
5. Finish with a verification command.

## Why this helps adoption

BYO is most approachable when users do not have to learn every command group up front. This skill lets an agent start from the user's goal, pick the smallest fitting BYO abstraction, and produce a runnable path immediately.
