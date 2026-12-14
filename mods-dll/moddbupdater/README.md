# ModDB Updater

Manage mods on a dedicated Vintage Story server from the pause menu. This preview targets Vintage Story 1.22.7 on stock Linux servers. Your host handles restarts. You can use the whole interface without chat commands, a custom launcher or a hosting panel integration.

## Open Server Mods

Install the preview ZIP on the server and on each operator’s client. Ordinary players can join without the preview. The server checks the existing `controlserver` privilege for access and again before changing files.

Join the server and choose **Server Mods** from the pause menu or press **Ctrl+Shift+U**. You can rebind the shortcut in Controls. Open **?** at the top right for the update walkthrough, including restart and recovery steps. **Back** returns to the same view. If you have a pending update when you rejoin, **Server Mods** opens on **Update status**. Smaller windows shorten the tab to **Status**.

## Update a mod

1. In **Installed**, choose **Check all**, then select a mod. **Review** opens the suggested update. **All versions** lets you compare releases. The server reuses recent results for 30 seconds. If a check fails, the old result is marked stale. **Retry check** refreshes that mod immediately.
2. Read the notes and choose **Download and verify**. The server checks the ZIP and dependencies outside the active Mods folder. **Keep playing** closes the window while the download continues. Reopen **Server Mods** to see the result.
3. In **Update status**, use **Copy steps** to save the recovery paths somewhere you can reach if startup fails. Keep a backup of your world, configs and mod data. Only load mods from authors you trust.
4. Choose **Load on next restart** and confirm. For a single update downloaded from a release page, this puts the new ZIP alongside the original immediately. Any restart can now load the new version. Restart through your host when you’re ready.
5. Rejoin and open **Server Mods**. A duplicate ID warning is expected while both versions are in Mods. Check which version loaded and whether it works. **Keep changes** archives the old ZIP. You can still roll back until another download is verified.

### What if I change my mind?

| When | What to choose | What happens |
| --- | --- | --- |
| Before downloading | **Deselect** | Removes a version from your choices. Server files stay in place. |
| After verification | **Discard ZIP** or **Discard** | Removes the unused download. The current mods stay active. |
| After confirming, before restart | **Undo changes** | Puts the previous files back immediately. No restart is needed. |
| After restart | **Roll back** | Restores the previous files. Restart again to load them. Restore world data from a separate backup if needed. |

## Find mods and versions

- **Installed** shows the server inventory. Type a name or mod ID to narrow it. The updates filter shows confirmed updates only. To exclude a mod from update checks and changes, add its ID to `PinnedMods` in `ModConfig/moddbupdater.json`, for example `{"PinnedMods":["examplemod"]}`.
- **Browse ModDB** searches the public catalog. With the default sort, exact mod IDs and names come first among the results ModDB returns. Filter by game version and tag, then select a result. Loading an image or opening a ModDB page is optional. Client-only listings remain readable. A server install needs a compatible stable release and satisfied dependencies.
- **All versions** keeps older releases, prereleases and releases for other game patches visible when ModDB returns them. The server can load only a stable ZIP tagged for this exact game patch. For a downgrade, choose **Download and verify** and confirm the older version. An older release may not read data saved by the newer version. Downgrades use the whole-folder swap described below, even for one mod.

Use **Ctrl+F** to focus a visible search field. Use **Up** and **Down** to move through a list, **Enter** to select, **Right** to open the selection or reach its actions, and **Tab** to leave the list. **Esc** goes back one screen, clears an Installed filter or closes the window.

## Change several mods together

1. Choose **Select version** on a release. Pick one version per mod, up to 12 mods. You can mix updates, new installs and downgrades. The version appears beside the mod in the list. Selecting a version doesn’t download anything.
2. Choose **Review changes** or open **Changes**. **View version** opens the release again. To switch versions, open **All versions** and choose another. **Deselect** removes a choice from the list, and **Undo** brings it back until your next edit. You can close the window and return to this list until you leave the server.
3. Choose **Download and verify**. The server checks the ZIPs together, including dependencies of unchanged mods. If a dependency is missing, search **Browse ModDB** for its ID and select a compatible version. After verification, **Update status** shows the downloads. A restart still uses the existing files.
4. Choose **Load on next restart** and confirm when you’re ready to swap the entire Mods folder. The updater keeps the original folder for rollback. If someone edits Mods before this step, discard the download and verify the changes again.

