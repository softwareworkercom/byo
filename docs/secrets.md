# secrets command group

Manage encrypted sensitive values such as API keys and passwords.

## Table of Contents

- [secrets set](#secrets-set)
  - [Syntax](#syntax)
  - [Options](#options)
  - [Examples](#examples)
  - [Behavior](#behavior)
- [secrets list](#secrets-list)
  - [Syntax](#syntax-1)
- [secrets delete](#secrets-delete)
  - [Syntax](#syntax-2)
- [secrets reencrypt](#secrets-reencrypt)
  - [Syntax](#syntax-3)
- [secrets export](#secrets-export)
  - [Syntax](#syntax-4)
  - [Options](#options-1)
  - [Examples](#examples-1)
  - [Behavior](#behavior-1)
- [secrets import](#secrets-import)
  - [Syntax](#syntax-5)
  - [Options](#options-2)
  - [Behavior](#behavior-2)
- [Sharing secrets with another computer](#sharing-secrets-with-another-computer)
  - [Steps](#steps)
  - [How the transfer file is protected](#how-the-transfer-file-is-protected)
  - [Limits](#limits)
  - [Transfer file format](#transfer-file-format)

## secrets set

Create or update an encrypted secret.

### Syntax

```bash
byo secrets set --key <key> --value <value>
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--key` | Yes | Secret key name |
| `--value` | Yes | Secret value |

### Examples

```bash
byo secrets set --key Demo:ApiKey --value sk_live_abc123xyz
byo secrets set --key DatabasePassword --value MySuperSecretPassword123
```

### Behavior

- Prompts before replacing an existing key
- Encrypts values at rest
- Fails with an error when the operating system credentials store, which holds the encryption key, is unavailable. See [key management](export.md#secrets)

## secrets list

List secrets.

### Syntax

```bash
byo secrets list
```

## secrets delete

Delete a secret.

### Syntax

```bash
byo secrets delete
```

## secrets reencrypt

Re-encrypt all stored secrets.

### Syntax

```bash
byo secrets reencrypt
```

## secrets export

Write chosen secrets to an encrypted transfer file for another computer, and show the one-time transfer code that opens it. Windows, macOS and Linux read each other's files. See [Sharing secrets with another computer](#sharing-secrets-with-another-computer).

### Syntax

```bash
byo secrets export --keys <keys> --file <file> [--expires <hours>]
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--keys` | Yes | Comma-separated secret keys or key prefixes to export, or `*` for every secret |
| `--file` | Yes | Path of the transfer file to create |
| `--expires` | No | Hours the file can be imported for. Default 24, at most 720 (30 days) |

### Examples

```bash
byo secrets export --keys Atlassian: --file team.byosecrets
byo secrets export --keys "Demo:ApiKey,Database:" --file transfer.byosecrets --expires 2
```

### Behavior

- In a terminal, leave out `--keys` to pick the secrets from a list. Scripts must pass it
- Lists the keys it exported, never their values, then shows the transfer code
- The code is shown once and stored nowhere. If it is lost, export again
- Replaces an existing file only after you confirm in a terminal. Scripts cannot replace one
- Leaves the secrets on this computer unchanged

## secrets import

Read a transfer file made by `secrets export` and store its secrets on this computer, encrypted with this computer's own key.

### Syntax

```bash
byo secrets import --file <file>
```

### Options

| Option | Required | Description |
|--------|----------|-------------|
| `--file` | Yes | Path of the transfer file |

### Behavior

- Asks for the transfer code with a hidden prompt. The code is never a command-line option, where the shell history and other processes could see it
- A script sends the code on standard input:

  ```bash
  echo "$TRANSFER_CODE" | byo secrets import --file transfer.byosecrets
  ```

- The code can be typed in upper or lower case, with or without the dashes. The letter O is read as the digit 0, and I or L as 1
- A secret that already exists with a different value is replaced only after you confirm in a terminal. Scripts never replace one: delete it first with `byo secrets delete`
- A key that already exists in settings is not imported
- Stores nothing when the code is wrong, the file was changed, or the file has expired
- Does not delete the transfer file. Delete it once every computer that needs it has imported it

## Sharing secrets with another computer

Secrets are encrypted with a key that never leaves the computer's credentials store, so copying `secrets.json` to another computer does not work. Move them with a transfer file instead. The two computers can run different operating systems.

### Steps

1. On the computer that has the secrets, export the ones to share:

   ```bash
   byo secrets export --keys Atlassian: --file team.byosecrets
   ```

   It shows a transfer code such as `7KQ2M-9XWTP-4HJ6R-BCN8D-V3YZA-5EFGS`.
2. Send the file by any means: email, chat, a shared drive.
3. Give the code by a different means: a call, a password manager, or read it from one screen and type it on the other.
4. On the other computer, import the file and enter the code when asked:

   ```bash
   byo secrets import --file team.byosecrets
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
