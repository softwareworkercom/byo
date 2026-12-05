# run command

Execute saved commands, workflows, or AI agents interactively or directly.

## Table of Contents

- [Syntax](#syntax)
- [Options](#options)
- [Examples](#examples)
- [Behavior](#behavior)

## Syntax

```bash
byo run --target <command|workflow|agent> [--bookmark <path>] [--name <name>] [--task <request>] [--schedule <interval>] [--async]
```

## Options

| Option | Required | Description |
|--------|----------|-------------|
| `--target` | Yes | Type of target to run: `command`, `workflow`, or `agent`. In an interactive session you are prompted when it is omitted |
| `--bookmark` | No | Bookmark hierarchy path to locate the command, workflow, or agent |
| `--name` | No | Name of the command, workflow, or agent to run. If omitted, prompts interactively |
| `--task` | No | For an agent: what to ask it to do in this run. Defaults to the agent's `Prompt` or `PromptFile` setting. See [Asking for a task](agents.md#asking-for-a-task) |
| `--schedule` | No | Repeat on a schedule. Accepts `hh:mm:ss` or short forms like `30s`, `5m`, `1h`, `1d`, `1w`, `1mo`. See [schedule](schedule.md) |
| `--async` | No | Run in the background and return immediately. See [async](async.md) |

Any other `--key value` pair you pass is available as a `{{key}}` token. See [Token Replacement](token-replacement.md).

An agent run takes its request from `--task`, and its default prompt, working directory, AI tool, model, authentication, permission policy, and timeout from the `System:Agents:` settings rather than from options. See [Run settings](agents.md#run-settings).

## Examples

```bash
# Choose from all commands
byo run --target command

# Choose from all workflows
byo run --target workflow

# Run a specific command
byo run --target command --name "Deploy API" --bookmark "DevOps/Production"

# Run a workflow
byo run --target workflow --name "API Smoke Test" --bookmark "Examples/GettingStarted"

# Run an AI agent
byo run --target agent --bookmark "Release" --name release-reviewer --task "Review the 2.4 release branch."
```

## Behavior

- Resolves tokens using the [Token Replacement](token-replacement.md) system
- Runs command targets with the configured shell
- Executes workflow targets step-by-step
- Runs agent targets over ACP with the MCP servers and Hub-and-Spoke packages the agent is composed from. See [AI Agents](agents.md)
- Returns the execution exit code