Verifying from **Changes** or downgrading even one mod uses a copy of the entire Mods folder. Check available space first. **Discard** removes the unused copy if its files still match. **Undo changes** before restart or **Roll back** afterward moves the entire replacement folder aside, including any later additions or edits. Look in that folder for changes you want to recover.

## Optional console

`/servermods` lists commands. You can also complete every step from the pause menu.

| Task | Command |
| --- | --- |
| Check one mod | `/servermods check <modid>` |
| Find a release ID | `/servermods versions <modid>` |
| Read the notes | `/servermods review <modid> <release>` |
| Download and verify an update | `/servermods download <modid> <release>` |
| Download and verify a new mod | `/servermods install <modid> <release>` |
| Verify several versions together | `/servermods download <modid@release,...>` |
| See the change ID and available actions | `/servermods status` |
| Put files in place for the next restart | `/servermods load-on-restart <change ID>` |
| Undo before restart | `/servermods undo <change ID>` |
| Keep the loaded versions | `/servermods keep <change ID>` |
| Restore previous files after restart | `/servermods rollback <change ID>` |

For an older version use `/servermods download -<modid>@<release>`. The minus sign explicitly selects a downgrade. Save the recovery instructions before loading the files. The host handles restarts.

## Recover without a running server

Stop the server and pause automatic restarts. Follow the steps you copied from **Update status**. Never overwrite a file or a folder during recovery.

- **Folder swap**. Use the active and retained paths from the copied instructions. With the server stopped, follow the three moves in order to restore the previous Mods folder. If you can’t identify both folders, stop and compare them to the record in `ModConfig/moddbupdater/pending-set.json`.
- **Single ZIP**. Read `CandidatePath` and `OriginalPath` in `ModConfig/moddbupdater/pending.json`. Move the new ZIP out of all mod search folders. If the previous ZIP was archived, move `<change ID without hyphens>/original.zip` from the updater’s folder back to `OriginalPath`. A new install has no previous ZIP.

Restore your world backup separately if the mods changed saved data. Start the server normally. If startup succeeds but the restored mod cannot load, check the log. You can **Close recovery** after the updater verifies the restored files. If conflicting files prevent recovery, resolve the conflict and verify the active ZIP and preserved copies first. With the server stopped, keep a copy of `pending.json` outside the updater’s folder before moving the original record out of that folder.

### Manage retained files

After a folder swap, **Keep changes** retains a full copy of the previous Mods folder. **Update status** shows its path. A later update replaces the in-game rollback option. The older folder stays on disk, so three swaps can leave three full folders.

Look under `ModConfig/moddbupdater/set-<change ID without hyphens>/replacement` for each retained folder. When a new record replaces an older one, the older record moves to `history.json` in its own folder. Compare the IDs in `pending-set.json` and `pending.json` first. Keep the folders for pending changes and any rollback or recovery you still need. With the server stopped, archive unneeded older copies off the server after checking them for later edits. Single ZIP updates can also leave archives in their own folders.

## Host requirements

Loading verified files requires atomic no-overwrite moves on the same filesystem. Hosts that cannot make that move can still verify downloads outside the mod folders. Archive checks verify structure, internal checksums, expected metadata, and file identity. On Linux, package ZIPs with forward-slash entry paths. Keep unrelated or unreadable archives outside the mod search folders so the updater can check for duplicates. Downloads have a ten-minute transfer limit. ModDB does not supply a publisher signature. Batches and downgrades require a single writable data Mods directory and Linux support for atomic directory exchange on the same mount. Self-updates and unattended activation are outside this preview.

## Build

Set `VINTAGE_STORY` to the game directory and run `pwsh -File mods-dll/moddbupdater/package.ps1`. For the ModDB release artifact, use `-RequireClient` after arranging ModDB client acquisition. Run the focused tests with `dotnet test mods-dll/moddbupdater.Tests/moddbupdater.Tests.csproj`.
