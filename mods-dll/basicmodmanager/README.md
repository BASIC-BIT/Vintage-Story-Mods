# BASIC Mod Manager

BASIC Mod Manager lets you browse ModDB and install, update, remove, disable and enable mods from inside Vintage Story 1.22.7, for your own game or a dedicated server. You decide which files change and when to restart, and you can undo or roll back each change. No launcher, hosting plugin or chat command is required. This preview supports Windows and Linux.

**Used the ModDB Updater preview?** BASIC Mod Manager is the same tool under a new name. It can’t read the old preview’s records, which stay under `ModConfig/moddbupdater` and `ModConfig/moddbupdater-client`. First finish or undo any open change with the old preview. If you pinned private mods, copy `PinnedMods` from `ModConfig/moddbupdater.json` or `ModConfig/moddbupdater-client.json` into `ModConfig/basicmodmanager.json` or `ModConfig/basicmodmanager-client.json` before you open a mod list, or those mods will be looked up on ModDB. Then remove any ModDB Updater ZIP (`moddbupdater-*.zip`) from the Mods folder on your computer and on the server before installing this one. BASIC Mod Manager won’t remove or change the old preview for you.

## Which mods do you want to manage?

**Using private mods?** Opening a list starts lookups of eligible mod IDs on ModDB. Before opening the list, exclude private IDs from automatic lookups and changes with `{"PinnedMods":["examplemod"]}` in `ModConfig/basicmodmanager-client.json` on your computer or `ModConfig/basicmodmanager.json` on the server.

Enter a world and press **Esc**. **BASIC Mod Manager** has its own panel beside or above the game menu. Choose a destination before selecting mods.

| Destination | Installation and access | Shortcut |
| --- | --- | --- |
| **My Mods** | Install the ZIP in your own profile’s Mods folder. Open a single-player world or join a server that permits the mod. No server installation or privilege is required. | **Ctrl+Shift+M** |
| **Server Mods** | Install the same ZIP on the dedicated server and each operator’s client. The server checks `controlserver` when granting access and again before changing files. Other players can join without the mod. | **Ctrl+Shift+U** |

Before installing on your server, review who already has `controlserver`. Everyone with that privilege will be able to install mod code on the server. Check that Mods and the recovery folder share a writable filesystem and that you can restore ZIPs while the server is stopped.

After a new permission grant, open the pause menu for a few seconds to refresh access. Players without BASIC Mod Manager may see an unregistered `basicmodmanager` channel warning in their client log when joining a server that has it. They can still play.

The shortcuts also work when the panel doesn’t fit. Rebind them in Controls. BASIC Mod Manager starts with a world, so it isn’t available from the main menu. Open **?** for the walkthrough. **Mods by BASIC** opens Browse with the contributor filter set to BASIC across game versions. **Reset** returns to the normal search.

**My Mods** manages client and universal ZIPs directly in the profile’s Mods folder. The game’s own files, extra search paths and per-server downloads are outside its scope. A disabled or inactive ZIP still appears in Installed. It can be enabled or removed, not updated. A universal mod may require a matching server version. Check the mod description before installing it. A server operator cannot use Server Mods to change a player’s local files.

If a dedicated server and your game run on the same PC with the same data folder, My Mods and Server Mods change one Mods folder while keeping separate records. Checks for duplicate IDs and unknown ZIPs catch most conflicting changes, but nothing guards the folder as a whole. Give the dedicated server its own data path, or use only one of the two windows.

## Update a mod

1. **Installed** lists the mods at your chosen destination. Select a mod to read the release date and changelog for that version. An up arrow and version mark a compatible update. Choose **Review** here or open **Updates** to compare all eligible mods. **All versions** lets you compare other releases.
2. Read the notes and choose **Download and verify**. BASIC Mod Manager checks the ZIP and dependencies outside the active Mods folder. **Keep playing** closes the window while the download continues. Reopen the same panel to see the result.
3. In **Status**, use **Copy steps** to save the recovery paths somewhere you can reach if startup fails. Keep a backup of your world, configs and mod data. Only load mods from authors you trust.
4. Choose **Load on next restart** and confirm. For an upgrade, this puts the new ZIP alongside the original immediately. Any restart can now load the new version. For My Mods, exit Vintage Story completely, start it again and enter a world. For Server Mods, restart through the host and rejoin.
5. Open the same panel. Any pending changes appear in **Status**. A duplicate ID warning is expected while both versions are in Mods. Check which version loaded and whether it works. **Keep changes** archives the old ZIP. You can still roll back until another download is verified.

### What if I change my mind?

| When | What to choose | What happens |
| --- | --- | --- |
| Before downloading | **Deselect** | Removes a version from your choices. Installed files stay in place. |
| After verification | **Discard ZIP** or **Discard** | Removes the unused download. The current mods stay active. |
| After confirming, before restart | **Undo changes** | Puts the previous files back immediately. No restart is needed. |
| After restart | **Roll back** | Restores the previous files. Restart again to load them. Restore world data from a separate backup if needed. |

