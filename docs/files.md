# files command group

Save text files under a key, the way settings and secrets are saved, and insert their contents into commands, workflows and settings with `{{Key}}`. Use a saved file for a value too long or too structured to type as a setting: a request body, a script, a prompt or a template.

## Table of Contents

- [files set](#files-set)
  - [Syntax](#syntax)
  - [Options](#options)
  - [Examples](#examples)
  - [Behavior](#behavior)
- [files list](#files-list)
  - [Syntax](#syntax-1)
- [files delete](#files-delete)
  - [Syntax](#syntax-2)
  - [Behavior](#behavior-1)
- [Using a saved file](#using-a-saved-file)

## files set

Save a copy of a text file under a key.

### Syntax

```bash
byo files set --key <key> --file <path>
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--key` | Yes | Key to save the file under |
| `--file` | Yes | Path of the text file to save |

### Examples

```bash
byo files set --key Demo:SearchBody --file ./requests/search.json
byo files set --key Prompts:ReleaseReview --file '~/prompts/release-review.md'
```

### Behavior

- Copies the file's contents into BYO, so commands keep working if the original file moves or is deleted. Changes to the original are picked up only when you run `files set` again
- A relative `--file` path is resolved against the current directory, like any path you type on the command line, and a path that starts with `~` against your home folder. Spaces and double quotes around the path are removed. A relative path in a `{{File:path}}` token is different: it is resolved against BYO's [storage location](export.md#storage-location)
- Saves text files only. The file is read as UTF-8 unless it starts with a byte order mark for another encoding, and a file that contains null characters, such as an image, is refused
- A key belongs to one of settings, secrets or files: saving a file under a key that a setting or secret uses fails, and so does the reverse
- Prompts before replacing an existing file. Scripts cannot replace one; delete it first
- In an interactive session, omitting `--key` lets you pick an existing file to replace and omitting `--file` prompts for the path
- Saved files are stored unencrypted in `files.json`. Keep sensitive values in [secrets](secrets.md)

## files list

List saved files with their size in characters and their first line.

### Syntax

```bash
byo files list
```

## files delete

Delete a saved file.

### Syntax

```bash
byo files delete --key <key>
```

### Behavior

- Deletes the exact key provided by `--key`, and fails when no file is saved under it
- Does not touch the original file on disk

## Using a saved file

Reference a saved file with `{{Key}}`, exactly as you reference a setting or secret. BYO looks the token up in settings, secrets and files together; see [Token Replacement](token-replacement.md#settings-secrets-and-saved-files).

```bash
byo commands set --name "Search Packages" --bookmark "Examples/Files" --shell WindowsPowerShell --executable "Invoke-RestMethod -Method Post -ContentType 'application/json' -Uri '{{Demo:ApiBaseUrl}}/search' -Body '{{Demo:SearchBody}}'"
byo settings set --key System:Agents:release-reviewer:Prompt --value '{{Prompts:ReleaseReview}}'
```

- The contents are inserted whole. Line breaks at the end of the file are removed so a one-line file fits inside a command; everything else is kept
- A `|` in a saved file is content, not a list of values to choose from as it is in a setting
- BYO shows the file's size when it resolves the token, never its contents
- To read a file from disk each time instead of saving a copy, use a [`{{File:path}}` token](token-replacement.md#file-tokens)
