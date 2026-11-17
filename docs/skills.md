# AI Skills

Use `byo skills` or the SDK's `SkillService` to manage Agent Skills stored under `~/byo/skills/<name>/SKILL.md` and install them into AI tools' user or project skill directories. Each skill uses the standard YAML frontmatter fields `name` and `description`, followed by Markdown instructions; supporting files and directories are preserved when metadata or instructions are updated.

To run a prompt with the current BYO library and MCP servers without installing vendor copies, use [CLI agents over ACP](agents.md): `byo agents run --agent copilot --prompt 'Use the release skill to review this project.'`. Agent target IDs come from this same catalog; tools without a known ACP launcher require an explicit adapter.

## CLI commands

| Command | Purpose |
| --- | --- |
| `byo skills set` | Create or update a skill in the BYO library |
| `byo skills list` | List library skills, descriptions, and directories |
| `byo skills show --name <name>` | Display a library skill's metadata and Markdown instructions |
| `byo skills targets` | List supported AI tool IDs and user skill directories |
| `byo skills install` | Copy a complete library skill bundle to selected AI tools |
| `byo skills delete --name <name>` | Delete a library skill and its supporting files, not installed copies |

### Create or update a skill

```powershell
byo skills set --name release-checklist --description 'Guidance for preparing a safe release.' --instructions 'Verify tests and review the change log.'
byo skills set --name release-checklist --description 'Updated release guidance.' --file '.\release-instructions.md'
byo skills list
byo skills show --name release-checklist
```

`set` requires `--name`, `--description`, and exactly one of `--instructions` or `--file`. The file contains the UTF-8 Markdown **body only**, without YAML frontmatter; BYO generates the metadata. Relative file paths are resolved from the current directory. Existing skills are updated without deleting supporting resources. Add scripts, assets, and references to the displayed library directory before installing the bundle. This command does not import an existing `SKILL.md` or supporting files automatically.

### Discover targets and install

```powershell
byo skills targets
byo skills targets --directory 'C:\Projects\Example'
byo skills install --name release-checklist --targets claude,codex,copilot,antigravity
byo skills install --name release-checklist --targets copilot,codex --scope project --directory 'C:\Projects\Example'
byo skills install --name release-checklist --targets all --overwrite true
```

`--targets` is required: specify a comma-separated list of IDs from `skills targets`, or `all` on its own. IDs are case-insensitive. Shared destinations are copied once. The catalog lists supported tools, not detected applications; installing can create directories for tools that are not installed.

`--scope` is `user` (the default) or `project`. Project scope requires `--directory`; relative project paths are accepted. User scope rejects `--directory` to prevent accidentally installing to the wrong scope. `targets --directory` only displays paths and does not create directories.

