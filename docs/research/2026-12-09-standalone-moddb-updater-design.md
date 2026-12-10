# Standalone ModDB updater for Vintage Story

Design proposal, December 9, 2026

## Goal

Give dedicated-server admins an in-game window to find, review, install, and update mods from ModDB. Ship one universal ZIP, independent of The BASICs, for a stock Vintage Story server and stock hosting setup. Set the release build as required on the client so players get it through Vintage Story's normal multiplayer ModDB download. The first milestone proves one existing ZIP update and rollback at a time on Linux with the stock Pterodactyl egg and a normal operator-triggered restart. Updater self-updates are deferred. The in-game catalog follows and uses the same review and trial workflow for new installs.

## Admin experience

- **Installed** shows running versions, available updates, pins, and the pending trial. Release review shows the exact versions, game compatibility tags, changelog, and dependency or filesystem blockers before approval.
- **Browse ModDB** offers search, game version, tag and side filters, and sorting by recent releases, downloads, or trending. Details show a mod's description, screenshots, and releases. Admins select a release to stage. ModDB account actions open the official site. Use public catalog and release endpoints and native Vintage Story dialog styling. Validate filter coverage, result limits, and the fields returned by the live catalog before committing to browser parity.
- **Trial result** distinguishes awaiting restart, expected version loaded, and accepted by an admin. The admin can accept or request rollback using buttons. Show the exact candidate filename and recovery instructions before the restart.

The in-game workflow uses buttons end to end. Offer a rebindable shortcut and investigate a discoverable pause-menu entry. Chat commands are optional. The operator console offers an equivalent release summary and explicit confirmation for headless use. Reuse The BASICs' patterns for retaining search state, reviewing pending edits, and indicating restart requirements.

Only admins see the admin entry point. The server checks `controlserver` before returning admin state and again for every privileged action, including arming a verified update. This gives the existing server-control role authority to approve third-party mod code, as with the built-in installer. The client supplies the selected release or pending update ID. The server resolves paths and download URLs and owns all file writes.

```mermaid
flowchart TD
    A["Open Server Mods"] --> B["Installed"]
    A --> C["Browse ModDB (later milestone)"]
    B --> D["Review release"]
    C --> D
    E["Operator console"] --> D
    D --> P["Download and verify outside Mods"]
    P --> F["Arm trial"]
    F --> G["Normal server restart"]
    F --> L["Cancel before restart"]
    G --> H{"Expected version running?"}
    H -->|Yes| I["Test in-game"]
    I --> M["Accept and archive original"]
    I --> N["Roll back and restart"]
    H -->|No, server reachable| N
    H -->|Server unavailable| K["Move candidate out of Mods and restart"]
```

## Release selection and staging

1. Start with 1.22.7 dedicated servers. Read enabled mods' IDs, versions, and source paths. Resolve all effective mod search paths, including configured and launch-time paths. Inventory duplicate IDs across those roots. Update only unambiguous regular ZIPs in writable mod roots. Report pins, folders, loose DLLs, links, and ambiguous sources without modifying them. If the mod cannot find a same-filesystem staging path outside active roots, offer notifications and download-only staging where possible.
2. Keep the quick check for the latest eligible update. All versions shows public ModDB release history for the selected mod and lets the operator review a specific release. Offer staging for newer stable, non-retracted releases that explicitly tag the running game patch. Use the game's version parser and treat unknown versions and prereleases as ineligible. Show older-patch matches as advisories. Resolve the download for the exact approved target and reject retracted releases even if ModDB returns a file URL. ModDB's installed-version recommendation returns the installed release's file URL alongside the recommendation.
3. Download to a bounded temporary file outside all mod roots. Verify archive readability, entry paths and size limits, plus the ID, version, side, and dependencies in the root `modinfo.json`. Check requirements in both directions against the effective enabled mod set. Report blockers for the admin to resolve. Record SHA-256 to verify file identity on retry. ModDB metadata supplies no publisher signature.
4. Serialize privileged changes. Write a durable pending record for the original and candidate paths, versions, and hashes. Keep verified downloads outside all mod roots until an admin explicitly arms the trial. Before arming, show the recovery instructions and recommend a restorable backup and access to the host file manager. Arming requires only approval to place that candidate in the active mod root. Recheck the old ZIP's identity and the target release's eligibility. Use a same-filesystem rename to place the validated candidate under a unique filename, and refuse overwrites. Moving the candidate into a mod root arms it for any restart, including an unexpected one. Leave the original ZIP in place. Use the same journal for cancellation, acceptance, archival, and rollback. Reconcile each interrupted step using recorded paths and hashes. Pause subsequent trials on conflicts or an incomplete recovery, and show the operator which files need attention.

## Trial and recovery

Before restarting, the admin can revalidate the staged files and candidate metadata or cancel the trial. Stock startup can read whatever files are present. The updater has no hook to recheck immediately before the game chooses and loads a ZIP. In the 1.22.6 loader, the higher enabled version normally wins and the server emits a duplicate warning. The loader chooses a winner before checking dependencies, so a rejected candidate does not trigger automatic fallback. The official troubleshooting guide also documents class-registration failures with duplicate code mods. Compare representative code and content mods on 1.22.7 with and without the old ZIP present. If coexistence fails for a class of mods, keep those updates at download-only staging or defer them until a safe stock-server workflow is proven.

