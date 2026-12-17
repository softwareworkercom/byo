# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

Astro, deployed as static output to GitHub Pages from this repository. Confirmed by the user. GitHub Pages means static only: no server-side rendering, no API routes, no server-held secrets. Existing `docs/*.md` is the documentation source and should be reused rather than re-authored.

The product being marketed is a terminal CLI (.NET 10, `byo`); this repository's design surface is the marketing + documentation site that sits in front of it, not the CLI's own terminal UX.

## Users

**Primary: the solo developer, on their own machine.** Someone who works in a terminal all day and keeps re-deriving the same commands — digging through shell history, notes, or Slack to recover the flags and scripts that worked last time. The job is recall and repetition: save the exact command that worked, run it again without thinking.

**Secondary, real but not the entry point: the team lead standardizing a team.** Someone authoring pipelines other people run, to cut onboarding friction and make setup, deployment, and debugging steps reproducible across a team. Confirmed as a genuine audience, explicitly ranked behind the solo developer.

**Third audience, adjacent: plugin and SDK authors.** Developers extending BYO by publishing NuGet packages against `BYO.SDK`. Not a primary design target, but the plugin system is a real product capability the site must represent.

## Product Purpose

BYO CLI is one automation platform for both kinds of work in a process: deterministic execution for the steps that are known, and AI-powered reasoning for the ones that are not. It lets a developer save shell commands by name, group them into multi-step pipelines, keep configuration as settings, and collect sensitive values into a locally encrypted secrets store — then run any of it by name, on a schedule, or in the background — and hand a task no saved command covers to an AI agent that reasons through it.

Success is a developer who stops looking things up: the command they need is already saved, and the pipeline they used to run by hand is one invocation.

The site's job is to make that shift legible to someone who has never heard of BYO, and to get them from landing to installed to first saved command without leaving the page or the terminal.

## Positioning

**The centre, set by the user on 2026-12-17: "Your tools. Your workflows. Your CLI."** It is the hero of every marketing surface (the landing page and the README), and each of the three phrases heads one section, in this order. Your tools: BYO works with what the user already has (their shell, their AI coding tool or a local model, their MCP servers, their NuGet feeds, their machine) instead of replacing it. Your workflows: saved commands, pipelines, schedules and secrets, with an AI agent for the steps no script covers. Your CLI: the user's own name for it (the alias), their own commands and agents through plugins, and the SDK doing the plumbing. "Workflows" is the marketing word for what the product calls commands and pipelines; body copy uses the product's terms.

**The cornerstone, set by the user on 2026-12-05, now the closing statement.** Until 2026-12-17 every marketing surface was built around these three lines; since then they close the landing page and the README, after the three sections above, in this order:

> Automate the Known. Master the Unknown.
> Precision where it matters. Intelligence where it counts.
> One automation platform combining deterministic execution and AI-powered reasoning to handle the entire spectrum of business processes.

The known is deterministic execution: saved commands, pipelines, schedules, background runs, settings and secrets, run exactly as written every time. The unknown is AI-powered reasoning: agents asked to do a task with `--task`, running on the user's own AI coding tool over ACP. On the site, the statement band sets the first line in sentence case ("Automate the known. Master the unknown.") with the second as its tagline; the README follows suit.

The mechanism a neighbouring product could not truthfully copy: **everything stays local and inspectable.** Commands, settings, pipelines, and secrets live as plain JSON in `~/byo` (`%USERPROFILE%\byo` on Windows), with secrets encrypted at rest. There is no account, no sync service, no hosted backend. This is a deliberate position, not a missing feature — it is why secrets can be collected by a pipeline step at all. The claim covers BYO's own data, not agent runs: an agent's prompt, instructions and tool results go to its AI provider, so copy must never say an agent run stays on the machine.

The second differentiator: **pipelines compose saved commands, and the whole thing extends through NuGet plugins.** A pipeline step can display a message, prompt for a secret, or execute a saved command; token replacement (`{{Key}}`) resolves settings and secrets at run time. Plugins published as `BYO.Plugin.*` packages add new command groups to the CLI itself.

The CLI is free, MIT-licensed, and open source. There is no paid tier, no pricing page, and nothing to sell — the site persuades toward installation and a GitHub star, not a purchase.

## Operating Context

