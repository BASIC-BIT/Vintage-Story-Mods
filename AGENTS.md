# AGENTS.md

This file provides guidance to coding agents when working with code in this repository.

## Autonomy and Preference Resolution

- Respect the autonomy level explicitly requested by the current user in the active conversation.
- Read `AGENTS.local.md` at the start of every session, if present.
- If autonomy is not specified for a category of action, ask once, then save that preference in `AGENTS.local.md`.
- Preference precedence is: current conversation instructions > `AGENTS.local.md` > `AGENTS.md`.
- `AGENTS.local.md` is intended for local/personal preferences and should not be committed.
- Keep `AGENTS.local.md` focused on operator-specific defaults (autonomy levels, approval gates, workflow preferences), not repository-wide policy.
- If `AGENTS.local.md` does not exist, create it only when a persistent local preference needs to be recorded.
- Record preferences by action category (for example: local repo work, contributor-facing GitHub actions, merges, manual QA, destructive operations).
- Do not include secrets in `AGENTS.local.md`; treat it as local instructions, not secure storage.
- Update `AGENTS.local.md` when the owner clarifies a lasting preference so it applies to future sessions.

## Sensitive and Contributor-Facing Actions

- Default to high autonomy for local repo work (investigation, code edits, builds, tests, and drafting plans).
- Require explicit owner approval in the current conversation before any contributor-facing GitHub action (reviews, approvals, merges, comments, replies, labels, assignments, or similar actions).
- Require explicit owner approval before merge operations.
- Require explicit owner approval before starting manual QA, and before marking manual QA complete.
- For contributor PRs, complete code review and local validation first, then present a QA plan and findings before requesting merge approval.
- For AI/bot review recycle loops on PRs, before pushing follow-up recycle commits: react to each addressed review comment, post a concise reply describing the fix, and resolve the corresponding review thread.
- Claude reviews retrieve BASIC's canonical OAuth credential from AWS Secrets Manager through a repository-scoped GitHub OIDC role. Do not create or rotate a repository copy of `CLAUDE_CODE_OAUTH_TOKEN`.

## Public Release-Note Style

- Public-facing Vintage Story release-note copy must never use em dashes (`—`). Use commas, colons, parentheses, semicolons, or sentence breaks instead. This requirement applies only to public release-note copy; it does not apply to code, other project documentation, or unrelated human communication.

## Agent Toolbox

If the toolbox repo is present next to this repo, also read:
- ../basics-agentic-dogfooding/AGENTS.md
- ../basics-agentic-dogfooding/docs/agentic/README.md
- ../basics-agentic-dogfooding/docs/opencode/README.md
- ../basics-agentic-dogfooding/docs/opencode/toolbox.md

## Repository Skills

OpenCode skills under `.opencode/skills/` are first-class workflow assets for this repository. Codex wrappers under `.codex/skills/` are thin compatibility shims that point back to those source skills. When a task matches a skill, follow the source skill and update it in the same PR as workflow changes. After changing `.opencode/skills/`, `.codex/skills/`, or `docs/agentic/codex.md`, run `.\scripts\check-agent-tooling.ps1`.

## DimensionLib Product Direction

For DimensionLib or Pocket Dimensions work, read `mods-dll/dimensionlib/docs/PRODUCT_DIRECTION.md` before adding gameplay-facing features or new public surfaces. Keep DimensionLib focused on simple, understandable, consumable mechanics; question every new API, command, generator hook, visual capability, or transfer capability against the documented surface-design gates. Put Waystones, portals, lore, recipes, models, chooser UIs, and server-facing product flows in Pocket Dimensions or a future utility layer until repeated consumers justify promotion.

## Context Management

- Keep `AGENTS.md` durable: repository policy, stable workflows, architecture, build/test commands, and long-lived safety rules.
- Do not put transient release state, current bug reports, session summaries, or active handoff notes in `AGENTS.md`.
- For current work handoff, use a dated kickoff packet under `docs/agent-context/` with objective, scope, issue links, constraints, likely code areas, verification steps, and a retirement condition.
- `AGENTS.local.md` remains for local operator preferences and machine-specific paths; do not use it for shared project state.

## Build Commands

### Local Development Build
```powershell
# Build and package main mod (thebasics) - ALWAYS USE THIS FOR TESTING
.\mods-dll\thebasics\scripts\build-and-package.ps1

# Full solution build (rarely needed)
dotnet restore Vintage-Story-Mods.sln
dotnet build Vintage-Story-Mods.sln --configuration Release

# Package only (after build)
Push-Location mods-dll\thebasics
.\scripts\package.ps1
Pop-Location
```

### Environment Setup
The `VINTAGE_STORY` environment variable must point to your Vintage Story installation directory containing the game DLLs.