If the updater reaches `StartPre`, it can report an early version mismatch. ZIP selection and assembly loading have already happened. After the world starts ticking, check for the expected version and available startup failure signals. Report what was observed. Distinguish inventory presence from evidence that startup completed, and flag incomplete evidence. Keep the old ZIP in place until the admin accepts the update, then archive it outside all mod roots. If archival fails, retain the original and show pending cleanup.

Before acceptance, rollback moves the candidate out of all mod roots. After acceptance, rollback also restores the archived original. A new install rolls back to the original absence. The admin restarts to finish rollback. If the server never comes up, stop the server and hold host restart attempts. The panel-visible pending record and pre-restart instructions name the candidate to move outside every mod root and, if already archived, the exact original ZIP to restore before starting again. For persistent worlds, recommend a restorable pre-trial backup of the save, configs, and mod data. Suggest scheduling a maintenance window and limiting access until the admin accepts the trial. The server can write changed data even if the candidate never starts. If a trial has written persistent data, a ZIP rollback alone cannot recover it.

| State | Operator action and result |
| --- | --- |
| Verified outside mod roots | Arm for a trial or discard the download. An unexpected restart still uses the original. |
| Armed, before restart | Cancel by withdrawing the candidate. Any restart can begin the trial while it remains armed. |
| Trial boot observed | Accept after testing, or request rollback. Acceptance and archive cleanup have separate status. |
| Rollback awaiting restart | Keep recovery pending until the original version and source path are verified after boot, along with any required data restore. |
| Interrupted or conflicting file operation | Resume only when the journal and files agree. Otherwise preserve both copies and show the exact conflict. |

## Scope beyond the first trial

Notification-only checks can use cached ModDB metadata and are useful on read-only installations. The BASICs' shipped notice is the precedent. Admin-approved staging and the normal operator restart are the stock-mod workflow. Vintage Story's existing `/moddb install` provides a baseline for installation. The 1.22.6 replacement path can remove the old ZIP before downloading, so use it as a comparison in the proof and keep the updater's journal independent. Unattended activation and recovery after an early boot failure require a host mechanism outside the game process.

## Proof and next decisions

Start with a manual stock-server spike before building the UI. On a disposable 1.22.7 server with the stock Pterodactyl egg, compare old-only, new-only, and dual-ZIP boots for code and content fixtures. Verify the selected source ZIP, representative assets and registered classes, and recovery of the original ZIP and world. Leave unsupported cases at download-only staging. Then, from the in-game UI, review and stage a valid fixture update, restart through the panel, confirm the loaded version, then accept it and check archival. Try an unsatisfied direct and reverse dependency, a disabled duplicate, mismatched target-release metadata, cancellation before restart, and reachable UI rollback before and after acceptance. Compare unexpected restarts before and after arming. Interrupt staging, archival, and rollback between file moves, including a case where a file changed outside the updater. Restart twice and verify idempotence or an explicit conflict that preserves both copies. Check the actual loaded source as well as the status shown to the admin. Test both a boot that continues without the expected mod and one that fails before the updater runs. Recover through the file manager and verify the old version and restored world after restart. Exercise the built-in installer on a separate fixture to confirm its replacement behavior on 1.22.7. Verify the operator console path and use side-loaded clients to check admin and regular-player permissions in the unpublished proof. Before release, separately test admin and regular-player acquisition on clean clients using an authorized public artifact. Verify reconnect after updating and rolling back a public universal target mod. Repeat file-handling checks on Windows before claiming Windows support.

Open decisions are pause-menu integration, the available startup signals for reporting a loaded version, and retention defaults. Before adding catalog installs, define how existing disabled copies, version pins, and ID conflicts affect first-install eligibility. Later, consider reviewed dependency-aware batches to make one restart serve multiple changes. Unattended activation needs separate decisions on artifact trust, restart, and recovery.

## References

- [The BASICs notice, PR #261](https://github.com/BASIC-BIT/Vintage-Story-Mods/pull/261) and [setup wizard dialog](https://github.com/BASIC-BIT/Vintage-Story-Mods/blob/90da2daa/mods-dll/thebasics/src/ModSystems/ChatUiSystem/SetupWizardDialog.cs)
- [ModDB API](https://github.com/anegostudios/vsmoddb/blob/master/README.md) and [release-selection source](https://github.com/anegostudios/vsmoddb/blob/master/lib/api/public/mods.php)
- [Mod lifecycle](https://apidocs.vintagestory.at/api/Vintagestory.API.Common.ModSystem.html), [duplicate installs](https://wiki.vintagestory.at/Troubleshooting_Mods/en#Duplicate_installs), and [dedicated server guide](https://wiki.vintagestory.at/Guide:Dedicated_Server)
- [Stock Pterodactyl egg](https://eggs.pterodactyl.io/egg/games-vintage-story) and [Vintage Auto Update](https://mods.vintagestory.at/show/mod/76985)
