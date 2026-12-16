# run command

Execute saved commands, workflows, or AI agents interactively or directly.

## Table of Contents

- [Syntax](#syntax)
- [Options](#options)
- [Examples](#examples)
- [Behavior](#behavior)

## Syntax

```bash
byo run command  [--bookmark <path>] [--name <name>] [--schedule <interval>] [--async]
byo run workflow [--bookmark <path>] [--name <name>] [--schedule <interval>] [--async]
byo run agent    --harness <id> --model <id> [--name <name>] [--task <request>] [--schedule <interval>] [--async]
```

`run` is a group: what you run is the subcommand, not an option. This replaces the earlier `byo run --target <command|workflow|agent>`, which no longer parses.

## Options

| Option | Applies to | Description |
|--------|------------|-------------|
| `--bookmark` | `command`, `workflow` | Bookmark hierarchy path to locate the command or workflow. Agent names are unique, so `run agent` finds an agent by `--name` alone |
| `--name` | All three | Name of the command, workflow, or agent to run. If omitted, an interactive session browses the bookmarks and prompts |
| `--task` | `agent` | What to ask the agent to do in this run. Defaults to the agent's `Prompt` or `PromptFile` setting. See [Asking for a task](agents.md#asking-for-a-task) |
| `--harness` | `agent` | Required. Harness ID that runs the agent: the AI tool, such as `claude` or `copilot`. See [Runtimes](agents.md#runtimes) |
| `--model` | `agent` | Required. Model ID the tool selects for the run, or `default` for the tool's own. See [Models](agents.md#models) |
| `--schedule` | All three | Repeat on a schedule. Accepts `hh:mm:ss` or short forms like `30s`, `5m`, `1h`, `1d`, `1w`, `1mo`. See [schedule](schedule.md) |
| `--async` | All three | Run in the background and return immediately. See [async](async.md) |

Any other `--key value` pair you pass is available as a `{{key}}` token; for an agent, that means in its `System:Agents:` settings. See [Token Replacement](token-replacement.md).

An agent run takes its request from `--task`, its harness and model from the required `--harness` and `--model`, and its default prompt, working directory, authentication, permission policy, timeout, and turn and cost budgets from the `System:Agents:` settings. See [Run settings](agents.md#run-settings). It ends with a line showing the turns, tokens, cost and time the run used; see [Run meter and budgets](agents.md#run-meter-and-budgets).

## Examples

```bash
# Choose from all commands
byo run command

# Choose from all workflows
byo run workflow

# Run a specific command
byo run command --name "Deploy API" --bookmark "DevOps/Production"

# Run a workflow
byo run workflow --name "API Smoke Test" --bookmark "Examples/GettingStarted"

# Run an AI agent
byo run agent --name release-reviewer --harness claude --model sonnet --task "Review the 2.4 release branch."
```

## Behavior

- Resolves tokens using the [Token Replacement](token-replacement.md) system
- `run command` runs the command with its configured shell
- `run workflow` executes the workflow step-by-step
- `run agent` runs the agent over ACP with the MCP servers and Hub-and-Spoke packages the agent is composed from. See [AI Agents](agents.md)
- Returns the execution exit code
