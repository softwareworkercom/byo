# configuration settings command group

Manage non-sensitive configuration key-value pairs, including JSON arrays.

## Table of Contents

- [configuration settings set](#configuration-settings-set)
  - [Syntax](#syntax)
  - [Options](#options)
  - [Examples](#examples)
  - [Behavior](#behavior)
- [configuration settings import](#configuration-settings-import)
  - [Syntax](#syntax-1)
  - [Behavior](#behavior-1)
- [configuration settings list](#configuration-settings-list)
  - [Syntax](#syntax-2)
- [configuration settings delete](#configuration-settings-delete)
  - [Syntax](#syntax-3)
  - [Behavior](#behavior-2)

## configuration settings set

Create or update a setting.

### Syntax

```bash
byo configuration settings set --key <key> --value <value>
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--key` | Yes | Setting key name |
| `--value` | Yes | Setting value |

### Examples

```bash
byo configuration settings set --key Demo:ApiBaseUrl --value https://api.example.com
byo configuration settings set --key ProjectName --value MyApplication
byo configuration settings set --key Environment --value "dev|staging|prod"
byo configuration settings set --key Jira:Priorities --value ["High","Medium","Low"]
byo configuration settings set --key Teams:Channels --value ["general","engineering","alerts"]
```

### Behavior

- Prompts before replacing an existing key
- In an interactive session, omitting `--key` lets you pick an existing setting and omitting `--value` prompts for the new value
- Stores values in local configuration
- If `--value` is a valid JSON array, it is saved as a real JSON array in `settings.json`
- In PowerShell, prefer single quotes around JSON values to avoid escaping double quotes

### Settings BYO reads

Keys that start with `System:` configure BYO itself:

| Keys | Purpose |
|------|---------|
| `System:Alias`, `System:SkipAliasPrompt` | Your custom CLI name. See [alias](alias.md) |
| `System:Plugins:Sources`, `System:Plugins:UseNuGetOrg` | Where plugins are installed from. See [package sources](plugins.md#package-sources) |
| `System:Agents:<agent>:<Option>`, `System:Agents:<Option>` | How `byo run agent` runs an agent: `Prompt`, `PromptFile`, `Directory`, `Auth`, `Permissions`, `Timeout`, `MaxTurns`, `MaxCostUsd`. The harness and model are the run's required `--harness` and `--model` options. See [Run settings](agents.md#run-settings) |
| `System:Local:Model`, `System:Local:Acceleration`, `System:Local:ModelDirectory` | The built-in `local` AI tool: its default model, whether it runs on the CPU or the GPU, and where models are kept. See [Local models](agents.md#local-models) |

## configuration settings import

Import one value from a JSON file into a setting. The destination setting key and source JSON path are specified separately. Paths support dot-separated object properties and numeric array indexes, with an optional `$` root prefix.

### Syntax

```bash
byo configuration settings import --key <setting-key> --path <json-path> --file <path>
```

### Behavior

- Resolves the specified JSON path directly in the file; missing or null values are reported without changing settings
- Prompts before replacing an existing key and enforces the same settings/secrets key exclusivity as `configuration settings set`
- String values are stored as strings; non-string JSON values are stored as their JSON text

Example:

```bash
byo configuration settings import --key ImportedIds --path 'tables[0].data[0].Ids' --file export.json
```

## configuration settings list

List settings.

### Syntax

```bash
byo configuration settings list
```

## configuration settings delete

Delete a setting.

### Syntax

```bash
byo configuration settings delete --key <key>
```

### Behavior

- Deletes the exact key provided by `--key`