Existing destination skills cause an error unless `--overwrite true` is supplied. Overwrite replaces only the named skill directory, removing obsolete resources, without modifying sibling skills or the BYO source. `--overwrite false` is the default. Review the [installation behavior and supported targets](#installing-into-ai-tools) below before using `all` or overwrite. Only install trusted bundles; no bundled scripts are executed by installation.

### Delete a library skill

```powershell
byo skills delete --name release-checklist --yes true
```

Without `--yes true`, interactive sessions prompt for confirmation and scripts fail with an explanation. `--yes` and `--overwrite` require explicit `true` or `false` values, matching BYO's value-taking options. Deletion removes the entire library skill directory, including supporting files. Installed copies remain unchanged. After updating a library skill, reinstall it with `--overwrite true` to publish the update to AI tools.

## Managing AI Skills

The SDK exposes the same library operations:

```csharp
using SoftwareWorker.BYO.SDK.Services;

var skill = SkillService.Create(
	"release-checklist",
	"Guidance for preparing a safe release.",
	"# Release checklist\n\nVerify tests and review the change log.");
var installedSkills = SkillService.GetList();
var sameSkill = SkillService.GetByName("release-checklist");
SkillService.Update(skill.Name, "Updated release guidance.", "Review tests, notes, and deployment status.");
// Delete removes the skill folder, including its supporting files.
// SkillService.Delete(skill.Name);
```

Names must follow the Agent Skills slug format (lowercase letters, digits, and single hyphens; at most 64 characters). Descriptions are limited to 1024 characters. `GetByName` returns `null` when the skill is absent; updating or deleting an absent skill throws `KeyNotFoundException`. `AiSkill` exposes its name, description, instructions, and directory path so handlers can read supporting resources.

## Installing into AI tools

BYO's skill directory is the source library, not an AI tool's discovery directory. Use `GetInstallTargets` and `Install` to copy a skill into one tool, selected tools, or the whole supported catalog:

```csharp
using SoftwareWorker.BYO.SDK.Model.Enums;
using SoftwareWorker.BYO.SDK.Services;

var targets = SkillService.GetInstallTargets();
var claude = targets.Single(target => target.Id == "claude");
var installed = SkillService.Install("release-checklist", claude);

// Install into every supported user-level directory (explicitly opt in to replacement).
var allInstalls = SkillService.Install("release-checklist", targets, overwrite: true);

// Project scope requires an explicit absolute project directory.
var projectTargets = SkillService.GetInstallTargets(
	projectDirectoryPath: Path.GetFullPath("."));
var selected = projectTargets.Where(target => target.Id is "copilot" or "codex" or "antigravity");
var projectInstalls = SkillService.Install(
	"release-checklist", selected, SkillInstallScopeEnum.Project);
```

The catalog includes these directory conventions. User paths below are relative to the home directory (`~`); project paths are relative to the supplied project root.

| Target ID | Tool | User directory | Project directory |
| --- | --- | --- | --- |
| `claude` | Claude Code | `.claude/skills` | `.claude/skills` |
| `codex` | OpenAI Codex | `.agents/skills` | `.agents/skills` |
| `copilot` | GitHub Copilot | `.copilot/skills` | `.github/skills` |
| `antigravity` | Google Antigravity | `.gemini/config/skills` | `.agents/skills` |
| `gemini` | Gemini CLI | `.gemini/skills` | `.gemini/skills` |
| `cursor` | Cursor | `.cursor/skills` | `.cursor/skills` |
| `windsurf` | Windsurf | `.codeium/windsurf/skills` | `.windsurf/skills` |
| `opencode` | OpenCode | `.config/opencode/skills` | `.opencode/skills` |
| `amp` | Amp | `.config/agents/skills` | `.agents/skills` |
| `goose` | Goose | `.config/goose/skills` | `.goose/skills` |
| `droid` | Factory Droid | `.factory/skills` | `.agents/skills` |
| `kilo` | Kilo Code | `.kilo/skills` | `.agents/skills` |
| `devin` | Devin for Terminal | `.config/devin/skills` | `.devin/skills` |
| `crush` | Crush | `.config/crush/skills` | `.crush/skills` |
| `openclaw` | OpenClaw | `.openclaw/skills` | `skills` |
| `tabnine` | Tabnine CLI | `.tabnine/agent/skills` | `.tabnine/agent/skills` |
| `universal`, `cline`, `pi`, `warp`, `zed`, `kimi` | Shared Agent Skills, Cline, Pi, Warp, Zed, Kimi Code CLI | `.agents/skills` | `.agents/skills` |
| `roo`, `continue`, `kiro`, `qwen`, `trae`, `augment`, `junie`, `openhands`, `mistral-vibe`, `codebuddy`, `command-code`, `forgecode`, `iflow`, `qoder`, `rovo-dev`, `mcpjam`, `zencoder` | Other supported tools | Their tool-specific directories returned by `GetInstallTargets()` | Their tool-specific directories returned by `GetInstallTargets()` |

Defaults follow the tools' documented skill discovery conventions: [Claude Code](https://code.claude.com/docs/en/skills), [Codex](https://developers.openai.com/codex/skills/), [Copilot](https://docs.github.com/en/copilot/concepts/customizations/agent-skills), [Antigravity](https://antigravity.google/docs/skills), [Gemini CLI](https://geminicli.com/docs/cli/skills/), [Cursor](https://cursor.com/docs/skills), [OpenCode](https://opencode.ai/docs/skills/), and the [Skills ecosystem target catalog](https://github.com/vercel-labs/skills/blob/main/src/agents.ts). Directory conventions can change with tool versions. Global defaults honor `CLAUDE_CONFIG_DIR`, `XDG_CONFIG_HOME`, and `VIBE_HOME`. An explicit absolute `userProfileDirectoryPath` resolves defaults under that home instead, without environment overrides.

For an unlisted tool, a different version's directory, or a custom configuration, pass a `SoftwareWorker.BYO.SDK.Model.SkillInstallTarget` with absolute user/project skills-directory paths; use `null` for an unsupported scope. Installing to all targets is explicit: the catalog does not detect installed applications, and installing creates missing target directories.

Installation copies the original `SKILL.md`, scripts, assets, references, and empty directories without rewriting their contents. Shared destinations are deduplicated; the return value contains one `AiSkill` per unique installed directory. No scripts or vendor commands are executed. Source and destination overlap, symbolic links/junctions, invalid paths/scopes, and empty target sets are rejected. Only install trusted skill bundles.

Existing skill directories are rejected by default. With `overwrite: true`, only the named skill directory is replaced, including removal of obsolete resources; sibling skills and the BYO source library are untouched. Each copy is staged before the destination is replaced, so a failed copy leaves the existing skill intact. All targets are checked for conflicts before copying; an I/O failure during a multi-target install propagates and may leave earlier targets installed (there is no cross-tool transaction). BYO library updates and deletion do not automatically modify installed copies; reinstall with overwrite to publish updates. Tools may need their skills reloaded or a new session, and local personal skills are not automatically uploaded to cloud agents.

See the [storage layout](export.md#ai-skills) and [plugin development guide](building-a-plugin.md).