## Find mods and versions

- **Installed** shows local versions before ModDB replies. Type a name or mod ID to narrow the list. In the background, your game (My Mods) or the server (Server Mods) looks up eligible mod IDs on ModDB in groups of up to four, prioritizing your selection and visible rows. Successful results are reused for five minutes. The date is the author's release date. Private or ambiguous releases may have no date or notes.
- If a lookup fails, **Retry ModDB** reloads that mod. You can still read saved notes. **Updates** excludes stale or unverified results. **Installed** and **Updates** keep separate search terms and scroll positions.
- Choose **Comments** in **Installed**, **Updates** or **Browse ModDB** to read the public discussion. **Back** or Esc returns to the same mod. The reader shows text, dates and nested replies. It marks hidden parents and keeps the text readable if reply links are unavailable. Use the page controls for older discussions.
- **Comments** loads only when you open it. ModDB sends the whole public discussion, so the first visit to a busy thread can take a moment. The reader shows up to 24 posts at a time and keeps replies together where possible. Your client keeps up to four complete discussions in memory for three minutes, subject to a shared size limit. **Refresh** gets a fresh copy. No login data is sent. The reader never posts comments, opens links from their text or loads embedded media.
- **Browse ModDB** searches titles, IDs, summaries and descriptions. With the default sort, exact IDs and titles come first. If a text search comes up empty, the browser also checks for an exact tag or author name. Use **Filters** to search by contributor or tag directly. Select **Images** to page through a gallery. The chosen destination fetches listings and releases. Your client loads artwork for visible rows and the selected listing. It keeps finished thumbnails from the previous page until you move on or close the window.
- **Filters** lets you choose the mod side, category or file type, contributor, game versions, tags and sort direction. The default game filter uses the running game’s exact patch. You can widen it to the patch family, all versions or up to eight specific patches. A listing can match any selected tag. A broader search never relaxes the download checks. You can read listings for the opposite side, external tools and entries without a verified mod ID.
- **All versions** keeps older releases, prereleases and releases for other game patches visible when ModDB returns them. Only stable ZIPs for the chosen side and exact game patch are offered. For a downgrade, choose **Download and verify** and confirm the older version. An older release may not read data saved by the newer version. When you confirm **Load on next restart**, BASIC Mod Manager archives just the newer ZIP so the game can load the older release.

Use **Ctrl+F** to focus a visible search field. Use **Up** and **Down** to move through a list, **Enter** to select, **Right** to open the selection or reach its actions, and **Tab** to leave the list. **Esc** goes back one screen, clears an Installed filter or closes the window.

## Check compatibility

Open **Compatibility** in Installed to inspect declared dependencies across active mods at this destination. As release details arrive, BASIC Mod Manager also compares public game version tags for matched releases. A ModDB notice means the author did not list this game patch. A conflict means a declared requirement is unmet. A missing tag alone cannot tell you whether a running mod works.

**Download and verify** checks the manifests in the actual ZIPs. It follows direct and indirect dependencies and checks unchanged mods that depend on a version you are replacing. Unrelated existing problems stay in the inventory report. If several mods need one library, the report shows the highest minimum version and lists the individual requirements. Use **Find** to look up the library. Select any additional versions yourself and verify the group again.

BASIC Mod Manager cannot detect undeclared incompatibilities, broken code, or changes to world data. Keep a world backup and check the result after restarting.

## Change several mods together

1. Open **Updates**. Once all lookups have finished, choose **Update all** to review all confirmed updates together. **Update shown** limits new selections to matching search results. **Update all** keeps versions you picked yourself and skips stale, pinned and blocked suggestions. You can also use **Select version** on each release, or select a mod in Installed and choose **Remove**. Pick one version or removal per mod, up to 64 mods. Choosing a version for a mod you marked for removal, or **Remove** for a mod with a chosen version, asks before replacing that choice. **Update all** never replaces a removal you picked. You can mix updates, new installs, downgrades and removals. Selecting leaves the files alone.
2. Choose **Review changes** or open **Changes**. **View version** opens the release again. To switch versions, open **All versions** and choose another. **Deselect** removes a choice from the list, and **Undo** brings it back until your next edit. You can close the window and return to this list until you leave the world.
3. Choose **Download and verify**, or **Verify changes** if the selection only removes mods. BASIC Mod Manager checks the ZIPs together. If verification fails, you can adjust your selections and verify again. After verification, **Status** shows the downloads. A restart still uses the existing files.
4. Confirm **Load on next restart** to put only the selected ZIPs in place. A normal update leaves the previous ZIP in Mods until you keep the new one. A downgrade archives the newer ZIP before restart. A removal archives its ZIP before restart too, so the mod no longer loads. A new install simply adds its ZIP.
5. Restart the game or server and return to a world. **Keep changes** becomes available once the world starts with all selected versions. **Undo changes** before a restart or **Roll back** after one restores only the selected files. Mods you added later and edits to other files stay where they are.

