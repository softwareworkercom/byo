# configuration secrets command group

Manage encrypted sensitive values such as API keys and passwords.

A secret can be used without being read. Commands, plugins, pipelines and AI agents can have a secret filled in where it is needed, but only a person can see its value, and BYO puts a secret only into a command that a person approved. See [Who can read a secret](#who-can-read-a-secret).

## Table of Contents

- [Who can read a secret](#who-can-read-a-secret)
  - [What BYO checks](#what-byo-checks)
  - [What an AI agent can and cannot do](#what-an-ai-agent-can-and-cannot-do)
  - [After upgrading](#after-upgrading)
- [Sealing secrets](#sealing-secrets)
  - [Day to day](#day-to-day)
  - [What sealing does not stop](#what-sealing-does-not-stop)
- [configuration secrets set](#configuration-secrets-set)
  - [Syntax](#syntax)
  - [Options](#options)
  - [Examples](#examples)
  - [Behavior](#behavior)
- [configuration secrets list](#configuration-secrets-list)
  - [Syntax](#syntax-1)
  - [Behavior](#behavior-1)
- [configuration secrets show](#configuration-secrets-show)
  - [Syntax](#syntax-2)
  - [Options](#options-1)
  - [Behavior](#behavior-2)
- [configuration secrets delete](#configuration-secrets-delete)
  - [Syntax](#syntax-3)
- [configuration secrets reencrypt](#configuration-secrets-reencrypt)
  - [Syntax](#syntax-4)
  - [Behavior](#behavior-3)
- [configuration secrets export](#configuration-secrets-export)
  - [Syntax](#syntax-5)
  - [Options](#options-2)
  - [Examples](#examples-1)
  - [Behavior](#behavior-4)
- [configuration secrets import](#configuration-secrets-import)
  - [Syntax](#syntax-6)
  - [Options](#options-3)
  - [Behavior](#behavior-5)
- [configuration secrets approve](#configuration-secrets-approve)
  - [Syntax](#syntax-7)
  - [Options](#options-4)
  - [Examples](#examples-2)
  - [Behavior](#behavior-6)
- [configuration secrets seal](#configuration-secrets-seal)
  - [Syntax](#syntax-8)
  - [Behavior](#behavior-7)
- [configuration secrets unlock](#configuration-secrets-unlock)
  - [Syntax](#syntax-9)
  - [Options](#options-5)
  - [Behavior](#behavior-8)
- [configuration secrets lock](#configuration-secrets-lock)
  - [Syntax](#syntax-10)
- [configuration secrets unseal](#configuration-secrets-unseal)
  - [Syntax](#syntax-11)
  - [Behavior](#behavior-9)
- [configuration secrets status](#configuration-secrets-status)
  - [Syntax](#syntax-12)
- [Sharing secrets with another computer](#sharing-secrets-with-another-computer)
  - [Steps](#steps)
  - [How the transfer file is protected](#how-the-transfer-file-is-protected)
  - [Limits](#limits)
  - [Transfer file format](#transfer-file-format)

## Who can read a secret

BYO treats three things differently, by what the secret's value is wanted for:

| What is asked | Who may | How |
|---------------|---------|-----|
| **Use** a secret inside `byo`, for example a plugin command that signs a request | Anyone, an AI agent included | The value stays inside the `byo` process. If the command's output ever contains it, BYO masks it |
| **Put** a secret into something outside `byo`: a shell command through a `{{Key}}` token, or an MCP server's environment or headers | Anyone, once a person approved that exact command or server | [`byo configuration secrets approve`](#configuration-secrets-approve), or a prompt the first time you run it in a terminal |
| **Show** or export a secret's value | Only a person | [`byo configuration secrets show`](#configuration-secrets-show) and [`byo configuration secrets export`](#configuration-secrets-export) ask for a confirmation in a terminal, or for the passphrase once secrets are [sealed](#sealing-secrets) |

### What BYO checks

- `byo configuration secrets list` shows keys, never values. `byo configuration secrets set` does not show the value it replaces.
- A command, pipeline step or setting that names a secret in a `{{Key}}` token gets the value only when its exact text is approved. Changing the text withdraws the approval, so nobody can turn an approved command into `echo {{Key}}`.
- An MCP server that names secrets in `EnvSecrets` or `HeaderSecrets` gets them only when its definition is approved: the command or URL, arguments, environment and the secrets it names. See [MCP](mcp.md).
- Approvals are in `~/byo/approvals.json`, each signed with the key that decrypts secrets, so writing to the file does not make one.
- A secret that a command used is masked in everything BYO prints or logs afterwards, as `s********e`. A secret put into a command through a token is masked from four characters; a secret a plugin merely read is masked from twelve, because short values kept as secrets are often ordinary words.

### What an AI agent can and cannot do

BYO knows an AI agent started it when `BYO_AGENT_RUN` is set, which [`byo run agent`](agents.md) does for every agent it starts, or when the agent's own tool says so (Claude Code sets `CLAUDECODE`, Gemini CLI sets `GEMINI_CLI`).

An agent can list the keys, run approved commands and pipelines, call plugin commands that use secrets, and use the MCP servers it was given. An agent is refused, with a message that says why, when it tries to show or export a secret, approve the use of one, or seal, unlock or unseal secrets. An agent is never handed the credentials of its MCP servers; see [What reaches the agent](agents.md#mcp-tools).

Those refusals are immediate, but an agent could clear the variable. What holds against an agent that tries is the approval, and above all [sealing](#sealing-secrets): until secrets are sealed, their key is in the operating system's credentials store, where any program that runs as you can read it without going through `byo` at all.

### After upgrading

Commands, pipelines, settings and MCP servers that already use secrets were saved before approvals existed. Approve them once, in a terminal:

```bash
byo configuration secrets approve
```

It lists each one with the secrets it uses and asks once for all of them. Until then, the first run in a terminal asks you to approve that one command, and a script, a scheduled run or an agent is refused with a message that names `byo configuration secrets approve`.

Two other things changed. `byo configuration secrets list` no longer shows values: use `byo configuration secrets show --key <key>`. And `byo configuration secrets export` needs a person at a terminal, or the passphrase once secrets are sealed.

## Sealing secrets

Without sealing, the checks above are in `byo` itself, and the key that decrypts secrets is in the operating system's credentials store, which every program running as you can read. Sealing closes that:

```bash
byo configuration secrets seal
```

- You choose a passphrase. The key moves out of the credentials store into `~/byo/seal.json`, encrypted under the passphrase (AES-256-GCM, with a key derived by PBKDF2-HMAC-SHA256 with 600,000 rounds).
- Nothing can decrypt a secret until you unlock them with the passphrase. Unlocking starts BYO's secrets broker: a background `byo` process that holds the key in memory, as `ssh-agent` holds SSH keys, for 8 hours or until you sign out.
- Other `byo` processes ask the broker to decrypt over a named pipe that only your user can open. Both ends check that the other is the `byo` executable itself, so a different program cannot ask the broker for secrets or pose as it.
- Showing a secret, exporting, approving a new use of one, installing a plugin and unsealing ask for the passphrase each time. The broker cannot do any of them: it never returns the key and never signs an approval.

The passphrase cannot be recovered. If you lose it, the secrets are lost, so keep it in a password manager. An agent must never be given it.

### Day to day

```bash
byo configuration secrets unlock      # once a day, in your own terminal; asks for the passphrase
byo configuration secrets status      # sealed or not, locked or unlocked, and until when
byo configuration secrets lock        # forget the key now
```

While secrets are unlocked, everything works as before: saved commands, pipelines, plugins, scheduled runs and agents use secrets without anyone being asked. While they are locked, anything that needs a secret fails with `Secrets are sealed and locked`, and scheduled runs fail until you unlock again.

A script sends the passphrase on standard input, as `configuration secrets import` takes its code:

```bash
echo "$PASSPHRASE" | byo configuration secrets unlock
```

### What sealing does not stop

- **Using a secret.** An agent can still run an approved command or call a plugin or MCP server that uses a secret. That is the purpose; limit it by what you approve and which MCP servers an agent is given.
- **Code running inside `byo`.** A plugin runs inside `byo` and can use every secret, which is why installing one asks for the passphrase once secrets are sealed. Plugin files are in `~/byo/plugins`, which programs running as you can write: sealing does not check them.
- **Tampering with `byo` itself**, or attaching a debugger to it. A program that replaces the `byo` executable, or reads the broker's memory, defeats the broker. Release builds of `byo` ignore `DOTNET_STARTUP_HOOKS`, the usual way to load code into a .NET program.
- **A local MCP server's environment.** A stdio server receives its secrets as environment variables, as MCP requires, and other programs running as you can read a process's environment.
- **A development build.** When `byo` runs under the shared `dotnet` program (`dotnet byo.dll`), the broker cannot tell it from another .NET program. `byo configuration secrets status` says so.

## configuration secrets set

Create or update an encrypted secret.

### Syntax

```bash
byo configuration secrets set --key <key> --value <value>
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--key` | Yes | Secret key name |
| `--value` | Yes | Secret value |

### Examples

```bash
byo configuration secrets set --key Demo:ApiKey --value sk_live_abc123xyz
byo configuration secrets set --key DatabasePassword --value MySuperSecretPassword123
```

### Behavior

- Prompts before replacing an existing key, without showing the value it replaces
- Encrypts values at rest
- Fails with an error when the operating system credentials store, which holds the encryption key, is unavailable. See [key management](export.md#secrets)
- While secrets are [sealed](#sealing-secrets), they must be unlocked

## configuration secrets list

List the keys of the stored secrets.

### Syntax

```bash
byo configuration secrets list
```

### Behavior

- Shows keys only. Nothing is decrypted, so anyone may run it, and it works while sealed secrets are locked
- To see a value, use [`byo configuration secrets show`](#configuration-secrets-show)

## configuration secrets show

Show one secret's value. This is the only command that prints a secret, and it is for a person.

### Syntax

```bash
byo configuration secrets show --key <key>
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--key` | Yes | Key of the secret to show |

### Behavior

- In a terminal, leave out `--key` to pick the secret from a list
- Asks you to confirm in a terminal. A script is refused
- While secrets are [sealed](#sealing-secrets), asks for the passphrase instead, every time, and works whether or not they are unlocked. A script sends the passphrase on standard input
- Refuses when an AI agent started `byo`, whatever is typed

## configuration secrets delete

Delete a secret.

### Syntax

```bash
byo configuration secrets delete
```

## configuration secrets reencrypt

Re-encrypt all stored secrets.

### Syntax

```bash
byo configuration secrets reencrypt
```

### Behavior

- Approvals were signed with the key that is replaced, so they stop being valid. Approve again with [`byo configuration secrets approve`](#configuration-secrets-approve)
- Refuses while secrets are [sealed](#sealing-secrets): unseal, re-encrypt, then seal again

## configuration secrets export

Write chosen secrets to an encrypted transfer file for another computer, and show the one-time transfer code that opens it. Windows, macOS and Linux read each other's files. See [Sharing secrets with another computer](#sharing-secrets-with-another-computer).

### Syntax

```bash
byo configuration secrets export --keys <keys> --file <file> [--expires <hours>]
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--keys` | Yes | Comma-separated secret keys or key prefixes to export, or `*` for every secret |
| `--file` | Yes | Path of the transfer file to create |
| `--expires` | No | Hours the file can be imported for. Default 24, at most 720 (30 days) |

### Examples

```bash
byo configuration secrets export --keys Atlassian: --file team.byosecrets
byo configuration secrets export --keys "Demo:ApiKey,Database:" --file transfer.byosecrets --expires 2
```

### Behavior

- Needs a person, as showing a secret does: whoever has the file and its code can read the secrets. It asks you to confirm in a terminal, or for the passphrase while secrets are [sealed](#sealing-secrets), and refuses an AI agent
- In a terminal, leave out `--keys` to pick the secrets from a list
- Lists the keys it exported, never their values, then shows the transfer code
- The code is shown once and stored nowhere. If it is lost, export again
- Replaces an existing file only after you confirm in a terminal. Scripts cannot replace one
- Leaves the secrets on this computer unchanged

## configuration secrets import

Read a transfer file made by `configuration secrets export` and store its secrets on this computer, encrypted with this computer's own key.

### Syntax

```bash
byo configuration secrets import --file <file>
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--file` | Yes | Path of the transfer file |

### Behavior

- Asks for the transfer code with a hidden prompt. The code is never a command-line option, where the shell history and other processes could see it
- A script sends the code on standard input:

  ```bash
  echo "$TRANSFER_CODE" | byo configuration secrets import --file transfer.byosecrets
  ```

- The code can be typed in upper or lower case, with or without the dashes. The letter O is read as the digit 0, and I or L as 1
- A secret that already exists with a different value is replaced only after you confirm in a terminal. Scripts never replace one: delete it first with `byo configuration secrets delete`
- A key that already exists in settings is not imported
- Stores nothing when the code is wrong, the file was changed, or the file has expired
- Does not delete the transfer file. Delete it once every computer that needs it has imported it

## configuration secrets approve

Approve the saved commands, pipelines, settings and MCP servers that use secrets. BYO puts a secret only into text a person approved; see [Who can read a secret](#who-can-read-a-secret).

### Syntax

```bash
byo configuration secrets approve [--command <name>] [--pipeline <name>] [--folder <bookmark>] [--setting <key>] [--mcp <name>] [--text <text>]
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--command` | No | Name of one saved command to approve |
| `--pipeline` | No | Name of one pipeline to approve: its own commands and the saved commands it runs |
| `--folder` | No | Bookmark of the command or pipeline, when the name is used in several |
| `--setting` | No | Key of one setting to approve |
| `--mcp` | No | Name of one MCP server to approve |
| `--text` | No | One exact text to approve, for a command a plugin builds itself |

### Examples

```bash
byo configuration secrets approve
byo configuration secrets approve --command "Call API" --folder Operations
byo configuration secrets approve --mcp github
```

### Behavior

- With no option, finds everything that uses a secret and is not approved yet, shows each text with the secrets it can receive, and asks once for all of them
- Asks you to confirm in a terminal, or for the passphrase while secrets are [sealed](#sealing-secrets). A script is refused unless secrets are sealed and it sends the passphrase on standard input. An AI agent is always refused
- An approval is for the exact text. After you change a command, a pipeline step, a setting or an MCP server, approve it again
- Running an unapproved command in a terminal asks you to approve it on the spot, so `configuration secrets approve` is needed only for what runs without you: scripts, schedules and agents

## configuration secrets seal

Put the secrets' key behind a passphrase, out of reach of other programs and AI agents. See [Sealing secrets](#sealing-secrets).

### Syntax

```bash
byo configuration secrets seal
```

### Behavior

- Asks twice for a new passphrase of at least 8 characters. A script sends it on standard input
- Moves the key from the operating system's credentials store into `~/byo/seal.json`, encrypted under the passphrase, then unlocks secrets for 8 hours
- Existing secrets and approvals keep working: the key is the same
- The passphrase cannot be recovered. Without it the secrets are lost
- Refuses an AI agent

## configuration secrets unlock

Unlock sealed secrets with the passphrase, so commands, plugins and agents can use them.

### Syntax

```bash
byo configuration secrets unlock [--hours <hours>]
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--hours` | No | Hours to stay unlocked. Default 8, at most 24 |

### Behavior

- Asks for the passphrase with a hidden prompt, up to three times. A script sends it on standard input
- Starts BYO's secrets broker, a background `byo` process that holds the key until the time is up, `byo configuration secrets lock` runs, or you sign out
- Refuses an AI agent, even one that has the passphrase

## configuration secrets lock

Lock sealed secrets now. The broker stops and forgets the key. Anyone may lock; only a person can unlock.

### Syntax

```bash
byo configuration secrets lock
```

## configuration secrets unseal

Remove the passphrase and put the key back in the operating system's credentials store.

### Syntax

```bash
byo configuration secrets unseal
```

### Behavior

- Asks for the passphrase
- Afterwards secrets work without unlocking, and any program running as you can read the key again

## configuration secrets status

Show how secrets are protected: sealed or not, locked or unlocked and until when, and whether an AI agent started this `byo`. It shows no secret.

### Syntax

```bash
byo configuration secrets status
```

## Sharing secrets with another computer

Secrets are encrypted with a key that never leaves the computer, so copying `secrets.json` to another computer does not work. Move them with a transfer file instead. The two computers can run different operating systems.

### Steps

1. On the computer that has the secrets, export the ones to share:

   ```bash
   byo configuration secrets export --keys Atlassian: --file team.byosecrets
   ```

   It shows a transfer code such as `7KQ2M-9XWTP-4HJ6R-BCN8D-V3YZA-5EFGS`.
2. Send the file by any means: email, chat, a shared drive.
3. Give the code by a different means: a call, a password manager, or read it from one screen and type it on the other.
4. On the other computer, import the file and enter the code when asked:

   ```bash
   byo configuration secrets import --file team.byosecrets
   ```

5. Delete the transfer file.

### How the transfer file is protected

- The file is encrypted with AES-256-GCM. Its key is derived with HKDF-SHA256 from the transfer code
- The code is 30 random letters and digits, 150 bits, generated by `byo`. It cannot be guessed, unlike a passphrase someone chooses
- Secret names and values are encrypted together. The file shows only its format, version, and the dates it was created and expires
- Those visible fields are authenticated: a file changed in any way does not open
- No public key is involved, so the file is as safe against a future quantum computer as AES-256 itself

### Limits

- Whoever has both the file and the code can read the secrets. Never send them together
- The same code opens the file on any number of computers until it expires
- The expiry is enforced by `byo`, not by the encryption. It stops a stale file from being imported; it does not destroy what the file holds. If a file and its code may both have leaked, change those secrets at their source
- Sharing makes a copy that cannot be taken back. To withdraw access, change the secret at its source

### Transfer file format

The file is JSON, so it survives email and chat:

```json
{
  "format": "byo-secrets-transfer",
  "version": 1,
  "created": "2026-12-09T10:00:00Z",
  "expires": "2026-12-10T10:00:00Z",
  "salt": "<base64, 32 bytes>",
  "nonce": "<base64, 12 bytes>",
  "tag": "<base64, 16 bytes>",
  "data": "<base64, the encrypted names and values>"
}
```