### Build Output
All builds output to standard MSBuild locations:
- `mods-dll/thebasics/bin/Release/net10.0/thebasics.dll`
- Packaged mods: `mods-dll/thebasics/thebasics_VERSION.zip`

## High-Level Architecture

### Repository Structure
This repository contains multiple Vintage Story mods organized into two categories:

1. **Simple Mods** (`mods/` directory) - Asset-only or minimal code mods:
   - `autorun` - Auto-execution functionality
   - `DummyTranslocator` - Teleportation system
   - `forensicstory` - Logging/forensics features
   - `makersmark` - Item marking/labeling
   - `thaumstory` - Magic/wand system

2. **Complex Mods** (`mods-dll/` directory) - DLL-based mods with extensive features:
   - `litchimneys` - Chimney automation
   - `thebasics` - Main comprehensive mod (see below)

### The BASICs Mod Architecture

The main mod (`thebasics`) is a comprehensive roleplay and server management mod with these key systems:

1. **Chat System** (`src/ModSystems/Chat/`)
   - Proximity-based chat with configurable ranges
   - Chat UI enhancements with custom rendering
   - Role-play features (OOC, shouting, whispering)
   - Integration with player statistics

2. **Player Statistics** (`src/ModSystems/PlayerStats/`)
   - Tracks player activity, deaths, messages
   - Persistent storage system
   - Admin commands for viewing stats

3. **TPA System** (`src/ModSystems/TPA/`)
   - Teleport request functionality
   - Uses configurable request privilege and optional temporal gear requirement
   - Uses safe network communication utilities

4. **Save Notifications** (`src/ModSystems/SaveListener/`)
   - Notifies players when world is saving
   - Helps prevent data loss from disconnections

5. **Utilities** (`src/Utilities/`)
   - Network utilities for safe client-server communication
   - Extension methods for server/client APIs
   - Helper classes for common operations

### Networking Architecture

The mod uses Vintage Story's network channel system with custom safety wrappers:
- `SafeClientNetworkChannel` handles connection timing issues
- Automatic retry mechanism for failed packet sends
- Queue system for packets sent before connection established

### Dependency Management

The project uses a separate private repository (`vs-build-dependencies`) to manage Vintage Story DLLs:
- Core DLLs: VintagestoryAPI.dll, VintagestoryLib.dll
- Mod DLLs: VSSurvivalMod.dll, VSEssentials.dll, VSCreativeMod.dll
- Library DLLs: 0Harmony.dll, protobuf-net.dll, cairo-sharp.dll

## Key Development Patterns

### Mod System Structure
All mod systems follow this pattern:
```csharp
public class MyModSystem : ModSystem
{
    public override void Start(ICoreAPI api) { }
    public override void StartServerSide(ICoreServerAPI api) { }
    public override void StartClientSide(ICoreClientAPI api) { }
}
```

### Network Communication
Always use `SafeClientNetworkChannel` for client-to-server communication:
```csharp
_safeChannel = new SafeClientNetworkChannel(_channel, api, config);
_safeChannel.SendPacketSafely(new MyMessage());
```

### Configuration
Mods use JSON configuration files stored in the game's ModConfig directory.

## Testing

No automated test framework is currently configured. Testing is done manually in-game.

### Test Server Operations

This repo is frequently validated against a disposable/test Vintage Story server hosted on Pterodactyl.
If you have just built + uploaded a new mod zip to that test server, it is acceptable to restart it to load the new version.

- Test server (Pterodactyl): `8982de16`
- Typical action after upload: restart the server to apply the new zip

#### Server File Paths (inside the Pterodactyl container)

| Path | Purpose |
|------|---------|
| `/data/Mods/` | Mod zip files (e.g. `thebasics_5_3_0.zip`) |
| `/data/ModConfig/the_basics.json` | Runtime config for the thebasics mod |
| `/data/Logs/server-main.log` | Boot/load log — mod loading, warnings, startup errors |
| `/data/Logs/server-debug.log` | Runtime debug log — detailed mod activity |
| `/data/Logs/server-chat.log` | Chat messages |
| `/data/Logs/server-audit.log` | Admin actions |

#### Build → Deploy → Verify Loop

```powershell
# 1. Build + package + SFTP upload (all-in-one)
.\mods-dll\thebasics\scripts\build-and-package.ps1

# 2. Restart the test server (via Pterodactyl API)
#    Use ptero tools if loaded, or curl:
curl -s -X POST `
  -H "Authorization: Bearer $env:PTERO_TOKEN" `
  -H "Content-Type: application/json" `
  "https://pt.basicbit.net/api/client/servers/8982de16/power" `
  -d '{"signal":"restart"}'

# 3. Wait ~25s for server to come back up, then fetch logs
powershell -NoProfile -ExecutionPolicy Bypass -File mods-dll/thebasics/scripts/fetch-logs.ps1 -LogType all

# 4. Verify clean boot (see "What to look for in logs" below)
```

