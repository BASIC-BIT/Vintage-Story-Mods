# ModDB Updater

Manage mods on a dedicated Vintage Story server from the pause menu. This preview targets Vintage Story 1.22.7 on stock Linux servers. Your host handles restarts. You can use the whole interface without chat commands, a custom launcher or a hosting panel integration.

## Open Server Mods

Install the preview ZIP on the server and on the admin clients testing the dialog. Ordinary players can join without the preview. The server checks the existing `controlserver` privilege for access and again before changing files.

Join the server and choose **Server Mods** from the pause menu or press **Ctrl+Shift+U**. You can rebind the shortcut in Controls. **How it works** opens a short guide, and Back returns you to what you were doing. If a trial needs attention after you rejoin, the window opens on that trial.

## Try an update

1. In **Installed**, choose **Check all** to compare eligible ZIPs with stable ModDB releases. Select a mod to see the result. Use **Review** for the suggested release or **All versions** to compare specific releases and see why some are unavailable. For 30 seconds the server reuses recent results. If a check fails, older results appear as stale. Select **Retry check** to retry that mod immediately.
2. Read the release notes and choose **Download and verify**. The server checks the exact ZIP and dependencies outside the mod folders. **Keep playing** closes the window while the server works. Reopen **Server Mods** to see the result.
3. In **Trial**, use **Copy steps** to save the recovery paths where you can reach them if startup fails. Keep a restorable backup of the world, configs and mod data. Verification checks the archive and its dependencies. It leaves the active files alone. Only run mods from authors you trust.
4. Choose **Load on next restart** and confirm to put the new ZIP alongside the original immediately. Any restart can now load the trial. You can **Withdraw trial** before restarting. If you have only downloaded the ZIP, use **Discard ZIP** instead.
5. Restart from the host, rejoin and try the changed features. For a single update, the server can warn that both ZIPs share a mod ID. Check that **Trial** confirms the exact new ZIP loaded. Choose **Keep changes** to archive the original or **Roll back** and restart to restore it. The in-game rollback option lasts until you prepare another trial. A rollback restores mod files only.

## Find mods and versions

- **Installed** shows the server inventory. Type a name or mod ID to narrow it. The updates filter shows confirmed updates only. To skip a mod during checks and trials, add its ID to `PinnedMods` in `ModConfig/moddbupdater.json`, for example `{"PinnedMods":["examplemod"]}`.
- **Browse ModDB** searches the public catalog. Filter by game version and tag, then select a result. Loading an image or opening a ModDB page is optional. Client-only listings remain readable. A server install needs a compatible stable release and satisfied dependencies.
- **All versions** keeps older releases, prereleases and releases for other game patches visible when ModDB returns them. A trial requires a stable ZIP tagged for this exact game patch. An older compatible release requires an explicit downgrade through a plan.

Use **Ctrl+F** to focus a visible search field. Use **Up** and **Down** to move through a list, **Enter** to select, **Right** to open the selection or reach its actions, and **Tab** to leave the list. **Esc** goes back one screen, clears an Installed filter or closes the window.

## Plan several changes

Choose **Add to plan** on each release. Your draft can hold one release per mod, up to 12 mods. It stays on this client until you leave the server. Select an entry to review or change its version. You can undo a removal before the next edit.

**Download and verify plan** checks the proposed set, including dependencies of unchanged mods. Add missing dependencies explicitly and retry. After verification, review the changes in **Trial**. If someone edits Mods before activation, discard the prepared plan and verify it again.

**Load on next restart** swaps the whole Mods directory for the verified set. The updater retains the original directory. Withdrawing before restart or rolling back later moves the entire trial directory aside, including any later additions or edits. Withdrawal takes effect immediately. Rollback needs another restart. Look in the displaced directory for changes you want to recover. Discarding an unactivated plan reclaims the prepared copy when its files still match.

## Optional console

`/servermods` prints the console syntax. Use `/servermods check <modid>` to refresh one mod, `/servermods versions <modid>` to find a release ID, and `/servermods review <modid> <release>` to review the exact release. Status prints the trial ID for later commands.

## Recover without a running server

Keep a restorable backup of the world, configs and mod data before a trial. If the server fails to start, stop restart attempts. For a batch or downgrade trial, follow the copied recovery map. It gives the active and preserved directories and the three moves to restore the original set with the server stopped. For a single ZIP trial, look up `CandidatePath` and `OriginalPath` in `ModConfig/moddbupdater/pending.json`. Move the candidate out of every mod search folder. If the original has already been archived, move `<trial ID without hyphens>/original.zip` from the updater state directory back to `OriginalPath`. Restore the world backup if the trial has changed persistent data. Start the server normally. If startup succeeds and the original ZIP is restored but the game still cannot load the mod, fix the reported issue or use **Close recovery** to close the trial after the updater verifies the restored files. If a file-operation conflict prevents the UI from resolving the trial, first resolve the conflicting files and verify the intended active ZIP and preserved copies. With the server stopped, retain a copy of `pending.json` outside the updater state directory before moving it out of that directory.

### Manage retained files

**Keep changes** on a plan retains a full copy of the previous Mods folder. The Trial screen shows its path. A later trial takes over the in-game rollback option, but the older folder stays on disk. Three kept plans can retain three full folders. Check available space before preparing the next plan.

Look under `ModConfig/moddbupdater/set-<trial ID without hyphens>/replacement` for each retained folder. The record for a superseded plan is in that trial’s `history.json` once a later plan replaces it. Compare the IDs in `pending-set.json` and `pending.json` first. Keep the folders for current trials and any rollback or recovery you still need. With the server stopped, archive unneeded older copies off the server after checking them for later edits. Individual ZIP trials can also leave archives in their own trial folders.

## Host requirements

Loading a trial requires atomic no-overwrite moves on the same filesystem. Hosts that cannot make that move can still verify downloads outside the mod folders. Archive checks verify structure, internal checksums, expected metadata, and file identity. On Linux, package ZIPs with forward-slash entry paths. Keep unrelated or unreadable archives outside the mod search folders so the updater can check for duplicates. Downloads have a ten-minute transfer limit. ModDB does not supply a publisher signature. Batches and downgrades require a single writable data Mods directory and Linux support for atomic directory exchange on the same mount. Self-updates and unattended activation are outside this preview.

## Build

Set `VINTAGE_STORY` to the game directory and run `pwsh -File mods-dll/moddbupdater/package.ps1`. For the ModDB release artifact, use `-RequireClient` after arranging ModDB client acquisition. Run the focused tests with `dotnet test mods-dll/moddbupdater.Tests/moddbupdater.Tests.csproj`.
