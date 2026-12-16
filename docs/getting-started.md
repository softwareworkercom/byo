# Getting Started Guide

This guide creates a simple but realistic API smoke-test flow using the public [data.gov.au](https://www.data.gov.au/) CKAN API with:

- 1 setting (`Demo:DataGovApiBaseUrl`)
- 1 secret (`Demo:DataGovApiKey`) collected by a pipeline step
- 2 saved commands
- 1 pipeline that runs the 2 commands in sequence

## Table of Contents

- [Prerequisites](#prerequisites)
- [1) Add one setting](#1-add-one-setting)
- [2) Create two saved commands](#2-create-two-saved-commands)
  - [Command 1: Search datasets (package_search)](#command-1-search-datasets-package_search)
  - [Command 2: List organizations (organization_list)](#command-2-list-organizations-organization_list)
- [3) Create one pipeline using the two commands](#3-create-one-pipeline-using-the-two-commands)
- [4) Validate what was created](#4-validate-what-was-created)
- [5) Run the pipeline](#5-run-the-pipeline)
- [6) Run interactively (optional)](#6-run-interactively-optional)

## Prerequisites

- .NET SDK 10+
- BYO CLI installed and available on your `PATH`

Quick check:

```bash
byo --help
```

The first time you run `byo` in a terminal it asks whether you want to give the CLI your own name, its [alias](alias.md). Answer no to skip it. You will not be asked again, and you can set one later with `byo configuration alias set`.

## 1) Add one setting

```bash
byo configuration settings set --key Demo:DataGovApiBaseUrl --value https://www.data.gov.au/data/api/3/action
```

## 2) Create two saved commands

### Command 1: Search datasets (package_search)

```bash
byo bookmarks set --name "Data.gov.au Package Search" --folder "Examples/GettingStarted" --shell WindowsPowerShell --executable "curl.exe  --ssl-no-revoke -H 'X-API-Key: {{Demo:DataGovApiKey}}' '{{Demo:DataGovApiBaseUrl}}/package_search?q=transport&rows=3'"
```

### Command 2: List organizations (organization_list)

```bash
byo bookmarks set --name "Data.gov.au Organization List" --folder "Examples/GettingStarted" --shell WindowsPowerShell --executable "curl.exe --ssl-no-revoke  -H 'X-API-Key: {{Demo:DataGovApiKey}}' '{{Demo:DataGovApiBaseUrl}}/organization_list?limit=10'"
```

## 3) Create one pipeline using the two commands

Run:

```bash
byo pipelines set --name "Data.gov.au API Smoke Test" --folder "Examples/GettingStarted"
```

When prompted, add steps in this order:

1. **Message**
   - Enter message to display: `Starting data.gov.au API smoke test`
   - Color: `Cyan`
   - Wait for Enter: `No`
2. **Input As Secret**
   - Prompt: `Enter data.gov.au API key`
   - Secret key: `Demo:DataGovApiKey`
3. **Execute Command**
   - Command: `Data.gov.au Package Search`
   - Run asynchronously: `No`
4. **Execute Command**
   - Command: `Data.gov.au Organization List`
   - Run asynchronously: `No`
5. **Done - Finish adding steps**

## 4) Validate what was created

```bash
byo configuration settings list
byo bookmarks list
byo pipelines list
```

The secret is not shown by `byo configuration settings list`. It is stored encrypted by the `InputAsSecret` step and resolved when the commands run. [`byo configuration secrets list`](secrets.md) shows that it exists, and `byo configuration secrets show --key Demo:DataGovApiKey` shows its value to you. The first time a command that uses the secret runs, BYO shows the command and asks you to approve it: a secret goes only into commands you approved.

## 5) Run the pipeline

```bash
byo run pipeline --name "Data.gov.au API Smoke Test" --folder "Examples/GettingStarted"
```

The pipeline runs immediately and executes both commands in sequence.

## 6) Run interactively (optional)

You can choose a saved command or pipeline from the bookmark hierarchy by
omitting `--name`:

```bash
byo run bookmark
byo run pipeline
```