# ModDB Updater

Manage mods on a dedicated Vintage Story server from the pause menu. This preview targets Vintage Story 1.22.7 on stock Linux servers. Your host handles restarts. You can use the whole interface without chat commands, a custom launcher or a hosting panel integration.

## Open Server Mods

Install the preview ZIP on the server and on each operator’s client. Ordinary players can join without the preview. The server checks the existing `controlserver` privilege for access and again before changing files.

Press Esc and choose **Server Mods** in the separate **ModDB Updater** panel beside or above the game menu. **Ctrl+Shift+U** also opens it, including when the window is too small for the panel. You can rebind the shortcut in Controls. Open **?** at the top right for the update walkthrough, including restart and recovery steps. **Back** returns to the same view. If you have a pending update when you rejoin, **Server Mods** opens on **Status**. On a narrow screen, look for the clock icon.

## Update a mod

1. **Installed** shows what the server is running. Select a mod to read the release date and changelog for that version. An up arrow and version mark a compatible update. Choose **Review** here or open **Updates** to compare all eligible mods. **All versions** lets you compare other releases.
2. Read the notes and choose **Download and verify**. The server checks the ZIP and dependencies outside the active Mods folder. **Keep playing** closes the window while the download continues. Reopen **Server Mods** to see the result.
3. In **Status**, use **Copy steps** to save the recovery paths somewhere you can reach if startup fails. Keep a backup of your world, configs and mod data. Only load mods from authors you trust.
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

- **Installed** lists server mods immediately. Type a name or mod ID to narrow the list. In the background, the server looks up eligible mod IDs on ModDB in groups of up to four, prioritizing your selection and visible rows. Successful results are reused for five minutes. The date is the author's release date. Private or ambiguous releases may have no date or notes.
- If a lookup fails, **Retry ModDB** reloads that mod. You can still read saved notes. **Updates** excludes stale or unverified results. **Installed** and **Updates** keep separate search terms and scroll positions.
- Choose **Comments** in **Installed**, **Updates** or **Browse ModDB** to read the public discussion. **Back** or Esc returns to the same mod. The reader shows text, dates and nested replies. It marks hidden parents and keeps the text readable if reply links are unavailable. Use the page controls for older discussions.
- **Comments** loads only when you open it. ModDB sends the whole public discussion, so the first visit to a busy thread can take a moment. The reader shows up to 24 posts at a time and keeps replies together where possible. Your client keeps up to four complete discussions in memory for three minutes, subject to a shared size limit. **Refresh** gets a fresh copy. No login data is sent. The reader never posts comments, opens links from their text or loads embedded media.
- To exclude a mod from automatic ModDB lookups and changes, add its ID to `PinnedMods` in `ModConfig/moddbupdater.json`, for example `{"PinnedMods":["examplemod"]}`.
- **Browse ModDB** searches titles, IDs, summaries and descriptions. With the default sort, exact IDs and titles come first. If a text search comes up empty, the browser also checks for an exact tag or author name. Use **Filters** to search by contributor or tag directly. Select **Images** to page through a gallery. The server fetches listing and release information. Your client loads artwork for visible rows and the selected listing. It keeps finished thumbnails from the previous page until you move on or close the window.
- **Filters** lets you choose the mod side, category or file type, contributor, game versions, tags and sort direction. The default game filter uses the server's exact patch. You can widen it to the patch family, all versions or up to eight specific patches. A listing can match any selected tag. A broader search never relaxes the download checks. Client-only mods, external tools and listings without a server mod ID remain readable.
- **All versions** keeps older releases, prereleases and releases for other game patches visible when ModDB returns them. The server can load only a stable ZIP tagged for this exact game patch. For a downgrade, choose **Download and verify** and confirm the older version. An older release may not read data saved by the newer version. Downgrades use the whole-folder swap described below, even for one mod.

Use **Ctrl+F** to focus a visible search field. Use **Up** and **Down** to move through a list, **Enter** to select, **Right** to open the selection or reach its actions, and **Tab** to leave the list. **Esc** goes back one screen, clears an Installed filter or closes the window.

## Check compatibility

Open **Compatibility** in Installed to inspect declared dependencies across the enabled server inventory. As release details arrive, the updater also compares public game version tags for matched releases. A ModDB notice means the author did not list this game patch. A conflict means a declared requirement is unmet. A missing tag alone cannot tell you whether a running mod works.

**Download and verify** checks the manifests in the actual ZIPs. It follows direct and indirect dependencies and checks unchanged mods that depend on a version you are replacing. Unrelated existing problems stay in the inventory report. If several mods need one library, the report shows the highest minimum version and lists the individual requirements. Use **Find** to look up the library. Select any additional versions yourself and verify the group again.