A removal appears in Changes as “Remove <name> <version>”. **Deselect** in Changes, or **Deselect** in place of **Remove** in Installed, drops it. A removal downloads nothing. Verification records the ZIP’s path and SHA-256 and checks that no remaining mod requires it. If one does, the report lists it under **Required by**. Select those mods for removal too, or deselect the removal. BASIC Mod Manager never adds them for you. Both windows can remove a disabled ZIP in the data Mods folder, and My Mods can also remove an inactive one. If you roll back the removal of a disabled mod, it comes back disabled. Updating a disabled mod stays blocked until you enable it.

BASIC Mod Manager checks the entire selection before moving anything. It moves one ZIP at a time, so a crash can leave a partial selection. Wait for **Ready for next restart** before restarting. It never finishes interrupted moves on its own, for a selection or a single mod. Once the world starts, it moves the new ZIPs back out of Mods and keeps the previous files. **Status** says whether another restart is needed. To try again, download and verify the changes again. If the files don’t match the record, follow the recovery instructions below.

## Disable or enable a mod

**Disable** and **Enable** use the game’s own disabled list, so the game’s Mods screen and BASIC Mod Manager always agree. They change a setting, not a file. Nothing is downloaded or moved, and the change applies as soon as you confirm. Choose the opposite action to reverse it.

Select a mod in Installed. It offers **Disable** or **Enable**, whichever applies, beside **Remove**. The confirmation names the mod and version and says when the change takes effect. After you confirm, the mod’s panel shows the new state or the reason it was refused, and Installed updates every row.

- Disable adds `modid@version` for the installed ZIP. That entry covers only that version. If you keep an update, disable the new version and later roll back, the restored version loads. Status and the rollback confirmation say so. Disable it again after the restart if you want it off.
- Enable removes every entry for that mod: the bare ID and each `modid@version`, including entries for versions no longer installed.
- My Mods saves the list in `clientsettings.json`. The change takes effect the next time you load or join a world. You don’t need to restart the game.
- Server Mods changes the running server’s list and lets the server save `serverconfig.json` itself. The change takes effect on the next server restart. If a later game version hides this list from mods, BASIC Mod Manager refuses and changes nothing. Edit `DisabledMods` in `serverconfig.json` with the server stopped.
- Until then, Installed shows the pending state. My Mods says **Disabled on next world load** or **Enabled on next world load**. Server Mods says **Disabled on next restart** or **Enabled on next restart**. A disabled mod that isn’t loaded shows as **Disabled** in both.
- Disable is refused while an enabled mod still requires the mod. The message lists those mods. Disable or remove them first. Enable is refused while one of the mod’s own dependencies is missing or disabled, and the message names it.
- Neither action works for BASIC Mod Manager itself, the built-in mods, pinned IDs, mods from another folder or a server download, or a mod in an unfinished change. Finish or undo the change in **Status** first.
- After you confirm **Load on next restart**, no mod can be disabled or enabled until you keep, undo or roll back that change and any rollback restart finishes. Its files have already moved, so the running mods no longer show what the next start will load.

If the server is too busy to apply **Disable** or **Enable** within a few seconds, it withdraws the edit and says nothing was changed. Try again. If Server Mods gets no reply at all, it says the result is unknown. Don’t repeat the request. Close and reopen Server Mods to see the mod’s current state. Repeating a change that already applied changes nothing.

In My Mods, joining a server that ships the same `modid@version` loads it for that session even when it’s disabled. A server download of a matching version can also clear its entry from the list. Check Installed after joining.

## Optional server console

`/servermods` lists commands for the dedicated server only. You can also complete every step from the pause menu.

| Task | Command |
| --- | --- |
| Check one mod | `/servermods check <modid>` |
| Find a release ID | `/servermods versions <modid>` |
| Read the notes | `/servermods review <modid> <release>` |
| Download and verify an update | `/servermods download <modid> <release>` |
| Download and verify a new mod | `/servermods install <modid> <release>` |
| Verify several versions together | `/servermods download <modid@release,...>` |
| Verify the removal of one or more mods | `/servermods remove <modid,...>` |
| Disable an installed mod | `/servermods disable <modid> <version>` |
| Enable a disabled mod | `/servermods enable <modid>` |
| See the change ID and available actions | `/servermods status` |
| Put files in place for the next restart | `/servermods load-on-restart <change ID>` |
| Undo before restart | `/servermods undo <change ID>` |
| Keep the loaded versions | `/servermods keep <change ID>` |
| Restore previous files after restart | `/servermods rollback <change ID>` |

