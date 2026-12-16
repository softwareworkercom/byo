# Token Replacement

BYO resolves `{{...}}` tokens at runtime when it executes saved commands, pipeline command steps, and string settings that contain tokens.

## Table of Contents

- [Token format](#token-format)
- [Resolution order](#resolution-order)
- [Built-in tokens](#built-in-tokens)
- [File tokens](#file-tokens)
- [Command-line overrides](#command-line-overrides)
- [Settings, secrets and saved files](#settings-secrets-and-saved-files)
- [Programmatic token overrides](#programmatic-token-overrides)
- [Object and JSON payload tokens](#object-and-json-payload-tokens)
- [Unresolved tokens](#unresolved-tokens)
- [Examples](#examples)

## Token format

- Use double curly braces: `{{TokenName}}`
- Token names can include letters, numbers, `_`, `:`, and `.`
- `{{File:<path>}}` inserts the contents of a file. The path can contain any character except `{` and `}`, apart from other tokens. See [File tokens](#file-tokens)
- Token matching is case-insensitive

Examples:

- `{{Demo:ApiBaseUrl}}`
- `{{Demo:ApiToken}}`
- `{{context:region}}`
- `{{Project.Repository.Name}}`
- `{{UtcDateTimeNow}}`
- `{{Guid}}`
- `{{File:C:\Prompts\release-review.md}}`

## Resolution order

`{{File:...}}` tokens are read from their file, as described in [File tokens](#file-tokens). Other tokens are resolved in this order:

1. Token overrides
   - Command-line overrides parsed from the current process
   - Explicit `tokenOverrides` passed to `TokenService.ResolveTokens(...)`
2. Built-in system tokens
3. Saved settings, secrets and files
4. Object or JSON payload values
5. Unresolved tokens are replaced with an empty string

If the same token is supplied by multiple override sources, the explicit `tokenOverrides` dictionary wins over command-line values.

A token that appears several times in the same text is resolved once. Resolved values are inserted as they are: BYO does not look for tokens inside a value, so a value that contains `{{...}}` keeps that text.

## Built-in tokens

These tokens are resolved without needing a saved setting or secret:

| Token | Description | Format |
|-------|-------------|--------|
| `{{DateNow}}` | Current local date | `yyyy-MM-dd` |
| `{{DateTimeNow}}` | Current local date and time | `yyyy-MM-dd HH:mm` |
| `{{UtcDateNow}}` | Current UTC date | `yyyy-MM-dd` |
| `{{UtcDateTimeNow}}` | Current UTC date and time | `yyyy-MM-dd HH:mm` |
| `{{Guid}}` | New random GUID | Standard GUID string |

### `{{DateTimeWindow}}` and `{{UtcDateTimeWindow}}`

These are special override tokens. When supplied through command-line or programmatic overrides, BYO converts a relative time expression into an absolute datetime. `{{DateTimeWindow}}` uses local time; `{{UtcDateTimeWindow}}` calculates and formats the result using UTC.

Supported expressions:

- `1m`, `30m` — minutes ago
- `1h`, `8h` — hours ago
- `1d`, `7d` — days ago
- `1w`, `4w` — weeks ago
- `1mo`, `3mo` — months ago

Behavior details:

- Output format: `yyyy-MM-dd HH:mm`
- Matching is case-insensitive
- Extra spaces are ignored, so `7 d` and `7D` are normalized
- Invalid values are not converted and continue through normal resolution

## File tokens

`{{File:<path>}}` is replaced with the contents of the file at `<path>`, read each time the token is resolved. Use it to keep a value, a request body, a script or a prompt in its own file instead of in the command or setting. To save a file's path in BYO and reference the file by key instead, as you do settings and secrets, use [`byo configuration files set`](files.md).

```powershell
byo configuration settings set --key Demo:RepoRoot --value 'C:\Projects\Example'
byo bookmarks set --name "Tag Release" --folder "Examples/Files" --shell WindowsPowerShell --executable "git -C '{{Demo:RepoRoot}}' tag v{{File:{{Demo:RepoRoot}}\VERSION}}"
byo configuration settings set --key System:Agents:release-reviewer:Prompt --value '{{File:prompts/release-review.md}} Focus on {{Component}}.'
```

Behavior details:

- The path is everything after `File:` up to the closing `}}`, so it can contain spaces, `\`, `/` and `-`. Spaces and double quotes around it are removed, so a path copied with *Copy as path* works
- A relative path is resolved against BYO's [storage location](export.md#storage-location), `~/byo` (on Windows, `%USERPROFILE%\byo`), not the current directory or a command's `--directory`. `{{File:prompts/release-review.md}}` reads `~/byo/prompts/release-review.md` wherever the command, pipeline or schedule runs from
- A path that starts with `~` is resolved against your home folder, such as `{{File:~/notes/today.md}}`
- The path can contain other tokens, such as `{{File:{{Demo:RepoRoot}}\VERSION}}`. Keep a machine-specific folder in a setting and the command works on every machine. A setting inserted with `{{Key}}` is not resolved again, so a setting that holds a path is used as `{{File:{{Key}}}}`
- The file is read as text: UTF-8, unless it starts with a byte order mark for another encoding. A file that contains null characters, such as an image, is not read
- Line breaks at the end of the file are removed, as shell command substitution does, so a one-line file fits inside a command. Everything else, including leading spaces and line breaks inside the file, is kept
- The contents are inserted as they are. BYO does not resolve tokens inside the file, so it can contain `{{...}}` text such as a template
- BYO shows the file's path and length when it resolves the token, never its contents. The contents are not treated as secrets and are not redacted from later output, so keep sensitive values in [secrets](secrets.md)
- A file that cannot be read, such as a missing file or a folder, is replaced with an empty string, with a warning that gives the reason

## Command-line overrides

Only space-separated CLI overrides are supported.

Supported forms:

- `--Tenant prod`
- `--context:region westus`

Examples:

```bash
byo run bookmark --name "Demo API Bearer Check" --Tenant prod --context:region westus
byo run bookmark --name "Recent Errors" --DateTimeWindow 7d
byo run bookmark --name "Recent Errors" --UtcDateTimeWindow 7d
```

Those values can satisfy matching tokens such as `{{Tenant}}`, `{{context:region}}`, `{{DateTimeWindow}}`, and `{{UtcDateTimeWindow}}`.

## Settings, secrets and saved files

[Settings](settings.md), [secrets](secrets.md) and [saved files](files.md) are commonly referenced with namespaced keys such as `{{Demo:ApiToken}}`. BYO looks the token up in all three together; a key belongs to only one of them.

BYO looks up saved keys by prefix. Exact token names are the simplest option, but if multiple saved keys start with the same token text, BYO asks you to choose which saved key to use.

If a resolved setting or secret value contains pipe-separated values such as `value1|value2|value3`, BYO asks you to choose one of those values at runtime.

A token that names a secret is filled in only when a person approved the exact text it is in: the command, the pipeline step's command or the setting value. Otherwise anything that can save a command could save `echo {{Demo:ApiToken}}` and read the secret. The first time you run such a command in a terminal, BYO shows the text and asks you to approve it. A script, a scheduled run or an AI agent is refused until you approve it with [`byo configuration secrets approve`](secrets.md#configuration-secrets-approve). Changing the text withdraws the approval. BYO shows a secret token as `s********e` when it resolves it, and masks the value in the command's output when it captures it, and in `logs.txt`.

BYO saves only a saved file's path, and reads the file when it resolves the token. The contents are inserted whole, with the line breaks at the end removed, and a `|` in them is not a list of choices. BYO shows the file's path and size when it resolves the token, never its contents. A file that cannot be read, such as one that was moved or deleted, is replaced with an empty string, with a warning that gives the reason.

## Programmatic token overrides

You can also supply overrides directly when calling `TokenService.ResolveTokens(...)`. BYO merges command-line overrides with the explicit dictionary you pass in.

Example:

```csharp
var text = "Tenant={{Tenant}}, Region={{Deployment.Region}}, LocalFrom={{DateTimeWindow}}, UtcFrom={{UtcDateTimeWindow}}";
var payload = new
{
    Deployment = new
    {
        Region = "westus"
    }
};

var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["Tenant"] = "prod",
    ["DateTimeWindow"] = "7d",
    ["UtcDateTimeWindow"] = "7d"
};

var resolved = TokenService.ResolveTokens(
    text,
    obj: payload,
    tokenOverrides: overrides);
```

## Object and JSON payload tokens

BYO can resolve token values from an object payload or a `JsonElement` payload.

Use dot notation for nested values:

- `{{Project.Repository.Name}}`
- `{{project.repository.name}}`
- `{{Deployment.Region}}`

Behavior details:

- Regular object payloads use case-insensitive public property lookup
- Regular object payloads do not resolve single-segment tokens such as `{{Name}}`
- `JsonElement` payloads support case-insensitive property lookup for both single-segment and dot-notation tokens

## Unresolved tokens

If BYO cannot resolve a token, or cannot read the file a `{{File:...}}` token names, it replaces that token with an empty string and shows a warning.

BYO does not keep unresolved token text in place, and it does not prompt for arbitrary missing token values.

## Examples

Save a command that uses stored settings/secrets and built-in tokens:

```bash
byo bookmarks set --name "Demo API Bearer Check" --folder "Examples/GettingStarted" --shell WindowsPowerShell --executable "curl.exe -s -H 'Authorization: Bearer {{Demo:ApiToken}}' '{{Demo:ApiBaseUrl}}/bearer?correlationId={{Guid}}'"
```

Run a saved command with a time window override:

```bash
byo run bookmark --name "Recent Errors" --DateTimeWindow 7d
```

Save a command that reads the release version from a file in the repository:

```bash
byo bookmarks set --name "Tag Release" --folder "Examples/Files" --shell WindowsPowerShell --executable "git -C '{{Demo:RepoRoot}}' tag v{{File:{{Demo:RepoRoot}}\VERSION}}"
```