- **Install** is a single piped command: `curl ... install.sh | bash` on macOS/Linux, `iwr ... install.ps1 | iex` on Windows. The installers detect OS/architecture, download the matching binary, verify a SHA256 checksum, and add it to PATH. Installation is also possible as a .NET tool (`ToolCommandName: byo`).
- **Everything follows one grammar:** `byo <group> <action> [options]`. The six groups are `run`, `bookmarks`, `pipelines`, `configuration` (which holds `settings`, `secrets`, `files` and `alias`, so `byo configuration settings set`), `plugins`, and `agents` (renamed on 2026-12-17: `commands` became `bookmarks`, `workflows` became `pipelines`, and `settings`, `secrets`, `files` and `alias` moved under `configuration`).
- **Running `byo` with no arguments opens an interactive shell** with autocompletion, syntax highlighting, inline history suggestions, and a prompt whose `>` turns red when the last command failed. It only starts in a real TTY; redirected input falls back to usage output.
- **Users can give the CLI their own name.** An alias is a custom CLI name, such as a product or team name. On the first interactive run `byo` asks for one and writes it to the profile of every shell it finds on the machine (PowerShell, cmd, bash, zsh, fish), so every command runs under that name. The interactive shell prompt shows it too. `byo configuration alias set` and `byo configuration alias delete` manage it later.
- **Data lives in `~/byo`** as `commands.json`, `settings.json`, `workflows.json`, `secrets.json`, and `shell_history.txt` (lines that look sensitive are not written to history).
- The audience is in a terminal when they arrive and will be in a terminal thirty seconds later. The site is read in a browser but every outcome it drives happens in a shell.

## Capabilities and Constraints

**Confirmed capabilities**