#### Pterodactyl API Patterns (direct curl)

Credentials come from `.env` in repo root (`PTERO_BASE_URL`, `PTERO_TOKEN`, `PTERO_SERVER_ID`).
All endpoints use the Client API (`ptlc_...` token) under `/api/client/servers/{id}/...`.
If the current shell has `PTERO_TOKEN` set to an application token (`ptla_...`), reload `PTERO_TOKEN` from repo-root `.env`; `PTERO_TOKEN_APPLICATION` is not valid for Client API power/file endpoints.
Do not commit or print credential values. If the active checkout/worktree is missing `.env`, check `AGENTS.local.md` in the primary local checkout for machine-specific credential source paths, then load the needed variables into the current process only.

```
# List files in a directory
GET /files/list?directory=/data/Mods

# Read a file's contents
GET /files/contents?file=/data/ModConfig/the_basics.json

# Delete files
POST /files/delete  body: {"root":"/data/Mods","files":["old_mod.zip"]}

# Write/overwrite a file (raw body = file content)
POST /files/write?file=/data/ModConfig/the_basics.json

# Power actions (start/stop/restart/kill)
POST /power  body: {"signal":"restart"}

# Server resource usage / current state
GET /resources  → .attributes.current_state ("running"/"stopped"/etc.)
```

**PowerShell gotcha**: When calling curl/Invoke-RestMethod inline from bash on Windows, PowerShell dollar signs (`$`) get eaten by the shell. Write a `.ps1` script file and execute it instead of using inline PowerShell one-liners with variables.

**Client profile gotcha**: Test profiles load local mods from `D:\Games\VSProfiles\Profile2\Mods` and `D:\Games\VSProfiles\Profile3\Mods`. After packaging, verify those `thebasics_*.zip` files have the same hash as the freshly built zip; stale same-version zips make client-side QA appear to fail even when the server has the new build.

**Server mod auto-download gotcha**: For public side-both mods that are listed on ModDB, Vintage Story clients can download the server-provided mods during connection. Do not manually side-load those ModDB-listed dependencies into local test profiles unless testing unpublished/local zips or debugging the auto-download path itself.

#### What to Look for in Server Logs

After a restart, check `server-main.log` for:

1. **Mod loaded correctly**: Look for `Mod 'thebasics_X_Y_Z.zip' (thebasics):` followed by all expected mod systems, including:
   - `thebasics.ModSystems.TPA.TpaSystem`
   - `thebasics.ModSystems.HomeSpawn.HomeSpawnSystem`
   - `thebasics.ModSystems.SleepNotifier.SleepNotifierSystem`
   - `thebasics.ModSystems.SaveNotifications.SaveNotificationsSystem`
   - `thebasics.ModSystems.Repair.RepairModSystem`
   - `thebasics.ModSystems.ProximityChat.RPProximityChatSystem`
   - `thebasics.ModSystems.PlayerStats.PlayerStatSystem`

2. **No duplicate mod warning**: Search for `Multiple mods share the mod ID`. If present, an old zip is still in `/data/Mods/` and needs to be deleted.

3. **No exceptions on startup**: Search for `Exception`, `Error`, `WARNING` (excluding vanilla noise like `ErrorReporter`, worldgen, JSON asset warnings).

4. **Config loaded**: If the mod logs config values on boot, verify key settings match expectations.

#### Key Config Toggles for Testing

These are the most commonly toggled settings in `/data/ModConfig/the_basics.json`:

| Key | Default | Purpose |
|-----|---------|---------|
| `OverheadChatBubbleMode` | `RpText` | Overhead bubble mode: `RpText`, `Vanilla`, or `Off` |
| `EnableTypingIndicator` | `true` | Show typing indicator above players' heads |
| `SendServerSaveAnnouncement` | `true` | Announce "save started" to players |
| `SendServerSaveFinishedAnnouncement` | `true` | Announce "save finished" to players |
| `ServerSaveAnnouncementAsNotification` | `true` | Use notification popup instead of chat line |
| `EnableGlobalOOC` | `true` | Allow `(( ... ))` global OOC chat |
| `EnableLanguageSystem` | `true` | Enable language commands and formatting |
| `EnableChatter` | `true` | Play seraph voice chatter for speech messages |
| `DebugMode` | `false` | Enable `[THEBASICS][perf]` and diagnostic logging |
| `TypingIndicatorDisplayMode` | `2` (Both) | 0=Icon only, 1=Text only, 2=Both icon + text |
| `TpaRequestPrivilege` | `chat` | Privilege required to initiate `/tpa` and `/tpahere` |

