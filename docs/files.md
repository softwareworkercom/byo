# configuration files command group

Save the path of a text file under a key, the way settings and secrets are saved, and insert the file's contents into commands, pipelines and settings with `{{Key}}`. Use a saved file for a value too long or too structured to type as a setting: a request body, a script, a prompt or a template. BYO keeps only the path and reads the file each time the key is used, so the file stays where it is and your edits to it are picked up straight away.

## Table of Contents

- [configuration files set](#configuration-files-set)
  - [Syntax](#syntax)
  - [Options](#options)
  - [Examples](#examples)
  - [Behavior](#behavior)
- [configuration files list](#configuration-files-list)
  - [Syntax](#syntax-1)
- [configuration files delete](#configuration-files-delete)
  - [Syntax](#syntax-2)
  - [Behavior](#behavior-1)
- [Using a saved file](#using-a-saved-file)

## configuration files set

Save the path of a text file under a key.

### Syntax

```bash
byo configuration files set --key <key> --file <path>
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--key` | Yes | Key to save the file's path under |
| `--file` | Yes | Path of the text file. Only the path is saved, not the contents |

### Examples

```bash
byo configuration files set --key Demo:SearchBody --file ./requests/search.json
byo configuration files set --key Prompts:ReleaseReview --file '~/prompts/release-review.md'
```

### Behavior

- Saves the file's full path, never its contents. The file is read each time a `{{Key}}` token uses it, so edit the file and the next command picks up the change. If you move, rename or delete the file, the token is replaced with an empty string and a warning; run `configuration files set` again with the new path
- A relative `--file` path is resolved against the current directory, like any path you type on the command line, and a path that starts with `~` against your home folder, and the resulting full path is saved. Spaces and double quotes around the path are removed. A relative path in a `{{File:path}}` token is different: it is resolved against BYO's [storage location](export.md#storage-location)
- The file must exist and be a text file when you save it. It is read as UTF-8 unless it starts with a byte order mark for another encoding, and a file that contains null characters, such as an image, is refused
- A key belongs to one of settings, secrets or files: saving a file under a key that a setting or secret uses fails, and so does the reverse
- Prompts before replacing an existing file. Scripts cannot replace one; delete it first
- In an interactive session, omitting `--key` lets you pick an existing file to replace and omitting `--file` prompts for the path
- The file's contents are not encrypted or treated as secrets. Keep sensitive values in [secrets](secrets.md)
- Earlier versions of BYO saved a copy of the file's contents instead of its path. Such a key is no longer inserted: `configuration files list` marks it, and a token that uses it is replaced with an empty string and a warning. Delete it and save the path again

## configuration files list

List saved files with their paths and each file's current size in characters, or `not found` for a file that is no longer there.

### Syntax

```bash
byo configuration files list
```

## configuration files delete

Delete a saved file's key.

### Syntax

```bash
byo configuration files delete --key <key>
```

### Behavior

- Deletes the exact key provided by `--key`, and fails when no file is saved under it
- Does not touch the file on disk

## Using a saved file

Reference a saved file with `{{Key}}`, exactly as you reference a setting or secret. BYO looks the token up in settings, secrets and files together; see [Token Replacement](token-replacement.md#settings-secrets-and-saved-files).

```bash
byo bookmarks set --name "Search Packages" --folder "Examples/Files" --shell WindowsPowerShell --executable "Invoke-RestMethod -Method Post -ContentType 'application/json' -Uri '{{Demo:ApiBaseUrl}}/search' -Body '{{Demo:SearchBody}}'"
byo configuration settings set --key System:Agents:release-reviewer:Prompt --value '{{Prompts:ReleaseReview}}'
```

- The file is read when the token is resolved, and its contents are inserted whole. Line breaks at the end of the file are removed so a one-line file fits inside a command; everything else is kept
- A `|` in a saved file is content, not a list of values to choose from as it is in a setting
- BYO shows the file's path and size when it resolves the token, never its contents
- A file that cannot be read, such as a missing file, is replaced with an empty string, with a warning that gives the reason
- A [`{{File:path}}` token](token-replacement.md#file-tokens) also reads a file each time, but its path is written in the command itself. A saved file keeps the path in one place under a key: commands refer to it by name, and when the file moves you change the path once with `configuration files set`