For an older version use `/servermods download -<modid>@<release>`. The minus sign explicitly selects a downgrade. `remove` verifies like `download` and prints a change ID. Load it with `load-on-restart`, then `keep` or `rollback`, as for any selection. `disable` needs the installed version shown by `/servermods installed`, so a newer ZIP isn’t disabled by mistake. Both take effect on the next server restart. Save the recovery instructions before loading the files. The host handles restarts.

## Recover if the game or server won’t start

1. Exit the game for local recovery, or stop the server and pause automatic restarts for server recovery. Open the steps you copied from **Status**. BASIC Mod Manager records paths and SHA-256 hashes under `ModConfig/basicmodmanager-client` for My Mods or `ModConfig/basicmodmanager` for Server Mods. Direct downloads use `pending.json`. Changes, downgrades and removals use `pending-set.json`. Match the change ID to the selected releases. A change made with the old ModDB Updater preview has its record and backups under `ModConfig/moddbupdater-client` or `ModConfig/moddbupdater` instead.
2. For each selected mod, check the active and saved files against the record. Leave files with unexpected hashes alone. If both ends of a move are occupied or neither file exists, investigate before restarting. Never overwrite an existing file.
3. Restore any archived originals to their recorded `OriginalPath` first. The previous ZIP is kept at `<id>/original.zip` for a direct download or `set-<id>/original-<modid>.zip` for a selection. IDs in directory names omit hyphens. Skip any original already in place. A new install has no original. A removed mod has only an original. Restore it the same way to put the mod back.
4. Move each new ZIP still in Mods from `CandidatePath` back to the empty staging path shown in **Recovery steps** or **Host recovery**. Leave unrelated files in place.
5. Restore your world backup separately if the mods changed saved data. Start the game or server and check the log. If the files match but the restored mod fails to load, check **Status** before closing recovery.

### Manage retained files

Each update stores just the selected downloads or archived originals. Older records stay in `history.json` under their change IDs. A new verified download takes over the in-game rollback option. Keep any archives still needed for recovery.

Older previews may have left a `replacement` directory and a version 1 record. BASIC Mod Manager leaves those directories intact. If an earlier preview already activated a selection, it imports just the previous ZIPs for those mods from that directory when needed. Follow **Host recovery** for the paths specific to your change.

## File requirements

Place Mods and BASIC Mod Manager’s staging directory on the same writable filesystem. Each move must refuse to overwrite any existing file. If a ZIP is locked, close the program holding the file and check **Status**. Batches and downgrades use the chosen data folder’s Mods directory. Each mod in the inventory must have a verifiable ZIP for batch changes. Hosts without supported file moves can still browse and verify downloads.

ZIP checks cover archive structure, internal checksums and expected metadata. At download, BASIC Mod Manager records the SHA-256 of the new ZIP and of the original it replaces. It refuses to move either file if that hash changes before confirmation, keep or rollback. That hash is computed locally and isn’t compared with anything ModDB publishes. Use forward slashes for ZIP entry paths. Keep unreadable archives outside the mod search folders so duplicate checks can run. Downloads have a ten-minute transfer limit. ModDB provides no publisher signature. This preview excludes self-updates and unattended activation.

## Where the catalog comes from

BASIC Mod Manager requests 12 [ModDB website cards](https://github.com/anegostudios/vsmoddb/blob/master/list-mod.php#L4-L17) at a time. **Next** uses the website’s bookmark for that search. **Previous** reuses pages you’ve already seen. It keeps up to eight recent searches for three minutes. If your search expires, press **Search** to start again. A page number appears while the total is unknown.

BASIC Mod Manager also checks card links against a small set of [API results](https://github.com/anegostudios/vsmoddb/blob/master/lib/api/v1/functions.php#L144-L223), then looks up any missing titles on that page. A **ModDB page only** listing has no verified match and can’t be installed from the browser. Download and activation always require fresh release information. The gallery shows up to 32 screenshots and falls back to a logo. Large or unsupported images may be unavailable.

**Most follows** and **Fewest follows** use the JSON API because the [website sorts](https://github.com/anegostudios/vsmoddb/blob/master/lib/search-mods.php#L1-L9) omit follows. The API accepts a limit and has no page offset. These sorts start with 13 listings, then request a larger set only as you advance past cached matches. Narrow filters can leave gaps on a page. The maximum is 16,384 listings and 8 MiB per API response.

## Build

Set `VINTAGE_STORY` to the game directory and run `pwsh -File mods-dll/basicmodmanager/package.ps1`. The default package is optional on both sides. Use `-RequireClient` only for servers that explicitly require every player to have this build and have a working distribution route. Run the focused tests with `dotnet test mods-dll/basicmodmanager.Tests/basicmodmanager.Tests.csproj`.
