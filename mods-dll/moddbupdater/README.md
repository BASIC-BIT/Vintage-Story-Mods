# ModDB Updater

ModDB Updater is a standalone Vintage Story mod for dedicated servers. Install the preview ZIP on the server and on the admin clients testing the dialog. Ordinary players can join without the preview. In game, choose **Server Mods** from the pause menu or press **Ctrl+Shift+U**. You can change this shortcut in controls. The window requires the existing `controlserver` privilege.

## Manage server mods

- **Installed** lists the running server's mods. **Check all** checks eligible installed ZIPs and the **Updates available** filter narrows the list. **All versions** shows releases for a selected mod, including why a release is unavailable for a trial.
- **Browse ModDB** searches and filters the official catalog. Open a listing to see its details and public releases. A new install requires a server-compatible stable release and satisfied dependencies.
- **Plan** combines exact releases into one trial. Add the desired installs and updates from the release views. An older release requires an explicit downgrade choice. Preparing the plan verifies the ZIPs and checks dependencies against the proposed inventory, including dependencies of mods the plan leaves untouched. Add missing dependencies as explicit selections. Review the verified plan before arming it. If someone edits Mods after preparation, discard the unarmed plan and prepare it again. A discard reclaims the prepared directory when the recorded copy still verifies. The replacement Mods directory goes into place when you arm the plan.
- **Trial** shows the restart and verification state. Copy the host recovery instructions before restarting. After testing the new versions in game, choose **Keep changes** or **Roll back**. A rollback takes effect on the next restart. For a set plan, rollback moves the entire active Mods directory aside. Later file additions or edits are preserved in the displaced directory outside the search roots.

## Trial a single release

1. Pick an installed mod. Use **Check for update** for the newest eligible release or **All versions** to review a specific public release. The history includes the installed version, older releases, and prereleases. Trial downloads require a newer stable release that explicitly tags the server game version. Download verifies the exact release ZIP and checks its dependencies on the server.
2. Review the recovery instructions and arm the trial to place the candidate alongside the original. Any restart can activate it while it remains armed. You can withdraw the candidate before restarting.
3. Restart normally. Check the pending trial and test the updated mod in game. Accept it to archive the original, or roll back and restart. The original archive stays available for rollback until a later trial replaces the active record. Discard removes an unarmed download after verifying its bytes. Withdrawn or rolled-back trial packages and older archives stay outside Mods. Check the trial status for the storage directory. Operators can remove retained files after checking that the completed trial is no longer needed for recovery. Keep the directory for the pending or accepted trial while you still need its rollback option.

For headless use, `/servermods` prints the console syntax. Use `/servermods versions <modid>` to find a release ID and `/servermods review <modid> <release>` to review that exact version. Status prints the trial ID used by the subsequent commands.

To pin a mod, add its ID to `PinnedMods` in `ModConfig/moddbupdater.json`, for example `{"PinnedMods":["examplemod"]}`.

## Recover without a running server

Keep a restorable backup of the world, configs and mod data before a trial. If the server fails to start, stop restart attempts. For a batch or downgrade trial, follow the copied recovery map. It gives the active and preserved directories and the three moves to restore the original set with the server stopped. For a single ZIP trial, look up `CandidatePath` and `OriginalPath` in `ModConfig/moddbupdater/pending.json`. Move the candidate out of every mod search folder. If the original has already been archived, move `<trial ID without hyphens>/original.zip` from the updater state directory back to `OriginalPath`. Restore the world backup if the trial has changed persistent data. Start the server normally. If startup succeeds and the original ZIP is restored but the game still cannot load the mod, fix the reported issue or use **Close recovery** to close the trial after the updater verifies the restored files. If a file-operation conflict prevents the UI from resolving the trial, first resolve the conflicting files and verify the intended active ZIP and preserved copies. With the server stopped, retain a copy of `pending.json` outside the updater state directory before moving it out of that directory.

This preview targets Vintage Story 1.22.7 on stock Linux dedicated servers. Arming requires atomic no-overwrite moves on the same filesystem. Hosts that cannot make that move can still verify downloads outside the mod folders. Archive checks verify structure, internal checksums, expected metadata, and file identity. On Linux, package ZIPs with forward-slash entry paths. Keep unrelated or unreadable archives outside the mod search folders so the updater can check for duplicates. Downloads have a ten-minute transfer limit. ModDB does not supply a publisher signature. Batches and downgrades require a single writable data Mods directory and Linux support for atomic directory exchange on the same mount. Self-updates and unattended activation are outside this preview.

## Build

Set `VINTAGE_STORY` to the game directory and run `pwsh -File mods-dll/moddbupdater/package.ps1`. For the ModDB release artifact, use `-RequireClient` after arranging ModDB client acquisition. Run the focused tests with `dotnet test mods-dll/moddbupdater.Tests/moddbupdater.Tests.csproj`.
