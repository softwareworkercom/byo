# commands command group

Manage saved shell commands.

## Table of Contents

- [commands set](#commands-set)
  - [Syntax](#syntax)
  - [Options](#options)
  - [Shell types](#shell-types)
  - [Examples](#examples)
  - [Behavior](#behavior)
- [commands list](#commands-list)
  - [Syntax](#syntax-1)
  - [Behavior](#behavior-1)
- [commands delete](#commands-delete)
  - [Syntax](#syntax-2)
  - [Behavior](#behavior-2)

## commands set

Create or update a saved command.

### Syntax

```bash
byo commands set --name <name> --executable <command> [--bookmark <path>] [--shell <WindowsPowerShell|CrossPlatformPowerShell|Cmd|Wsl|Mxc>] [--directory <path>]
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--name` | Yes | Display name for the command |
| `--executable` | Yes | Shell command to execute. Supports `{{tokenName}}` |
| `--bookmark` | No | Bookmark hierarchy path (for example `DevOps/Deploy`) |
| `--shell` | No | Shell type: `WindowsPowerShell`, `CrossPlatformPowerShell`, `Cmd`, `Wsl`, or `Mxc`. Defaults to `WindowsPowerShell` on Windows |
| `--directory` | No | Working directory for execution |

### Shell types

The `--shell` option controls which shell runtime executes your saved command.

#### `WindowsPowerShell`

- Runs Windows PowerShell 5.1 (`powershell.exe`), which ships with Windows. Windows only.
- The default on Windows when `--shell` is omitted.
- Good choice for Windows-only modules and scripts written for Windows PowerShell.
- Typical examples: `Get-ChildItem`, `Invoke-RestMethod`, `dotnet build`.

```bash
byo commands set --name "Build" --shell WindowsPowerShell --executable "dotnet build"
```

`PowerShell` is still accepted as the earlier name of this shell, so existing scripts that pass `--shell PowerShell` keep running Windows PowerShell.

#### `CrossPlatformPowerShell`

- Runs PowerShell 7 or later (`pwsh`), on Windows, macOS and Linux. Install it from [aka.ms/powershell](https://aka.ms/powershell); `pwsh` must be on `PATH`.
- Good choice for modern PowerShell syntax (such as `&&`, `??` and ternaries) and for commands that should behave the same on every platform.

```bash
byo commands set --name "Build" --shell CrossPlatformPowerShell --executable "dotnet build && dotnet test"
```

Both PowerShell shells receive the command encoded, so quotes in it reach PowerShell unchanged.

#### `Cmd`

- Uses classic Windows Command Prompt behavior.
- Useful for legacy batch commands and tools that assume `cmd.exe` syntax.
- Typical examples: `dir`, `set`, `.bat`-style command chains.

```bash
byo commands set --name "Legacy Build" --shell Cmd --executable "build.bat"
```

#### `Wsl`

- Runs the command through Windows Subsystem for Linux.
- Useful for Linux-native tools or scripts (`bash`, `grep`, `awk`, `sed`, Linux package managers).
- Prefer Linux-style command syntax and paths inside WSL context.

```bash
byo commands set --name "List Linux Files" --shell Wsl --executable "ls -la ~/project"
```

#### `Mxc`

- Runs the command through MXC container execution.
- Useful when you want the command to run in an isolated, policy-driven environment.
- Command output is captured and reported back through BYO like other saved commands.

```bash
byo commands set --name "Contained Build" --shell Mxc --executable "dotnet build"
```

#### Choosing the right shell

- Use `CrossPlatformPowerShell` for modern PowerShell, or when the same command must run on Windows, macOS and Linux.
- Use `WindowsPowerShell` for Windows-only modules and scripts, or when PowerShell 7 is not installed.
- Use `Cmd` only when you need Command Prompt compatibility.
- Use `Wsl` when your command depends on Linux tooling or scripts.
- Use `Mxc` when you want the command to run in an isolated container environment.

### Examples

```bash
byo commands set --name "List Files" --executable "Get-ChildItem" --shell CrossPlatformPowerShell
byo commands set --name "API Health Check" --bookmark "Monitoring/API" --shell WindowsPowerShell --executable "curl.exe -H 'Authorization: Bearer {{ApiToken}}' '{{ApiBaseUrl}}/health'"
byo commands set --name "Build Solution" --executable "dotnet build" --directory "C:\Projects\MySolution" --shell WindowsPowerShell
```

### Behavior

- If name + bookmark already exists, prompts to update
- Validates required fields

## commands list

List saved commands.

### Syntax

```bash
byo commands list
```

### Behavior

- Groups by bookmark
- Displays name, bookmark, executable, directory, and created date

## commands delete

Delete a saved command.

### Syntax

```bash
byo commands delete
```

### Behavior

- Uses interactive selection
- Confirms before delete
