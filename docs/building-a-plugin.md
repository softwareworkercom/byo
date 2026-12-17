# Building a plugin

A plugin is a NuGet package that adds your own command groups to `byo`. You write command handlers against `BYO.SDK`; command parsing, parameter binding, settings, secrets, token replacement and output are already done. `byo` discovers the handlers at startup, so your commands appear in `byo --help` alongside the built-in ones and work in the interactive shell, in scripts and in CI like any other command.

> **Scope:** the SDK gives you the command model, parameter binding, and the services below. The command-line host is the `byo` CLI itself, so today you extend `byo` rather than producing a separate standalone executable. A plugin can also ship AI agents that users run with `byo run agent`; see [Building an agent plugin](building-an-agent-plugin.md).

## Table of Contents

- [Quick start](#quick-start)
  - [1) Create the project](#1-create-the-project)
  - [2) Add a handler](#2-add-a-handler)
  - [3) Pack and install](#3-pack-and-install)
  - [4) Run it](#4-run-it)
- [How commands are discovered](#how-commands-are-discovered)
- [The command model](#the-command-model)
- [Parameters](#parameters)
  - [Interactive and non-interactive behavior](#interactive-and-non-interactive-behavior)
  - [Enumerated values](#enumerated-values)
  - [Type conversion](#type-conversion)
- [Dynamic parameters](#dynamic-parameters)
- [Exit codes](#exit-codes)
- [Machine-readable output](#machine-readable-output)
- [Services available to handlers](#services-available-to-handlers)
- [Packaging and distribution](#packaging-and-distribution)
- [Testing local builds with a Debug CLI](#testing-local-builds-with-a-debug-cli)
- [Troubleshooting](#troubleshooting)

## Quick start

The steps below take a new plugin from an empty folder to a working `byo weather forecast` command.

### 1) Create the project

Create a class library whose name starts with `BYO.Plugin.` and reference the `BYO.SDK` version that matches your CLI (`byo --version`):

```bash
dotnet new classlib -n BYO.Plugin.Weather
cd BYO.Plugin.Weather
dotnet add package BYO.SDK --version 0.50.0
```

The `BYO.Plugin.` prefix is required: it is how `byo` tells plugin assemblies apart from their dependencies. The project file in [Packaging and distribution](#packaging-and-distribution) shows the resulting settings.

### 2) Add a handler

Replace the generated `Class1.cs` with a handler. The attributes declare the command and its parameters, and the SDK binds `--city` and `--units` to the matching properties before `ExecuteAsync` runs:

```csharp
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;

namespace BYO.Plugin.Weather.Handlers
{
    [Command("weather", "Weather operations")]
    [Command("forecast", "Show the forecast for a city", Level = 2)]
    [Parameter("city", "City to look up", true, null)]
    [Parameter("units", "Unit system", false, "metric|imperial")]
    public class WeatherForecastHandler : BaseCommandHandler
    {
        public string? City { get; set; }
        public string? Units { get; set; }

        public override async Task ExecuteAsync()
        {
            // Non-interactive runs stop before this when --city is missing,
            // so only a terminal user is asked.
            if (string.IsNullOrWhiteSpace(City))
            {
                City = UserInterfaceService.Ask<string>("City to look up:");
            }

            var forecast = await GetForecastAsync(City, Units ?? "metric");

            UserInterfaceService.ShowGreen($"{City}: {forecast}");
        }

        // Stands in for your own data source, so the command works
        // before you wire anything up.
        private static Task<string> GetForecastAsync(string city, string units)
        {
            var forecast = units == "imperial" ? "72°F, clear" : "22°C, clear";
            return Task.FromResult(forecast);
        }
    }
}
```

`ExecuteAsync` is the only member you must implement. Nothing else is needed to register the command.

### 3) Pack and install

Register a local feed folder as a package source once, pack into it, and install from it:

```bash
byo configuration settings set --key System:Plugins:Sources --value '["<local feed folder>"]'
dotnet pack -c Release -o <local feed folder>
byo plugins install --package BYO.Plugin.Weather
```

Use an absolute path for the folder. Plugins are installed from the first [package source](plugins.md#package-sources) that has them, so the folder is searched before NuGet.org and you can test before publishing. Once the package is on NuGet.org, or on a feed you have configured, the install command alone is enough.

If you also build the CLI from source, a Debug build of it runs your plugin straight from its build output, with no pack or install step. See [Testing local builds with a Debug CLI](#testing-local-builds-with-a-debug-cli).

### 4) Run it

```bash
byo weather forecast --city Sydney --units metric
```

With the stand-in method above it prints `Sydney: 22°C, clear`. The command appears in `byo --help` and in the interactive shell with completion, and it accepts `--schedule` and `--async` like every other command. At a terminal the handler asks for a missing city; in scripts and CI a missing required parameter fails fast instead of hanging on a prompt. See [Interactive and non-interactive behavior](#interactive-and-non-interactive-behavior).

## How commands are discovered

At startup `byo` scans its own assembly and every assembly under `~/byo/plugins/bin`. A Debug build of the CLI scans your [local plugin builds](#testing-local-builds-with-a-debug-cli) instead of `~/byo/plugins/bin`. It collects every type that:

- is a concrete class (not abstract, not an interface), **and**
- derives from `SoftwareWorker.BYO.SDK.BaseCommandHandler`, **and**
- is decorated with `[Command]`.

Each plugin is loaded into its own `AssemblyLoadContext` so its dependencies stay isolated from the CLI's. Only the plugin's own entry assembly is scanned for handlers, which is why the assembly name must start with `BYO.Plugin.` — see [Packaging and distribution](#packaging-and-distribution).

No registration call, manifest, or startup hook is required. The attributes are the registration.

## The command model

Commands form a tree up to five levels deep, which is what produces the `byo <group> <action> [options]` grammar. A handler declares its command with one `[Command]` per level. Each takes a name and a description, and `Level` says where it sits: 1, the default, is the top command right under `byo`, and each level below it is one more, up to 5.

| Attributes on the handler | Resulting command |
| --- | --- |
| `[Command]` | `byo <level 1>` |
| `[Command]` + `[Command(Level = 2)]` | `byo <level 1> <level 2>` |
| `[Command]` + `[Command(Level = 2)]` + `[Command(Level = 3)]` | `byo <level 1> <level 2> <level 3>` |
| ... up to `[Command(Level = 5)]` | `byo <level 1> <level 2> <level 3> <level 4> <level 5>` |

The description is what appears in `--help` and in the interactive shell's completion menu, so write it as a short sentence.

```csharp
[Command("cloud", "Cloud operations")]
[Command("vm", "Virtual machines", Level = 2)]
[Command("disk", "Disks", Level = 3)]
[Command("snapshot", "Disk snapshots", Level = 4)]
[Command("create", "Create a snapshot", Level = 5)]
public class SnapshotCreateHandler : BaseCommandHandler
```

This handler runs as `byo cloud vm disk snapshot create`: a handler runs at the deepest level it declares. The levels of one handler must run 1, 2, 3 and so on, each once. At startup `byo` skips a handler that leaves a gap, repeats a level or goes past level 5, and prints a warning that names it. A handler's levels are its own; a class does not inherit them from its base class.

Handlers that share the start of a path are merged into the same groups. To add three actions to a `weather` group, you write three handler classes that all carry `[Command("weather", ...)]` with different `[Command(..., Level = 2)]` names — exactly how the built-in `configuration settings set`, `configuration settings list`, and `configuration settings delete` are composed. The same applies further down: a group can hold executable commands and further groups, and a group can run a handler of its own while still having commands under it.

Plugins built against a BYO.SDK from before `[Command]` use the older `[TrunkCommand]`, `[BranchCommand]` and `[LeafCommand]` attributes. The CLI no longer loads them, and it reports the plugin and the SDK version it was built against at startup. Rebuild such a plugin against the current BYO.SDK and replace each of those attributes with `[Command]` at the matching level: trunk 1, branch 2, leaf 3.

## Parameters

`[Parameter]` is applied to the **class**, not to the property, and may be repeated:

```csharp
[Parameter(name, description, isRequired, defaultValue)]
```

| Argument | Meaning |
| --- | --- |
| `name` | Exposed on the command line as `--{name}` |
| `description` | Shown in `--help` and in the interactive shell's completion menu |
| `isRequired` | Whether the command fails without it in non-interactive mode |
| `defaultValue` | Pipe-separated choices offered as completions — see [Enumerated values](#enumerated-values). Any other value is not applied, so pass `null` and fall back in `ExecuteAsync` |

Each parameter is matched to a **public writable property whose name matches `name`**, case-insensitively — `--city` binds to `City`. A parameter with no matching property is still accepted on the command line, but nothing binds its value, so add the property.

### Interactive and non-interactive behavior

The SDK never prompts for parameters. What it checks depends on whether the command is attached to an interactive console:

- **Non-interactive** (piped, redirected, CI) — missing required parameters produce `Missing required parameter(s): --city.` and the command does not run.
- **Interactive** — nothing is checked. The handler runs with whatever was supplied, and a missing value leaves its property at its default (`null` for the `string?` properties above).

So a handler that serves both a person at a terminal and an automated caller resolves missing values itself, as the [quick start handler](#2-add-a-handler) does for `--city`: ask with `UserInterfaceService.Ask<T>`, offer a list with `UserInterfaceService.SelectSingleItem`, or show an error. The built-in commands work the same way — `run command`, `run pipeline` and `run agent` let you browse the bookmark hierarchy when `--name` is missing.

> **Upgrading a plugin:** earlier SDK versions had a fifth `isPromptable` argument on `[Parameter]` and could prompt for missing parameters. Both are gone. Remove the argument, ask for any value you still want to collect in `ExecuteAsync`, and rebuild the plugin against the new SDK: a build made against the older SDK fails to load, even if it never passed the argument.

### Enumerated values

A `defaultValue` containing `|` is treated as a list of choices rather than a default:

```csharp
[Parameter("units", "Unit system", false, "metric|imperial")]
```

The interactive shell offers those values as completions for `--units`. They are not enforced, so check the value in `ExecuteAsync` when anything else would be a problem.

### Type conversion

Values arrive as strings and are converted to the property type. `string`, `bool`, `int`, `long`, `double`, `decimal`, enums, and their nullable forms are supported.

**Conversion failures are silent.** A value that cannot be converted leaves the property at its default — `0`, `false`, `null`, or the first enum member — rather than raising an error. Validate inside `ExecuteAsync` when a wrong value would be worse than a missing one:

```csharp
if (string.IsNullOrEmpty(City))
{
    UserInterfaceService.ShowError("--city is required.");
    return;
}
```

## Dynamic parameters

Add `[AllowDynamicParameters]` when a command should accept options you cannot declare ahead of time — passing arbitrary flags through to another tool, for instance. Undeclared `--key value` pairs are then collected into the inherited `DynamicParameters` dictionary (case-insensitive) instead of being rejected:

```csharp
[Command("proxy", "Forward arguments to an upstream tool")]
[AllowDynamicParameters]
public class ProxyHandler : BaseCommandHandler
{
    public override async Task ExecuteAsync()
    {
        foreach (var (key, value) in DynamicParameters)
        {
            Console.WriteLine($"{key} = {value}");
        }
    }
}
```

Note that any `--key value` pair on the command line is also available to [token replacement](token-replacement.md) as `{{key}}`, independently of this attribute.

## Exit codes

`byo` ends with the handler's `ExitCode` once `ExecuteAsync` returns. It is 0 unless the handler sets it, so set it when the command ran but its result is a failure that a script or CI job must be able to detect, such as a check that found problems:

```csharp
public override Task ExecuteAsync()
{
    var problems = Check(Path);
    foreach (var problem in problems)
    {
        UserInterfaceService.ShowError(problem);
    }

    ExitCode = problems.Count == 0 ? 0 : 1;
    return Task.CompletedTask;
}
```

A non-zero exit code is reported after the command as `Completed in <n> ms with exit code <code>.`. `byo` itself exits 1 when it cannot run the handler: a required parameter is missing in a non-interactive run, the handler throws an exception it does not catch, or `--schedule` has an invalid value. A command started with `--async` exits 0 once it is running in the background, and a scheduled command exits 0 when it is stopped. Unknown commands and options fail before any handler runs, also with exit code 1.

## Machine-readable output

`UserInterfaceService.WriteLine` and the `Show` methods write through Spectre.Console, which wraps long lines at the console width, 80 columns when output is redirected. That suits text a person reads, but a line break inside a JSON string breaks the JSON. When a script or an AI agent parses your command's result, write it with `WriteRaw` or `WriteJson`, which write to standard output exactly as given:

```csharp
UserInterfaceService.WriteJson(new JsonObject { ["status"] = "ready", ["items"] = items });
UserInterfaceService.WriteRaw(diagram);   // any other text that must not be reflowed
```

`WriteJson` indents the document unless you pass your own `JsonSerializerOptions`. Keep messages, warnings and errors on the `Show` methods, so the result stays the only machine-readable text. `byo` follows the command with a `Completed in <n> ms.` line, so a script that parses the result reads the JSON document and ignores what follows it.

## Services available to handlers

These live in `SoftwareWorker.BYO.SDK.Services` and are the same services the built-in commands use:

| Service | Use it for |
| --- | --- |
| `UserInterfaceService` | Output and prompts — `ShowGreen`, `ShowWarning`, `ShowError`, `Confirm`, `Ask<T>`, `SelectSingleItem`, `IsInteractive` to branch on session type, and `WriteRaw` / `WriteJson` for [machine-readable output](#machine-readable-output) |
| `SettingsService` | Reading and writing non-sensitive key/value settings |
| `SecretsService` | Reading and writing encrypted secrets. `Get` and `GetList` give a value for use inside your handler, for example to sign a request; do not print it. BYO masks it in your handler's output, and `byo configuration secrets show` is how a person sees one — see [Who can read a secret](secrets.md#who-can-read-a-secret). `GetKeys` lists keys without decrypting. A read throws `SecretAccessDeniedException` while sealed secrets are locked; let it propagate, and BYO reports it |
| `TokenService` | Resolving `{{Token}}` values from settings, secrets, built-ins, files, and object payloads — see [Token Replacement](token-replacement.md) |
| `CommandService` / `WorkflowService` | Reading and running the user's saved commands and pipelines |
| `RestService` | Declarative HTTP clients defined as interfaces with attributes |
| `McpService` | Connecting to MCP servers, discovering tools, and calling them with authentication from Secrets — see [MCP](mcp.md#connecting-to-mcp-tools) |
| `AgentService` | Installing AI agents, including Hub-and-Spoke packages, composed from a runtime, instructions, MCP servers, and a base agent; to ship agents with your plugin, implement `IAgentProvider` instead (see [Building an agent plugin](building-an-agent-plugin.md)), which users run with `byo run agent` — see [Installing agents from the SDK](agents.md#installing-agents-from-the-sdk) |
| `ResilienceService` | Retry, timeout, and circuit-breaker policies around calls you make |
| `ExportService` | Writing `DataTable` results to a timestamped JSON file — see [ExportService](sdk-export-service.md) |

Prefer `UserInterfaceService` over `Console.WriteLine` for all output: its `Show` methods honor the CLI's styling for anything a user reads, and `WriteRaw` / `WriteJson` keep a result that a script parses intact when output is redirected.

## Packaging and distribution

A plugin is an ordinary NuGet package with two hard requirements:

1. **The assembly and package id must start with `BYO.Plugin.`** — for example `BYO.Plugin.Weather`. Only assemblies with this prefix are scanned for handlers; everything else next to them is treated as a transitive dependency.
2. **`BYO.SDK` must be referenced as a package**, and its version must match the CLI the plugin will run against. See [Troubleshooting](#troubleshooting).

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <AssemblyName>BYO.Plugin.Weather</AssemblyName>
  <PackageId>BYO.Plugin.Weather</PackageId>
</PropertyGroup>

<ItemGroup>
  <PackageReference Include="BYO.SDK" Version="0.50.0" />
</ItemGroup>
```

Test it locally before publishing by packing into a folder that is configured as a package source, as in the [quick start](#3-pack-and-install):

```bash
dotnet pack -c Release -o <local feed folder>
byo plugins install --package BYO.Plugin.Weather
byo weather forecast --city Sydney
```

Then publish to NuGet.org, or to your own NuGet feed (Azure Artifacts, GitHub Packages or any other NuGet V3 server), and install by package id:

```bash
byo plugins install --package BYO.Plugin.Weather
```

A feed other than NuGet.org is configured once as a [package source](plugins.md#package-sources), with its credentials kept in secrets. Installs then search that feed and NuGet.org in order, and dependencies are fetched from the same sources.

Installed plugins live under `~/byo/plugins` (`packages` for the downloaded package, `bin` for the extracted assemblies). `byo plugins list` shows the `BYO.Plugin.*` packages on NuGet.org and in your configured sources. A user who has restricted the list with the [`System:Plugins:NuGetOrgOwners`](plugins.md#nugetorg-owners) setting sees a package you publish to NuGet.org only once your account is in it, but it installs by id all the same.

See the [plugins command group](plugins.md) for the full install and uninstall reference.

## Testing local builds with a Debug CLI

When you work on the CLI and your plugins together, a Debug build of the CLI loads plugins straight from their build output, and only from there: it never loads the plugins installed in `~/byo/plugins/bin`. Rebuild a plugin and run the command: there is nothing to pack or install, and an installed plugin can never stand in for your build. Release builds of the CLI, including the published `byo` tool, load installed plugins only.

By default the Debug CLI looks in the `plugins` folder next to your `byo` checkout, the layout of a workspace that has `byo` as a submodule beside its plugins:

```
workspace/
├── byo/                                   # the CLI: build and run src/SoftwareWorker.BYO.CLI in Debug
└── plugins/
    ├── byo-plugin-weather/
    │   ├── BYO.Plugin.Weather.csproj
    │   └── bin/Debug/net10.0/BYO.Plugin.Weather.dll
    └── byo-plugin-tools/
```

Build the plugin in Debug, then run the CLI's Debug build:

```bash
dotnet build plugins/byo-plugin-weather
dotnet run --project byo/src/SoftwareWorker.BYO.CLI -- weather forecast --city Sydney
```

To use another folder, set `ByoLocalPluginsDirectory` when you build the CLI. The folder is written into the Debug CLI assembly at build time, so rebuild the CLI after changing it:

```bash
dotnet build byo/src/SoftwareWorker.BYO.CLI -p:ByoLocalPluginsDirectory=/path/to/my-plugins
```

The Debug CLI treats each folder directly inside the plugins folder as one plugin:

| Rule | Effect |
| --- | --- |
| Debug output only | Plugin assemblies come from the plugin's `bin/Debug/<target framework>`. A Release build of the plugin is ignored, and a plugin that has not been built is skipped. When several target frameworks are built, the most recently built one is used |
| Only what the project builds | Only the `BYO.Plugin.*` assemblies that the plugin's project files build are scanned: the project's `AssemblyName`, or else the project file name. Other `BYO.Plugin.*.dll` files in the output are leftovers of earlier builds, such as an assembly from before the plugin was merged into another, and are ignored because they would register the same commands twice. A folder without a project file contributes every `BYO.Plugin.*.dll` in its Debug output |
| Local only | Installed plugins never load, so every plugin command and agent comes from a local build. A plugin you have not built locally is not available in the Debug CLI |
| Same isolation as installed | Each local plugin loads into its own `AssemblyLoadContext` and resolves its dependencies from its output folder only, never from the installed plugins. Copy the plugin's NuGet dependencies into its output, for example with `<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>`, or they fail to load when a command needs them |

A few things to keep in mind:

- The Debug CLI runs `BYO.SDK` from source. A local plugin built against an incompatible `BYO.SDK` fails to load, and the error names the plugin folder to rebuild, as described in [Troubleshooting](#troubleshooting).
- The folder is checked once, when the CLI starts. If it does not exist, the Debug CLI loads no plugins.
- `byo plugins list`, `install` and `uninstall` still work on the installed plugins, but the Debug CLI does not load what they install. The CLI's test project turns local plugins off, so tests load installed plugins and do not depend on your workspace.

## Troubleshooting

**`Could not load type 'SoftwareWorker.BYO.SDK.BaseCommandHandler'`, or your commands are missing from `--help`.**

The plugin was compiled against a different `BYO.SDK` version than the CLI is running, and the types no longer line up. `byo` reports this as a warning at startup and skips the plugin rather than failing. Rebuild the plugin against the SDK version matching your CLI (`byo --version`) and reinstall it.

**In a Debug build of the CLI, a plugin you install or upgrade makes no difference.**

A Debug CLI never loads installed plugins; see [Testing local builds with a Debug CLI](#testing-local-builds-with-a-debug-cli). Rebuild the local plugin, or run the installed `byo` tool to use the installed version.

**Your handler is ignored but the assembly loads.**

Check that the class is concrete (not abstract, not an interface), derives from `BaseCommandHandler`, and carries `[Command]`. All three are required for discovery. If `byo` printed a warning that it ignored the handler, fix the `[Command]` levels it names. Declaring it `public` is not strictly required, but it is the safer default for a type instantiated from another assembly.

**A parameter is always empty.**

The property name must match the `[Parameter]` name and be publicly writable. If the value is supplied but the type cannot be converted, the property is silently left at its default — see [Type conversion](#type-conversion).

**A plugin no longer asks for a missing parameter, or fails to build on `isPromptable`.**

The SDK no longer prompts for parameters, and `[Parameter]` no longer takes an `isPromptable` argument. Remove the argument and ask for the value in `ExecuteAsync` — see [Interactive and non-interactive behavior](#interactive-and-non-interactive-behavior).

**Every command fails with `Method not found: 'Void SoftwareWorker.BYO.SDK.Abstractions.Attributes.ParameterAttribute..ctor(...)'`.**

An installed plugin was built against an older SDK whose `[Parameter]` constructor took the `isPromptable` argument. Rebuild it against the SDK version matching your CLI and reinstall it. Until then no `byo` command can start, `byo plugins uninstall` included, so delete the plugin's folder under `~/byo/plugins/bin` to get the CLI working again.