The updater cannot detect undeclared incompatibilities, broken code, or changes to world data. Keep a world backup and check the result after restarting.

## Change several mods together

1. Open **Updates**. Once all lookups have finished, choose **Update all** to review all confirmed updates together. **Update shown** limits new selections to matching search results. The updater keeps versions you picked yourself and skips stale, pinned and blocked suggestions. You can also use **Select version** on each release. Pick one version per mod, up to 64 mods. You can mix updates, new installs and downgrades. Selection leaves the server files alone.
2. Choose **Review changes** or open **Changes**. **View version** opens the release again. To switch versions, open **All versions** and choose another. **Deselect** removes a choice from the list, and **Undo** brings it back until your next edit. You can close the window and return to this list until you leave the server.
3. Choose **Download and verify**. The server checks the ZIPs together. If verification fails, you can adjust your selections and verify again. After verification, **Status** shows the downloads. A restart still uses the existing files.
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

Stop the server and pause automatic restarts. Follow the steps you copied from **Status**. Never overwrite a file or a folder during recovery.

- **Folder swap**. Use the active and retained paths from the copied instructions. With the server stopped, follow the three moves in order to restore the previous Mods folder. If you can’t identify both folders, stop and compare them to the record in `ModConfig/moddbupdater/pending-set.json`.
- **Single ZIP**. Read `CandidatePath` and `OriginalPath` in `ModConfig/moddbupdater/pending.json`. Move the new ZIP out of all mod search folders. If the previous ZIP was archived, move `<change ID without hyphens>/original.zip` from the updater’s folder back to `OriginalPath`. A new install has no previous ZIP.

Restore your world backup separately if the mods changed saved data. Start the server normally. If startup succeeds but the restored mod cannot load, check the log. You can **Close recovery** after the updater verifies the restored files. If conflicting files prevent recovery, resolve the conflict and verify the active ZIP and preserved copies first. With the server stopped, keep a copy of `pending.json` outside the updater’s folder before moving the original record out of that folder.

### Manage retained files

After a folder swap, **Keep changes** retains a full copy of the previous Mods folder. **Status** shows its path. A later update replaces the in-game rollback option. The older folder stays on disk, so three swaps can leave three full folders.

Look under `ModConfig/moddbupdater/set-<change ID without hyphens>/replacement` for each retained folder. When a new record replaces an older one, the older record moves to `history.json` in its own folder. Compare the IDs in `pending-set.json` and `pending.json` first. Keep the folders for pending changes and any rollback or recovery you still need. With the server stopped, archive unneeded older copies off the server after checking them for later edits. Single ZIP updates can also leave archives in their own folders.

## Host requirements

Loading verified files requires atomic no-overwrite moves on the same filesystem. Hosts that cannot make that move can still verify downloads outside the mod folders. Archive checks verify structure, internal checksums, expected metadata, and file identity. On Linux, package ZIPs with forward-slash entry paths. Keep unrelated or unreadable archives outside the mod search folders so the updater can check for duplicates. Downloads have a ten-minute transfer limit. ModDB does not supply a publisher signature. Batches and downgrades require a single writable data Mods directory and Linux support for atomic directory exchange on the same mount. Self-updates and unattended activation are outside this preview.

## Where the catalog comes from

The server requests 12 [ModDB website cards](https://github.com/anegostudios/vsmoddb/blob/master/list-mod.php#L4-L17) at a time. **Next** uses the website’s bookmark for that search. **Previous** reuses pages you’ve already seen. The server keeps up to eight recent searches for three minutes. If your search expires, press **Search** to start again. A page number appears while the total is unknown.

The server checks card links against a small set of [API results](https://github.com/anegostudios/vsmoddb/blob/master/lib/api/v1/functions.php#L144-L223), then looks up any missing titles on that page. A **ModDB page only** listing has no verified match and can’t be installed from the browser. Download and activation always require fresh release information. The gallery shows up to 32 screenshots and falls back to a logo. Large or unsupported images may be unavailable.

**Most follows** and **Fewest follows** use the JSON API because the [website sorts](https://github.com/anegostudios/vsmoddb/blob/master/lib/search-mods.php#L1-L9) omit follows. The API accepts a limit and has no page offset. These sorts start with 13 listings, then request a larger set only as you advance past cached matches. Narrow filters can leave gaps on a page. The maximum is 16,384 listings and 8 MiB per API response.

## Build

Set `VINTAGE_STORY` to the game directory and run `pwsh -File mods-dll/moddbupdater/package.ps1`. For the ModDB release artifact, use `-RequireClient` after arranging ModDB client acquisition. Run the focused tests with `dotnet test mods-dll/moddbupdater.Tests/moddbupdater.Tests.csproj`.