#### Launching Test Game Clients

Two VS profiles are set up for multi-client testing:

```powershell
# Profile 2 — auto-connects to test server on launch
Start-Process 'D:\Games\Vintagestory\Vintagestory.exe' `
  -ArgumentList '--dataPath "D:\Games\VSProfiles\Profile2" --fullscreen off -c 15.235.75.126:30000' `
  -WorkingDirectory 'D:\Games\Vintagestory'

# Profile 3 — launches to main menu (connect manually)
Start-Process 'D:\Games\Vintagestory\Vintagestory.exe' `
  -ArgumentList '--dataPath "D:\Games\VSProfiles\Profile3" --fullscreen off' `
  -WorkingDirectory 'D:\Games\Vintagestory'
```

Desktop shortcuts also exist at:
- `D:\Games\VSProfiles\Vintagestory Testing Profile 2.lnk`
- `D:\Games\VSProfiles\Vintagestory Testing Profile 3.lnk`

**After every server restart**, close existing game windows and relaunch both profiles:

```powershell
# Kill existing VS instances, then launch both profiles
Get-Process Vintagestory -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Process 'D:\Games\Vintagestory\Vintagestory.exe' `
  -ArgumentList '--dataPath "D:\Games\VSProfiles\Profile2" --fullscreen off -c 15.235.75.126:30000' `
  -WorkingDirectory 'D:\Games\Vintagestory'
Start-Process 'D:\Games\Vintagestory\Vintagestory.exe' `
  -ArgumentList '--dataPath "D:\Games\VSProfiles\Profile3" --fullscreen off' `
  -WorkingDirectory 'D:\Games\Vintagestory'
```

## Linting/Type Checking

The project uses standard C# compilation for type checking. No additional linting tools are configured.
Run `dotnet build` to check for compilation errors.

## Pre-Release QA

Manual QA is required before merging PRs that touch client-side rendering, config behavior, Harmony patches, or client-server interactions. The full workflow is defined in `.opencode/skills/human-qa/SKILL.md`. Core principles:

- **Risk-based triggering.** Consider what's robot-testable vs. human-testable, and effort vs. risk. Things that are hard to verify are usually easy to break.
- **Cards, not vibes.** Every test is a numbered card with concrete steps, expected outcomes, and failure modes. No "does it look right?" — instead "type `hello`, observe a white-text bubble above Player2 that fades in ~4s."
- **Strict verification.** Never check off a PR checklist item without the human explicitly describing what they observed. Push back on vague answers.
- **Config-first batching.** Group cards by server config state to minimize restarts. Within a batch, group by feature area to minimize context-switching.
- **Smart failure recovery.** After fixing a failed card, roll the re-test into the next batch when configs don't conflict, rather than adding an extra restart cycle.
- **Discovery triage.** Pause after each batch to file GitHub issues for out-of-scope findings. Don't lose QA insights; don't let them block the PR either.

For contributor PRs specifically:

- Perform local code review and local validation (build/tests/log checks) before recommending merge.
- If manual QA is required, present a concrete QA plan and obtain explicit owner approval before starting it.
- Do not mark manual QA complete until the owner explicitly approves completion in the current conversation.



## Development Guidance

- **Configuration Management**
  - This mod is live - ProtoMember attributes for existing config values should not be changed where possible - new config values should receive the next available sequentially increasing number.
- **Map Player Visibility**
  - Vintage Story's `mapShowGroupPlayers` is unsafe as a default for The BASICs map-visibility controls because the proximity chat channel is a player group; enabling same-group map visibility can make all proximity-chat members visible regardless of distance.

## Code quality ratchet

[The PR check](.github/workflows/code-quality.yml) compares authored JavaScript and TypeScript,
including tests, with the merge base. [Repository policy](quality-ratchet.json) sets the file
limit at 1,000 lines, both complexity limits at 15 and duplication at 8 lines and 50 tokens.

Follow the [refactor guide](https://github.com/BASIC-BIT/quality-ratchet/blob/394db0993b260c864603507c87fad991512d2d63/.agents/skills/quality-refactor/SKILL.md)
when a check flags a change. For a file at 1,000 lines or more, split by responsibility and
keep each resulting file below 800 lines. Preserve case names and assertions when sharing
fixtures. Use the [pinned CLI](https://github.com/BASIC-BIT/quality-ratchet/blob/394db0993b260c864603507c87fad991512d2d63/docs/local-use.md)
to run `report-refactors` on committed code or `check` on a local change.

For C#, CI runs Lizard on the mod sources. When it flags a function for cyclomatic complexity,
length or parameter count, refactor the function. Add an entry to [whitelizard.txt](whitelizard.txt)
only when a refactor is genuinely not possible, state the reason in the entry, and get the
owner's agreement first.