- Save, list, and delete named shell commands, organized by a `--folder` hierarchy, with a target shell per command: Windows PowerShell (the Windows default), cross-platform PowerShell 7+, Cmd, WSL, or MXC.
- Multi-step pipelines built from step types including Message, Input As Secret, and Execute Command; steps run in sequence and can run asynchronously.
- Settings as non-sensitive key/value pairs; secrets encrypted at rest. Secrets can be set directly via the `configuration secrets` group (`set`, `list`, `delete`, `reencrypt`) or collected during a run by a pipeline `InputAsSecret` step. `configuration secrets export` and `configuration secrets import` move chosen secrets to another computer in an encrypted file opened by a one-time code; there is still no sync service. Verified against `byo --help` on 2026-10-03; earlier drafts of this brief wrongly claimed there was no secrets group.
- Token replacement resolves `{{Key}}` against settings and secrets when a command runs.
- `--schedule` to repeat a command on a schedule and `--async` to run it in the background, available on executable commands.
- Interactive selection: omitting `--name` on `byo run` lets the user pick from the bookmark hierarchy.
- AI agents: `byo agents set`, `list` and `delete` manage agents (including Hub-and-Spoke agent packages installed with `--path`) in the same bookmark hierarchy, `byo agents mcp add` adds the MCP servers they use, `byo agents model list` lists the models a harness offers, and `byo run agent --harness <id> --model <id> --task "..."` asks one to do a task over ACP with an installed AI coding tool such as Claude Code, Copilot or Codex, or on a local model inside BYO itself with the built-in `local` tool (`byo agents model download` fetches a model); the harness and model are required on every run, and other run options come from `System:Agents:` settings. Plugins can ship agents registered in code with `IAgentProvider`. Verified against `byo --help` on 2026-12-05.
- Plugin discovery, install, and uninstall from NuGet.org (the list shows every `BYO.Plugin.*` package; the `System:Plugins:NuGetOrgOwners` setting, added 2026-12-17 with no default owner by the user's ruling, restricts it to chosen owners), from any other NuGet V3 feed such as Azure Artifacts or GitHub Packages, and from local `.nupkg` folders. Sources are configured in settings with credentials kept in secrets. Dependencies are fetched from the same sources.
- `alias set` and `alias delete` to manage a custom name for the CLI, chosen by the user and deployed as a shell alias to the profiles of the shells installed on the machine.
- `BYO.SDK` for plugin authors, including `ExportService` for writing `DataTable` results to a timestamped JSON export. `BYO.Integrations` ships API connectors (Jira, Confluence, GitHub, Azure DevOps, Google Calendar, Microsoft Graph, Stripe, Telegram, Toggl, Auth0, Bitwarden, HashiCorp Vault, Raindrop, AgentMail, Turso) for SDK consumers.

**Constraints**

- The site must be static. GitHub Pages hosting rules out anything requiring a server at request time.
- Requires .NET 10 to build; the shipped binaries are self-contained per platform.
- Version is **0.50.0** — pre-1.0. The site must not imply a stable 1.0 release or long production track record.
- **Linux and macOS are explicitly under-tested.** The README currently opens with a call for testers on those platforms. Any cross-platform claim on the site must stay honest about this.
- Terminology to use exactly as the product does: *commands*, *pipelines*, *settings*, *secrets*, *bookmarks*, *plugins*, *steps*, *token replacement*, *interactive shell*, *agents*.

**Open / undecided**

- Whether the site replaces, mirrors, or redirects whatever currently answers at `www.byocli.com` (referenced as `PackageProjectUrl`). The user confirmed there is no live site to preserve.
- Whether `docs/*.md` is consumed in place by the Astro build or copied into a site content directory.

## Brand Commitments

- **Name:** BYO CLI. The binary and the command are `byo` (lowercase).
- **Company:** Software Worker (`byocli` on GitHub and NuGet). Author: Leandro Monaco.
- **Domain:** `www.byocli.com`. No live site exists yet, so nothing visual carries over.
- **Existing assets:** [docs/Images/byo-package-icon.png](docs/Images/byo-package-icon.png), the "BYO CLI" logo (cyan and white on black, set by the user on 2026-12-17), is the only committed brand mark. It replaced the navy and green `byo-logo.png` and `byo-icon.png`. The site uses a copy of it as the favicon, the nav bar logo and the social preview image; it is the NuGet icon of all three projects and, as `icon.png` in each plugin repository, of every plugin package.
- **Voice, as written today:** direct, second-person, benefit-first, and short. "Your tools. Your workflows. Your CLI." "Never lose a command again." "Secrets stay local." Developer-to-developer, not marketing-to-buyer. The visual direction and the landing page scope are pinned below.
- **Visual direction, pinned by the user on 2026-10-06:** the category standard executed at Apple grade. The apple.com product page sets the bar, with Raycast, Warp, Linear and Vercel as supporting references: light ground, large sentence-case headlines, one accent (the brand navy), pill buttons, bento tiles and a window-shaped frame standing for the CLI. This replaced an earlier pegboard metaphor world, which the user rejected. **Amended by the user on 2026-12-17:** the site is always dark (no light mode and no switch by system setting), and the accent is the new logo's cyan `#00dad0` in place of the navy; the rest of the direction (sentence-case headlines, pill buttons, bento tiles, the window-shaped frame) stands. The reference sites are the user's own bar for quality and stay in this file only: DESIGN.md, the stylesheet comments and the site copy never name Apple or any other company's website (user ruling, 2026-10-06).
- **Landing page scope, set by the user on 2026-10-06:** marketing only. No commands, code, transcripts or file lists on the landing page; every section points to the documentation page that holds the detail. The install one-liner stays as the call to action. One exception, added by the user the same day: the hero frame is a typeable demo of the interactive shell, which prints only what the CLI itself prints. Technical detail belongs in the docs.

## Evidence on Hand

**Real and citable**

- Live GitHub repository activity at `github.com/byocli/byo` — stars, issues, and discussions. The README already surfaces these as shields. Counts must be read live or linked, never hardcoded as a claim.
- The repository itself: MIT license, CI/publish/release workflows, 15 shipped SDK integrations, plugin submodules for Jira, Confluence, Google Calendar, MS Teams, SoftwareWorker, and a tester plugin.
- The documentation in [docs/](docs/), including a complete [getting-started walkthrough](docs/getting-started.md) against the public data.gov.au CKAN API — a real, runnable example, not an invented one.

**Absent — must not be fabricated**

- No testimonials, quotes, named users, or customer logos.
- No usage metrics, download counts, install counts, or time-saved figures.
- No case studies, press coverage, awards, or endorsements.
- No pricing, licensing tiers, enterprise plans, SLAs, or support commitments.
- No team, headcount, or funding story.
- No security certification or audit claim. "Encrypted at rest, stored locally" is accurate; anything stronger is not.

Published-plugin availability on NuGet.org was not confirmed by the user. Verify the packages are live before presenting them as installable proof.

## Product Principles

1. **The terminal is the destination, not the site.** Every page earns its keep by shortening the path to an installed binary and a first saved command. A visitor who reads and does not install was not served.
2. **Local-first is the headline, not the footnote.** No account, no sync, no backend is the product's position. State it early and plainly rather than burying it under feature lists.
3. **Show the real command.** This product's proof is its own syntax. Concrete, copyable, runnable commands outrank abstract benefit copy — and the examples must be ones that actually work.
4. **Honest about v0.** Pre-1.0, under-tested on Linux and macOS, actively asking for testers. Confidence in the idea, candour about the maturity. Overstating it would be the fastest way to lose this audience.
5. **Marketing and docs are one continuous surface.** The visitor crosses from "why" to "how" without a seam, a second design language, or a re-orientation.

## Accessibility & Inclusion

No product-specific accessibility requirement or standard was established by the user. Standard web accessibility practice applies to the site; record a binding standard here if one is later chosen.
