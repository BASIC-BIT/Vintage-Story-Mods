# Standalone ModDB updater expansion

This plan covers the Installed dashboard, in-game ModDB browser, new installs, dependency batches, and downgrades. Admins will be able to review exact versions and prepare one restart from Server Mods. Each milestone builds on the existing updater in draft PR #267 and can be tested independently.

The [original design](../research/2026-12-09-standalone-moddb-updater-design.md) and [first implementation plan](2026-12-09-standalone-moddb-updater-implementation.md) cover the single-ZIP trial. The expansion keeps the native Vintage Story UI, server-side `controlserver` checks, optional console commands, and operator-triggered restarts. Exercise it first on Vintage Story 1.22.7 on the stock disposable Linux server. A launcher, a modified egg, and panel credentials inside the mod are outside this design.

## How an admin uses it

```mermaid
flowchart LR
    Entry["Pause menu or shortcut"] --> Installed
    Entry --> Browse["Browse ModDB"]
    Installed --> Versions["All versions"]
    Browse --> Versions
    Versions --> Review["Review exact release"]
    Review --> Versions
    Review --> Plan["Review ZIPs and dependencies"]
    Plan --> Trial["Arm and restart normally"]
    Trial --> Verify["Check which ZIPs loaded"]
    Verify --> Keep["Keep changes"]
    Verify --> Restore["Roll back and restart"]
    Trial -->|Server fails to start| Offline["Restore files with host file manager"]
```

The console enters the same workflow through release and plan IDs. Returning from release details keeps the selected mod, page, filters, and scroll position. The trial banner opens the same trial view from Installed and Browse.

## 1. Finish the existing trial and polish the UI

**Files.** `mods-dll/moddbupdater/UpdaterClient.cs`, `UpdaterSystem.cs`, `UpdaterService.cs`, and a small pause-menu integration file if needed.

- [ ] Refresh CI and all review surfaces for the current PR head. Obtain an exact-head review for the version picker and address blocking findings. Keep the existing single-update behavior covered as later features land.
- [ ] Keep version history in client state for the selected mod. Add **Back to versions**, **Compatible updates**, and an explicit refresh. Switching mods or worlds clears the old release and its download action. Preserve the chosen release ID when rechecking.
- [ ] Add a trial banner with the mod, versions, and current status. Use plain labels for download verified, restart required, expected ZIP loaded, and rollback awaiting restart. Add **Copy recovery instructions** with exact paths and whether to restore the world backup. Show backup and host file access as guidance.
- [ ] Add **Server Mods** to the multiplayer pause menu for authorized operators. Check the shipped game for a public contribution point first. If the menu requires a patch, isolate it to a confirmed supported build and leave the shortcut available when the integration is unavailable. Both entry points request fresh server authorization before opening. Clear cached access on world leave and privilege loss.
- [ ] Use Agent Control to exercise long names, a narrow game window, keyboard navigation, catalog errors, and reconnect. Check ordinary players, `controlserver` operators, and revoked operators. Confirm the pause menu still resumes, opens Settings, and disconnects normally. Record manual QA observations and obtain owner sign-off under the repo workflow.

## 2. Add the Installed dashboard and Check all

**Files.** `UpdaterSystem.cs` for request and response fields, `UpdaterService.cs` for inventory and permission handling, `ModDb.cs` for bounded network calls, and `UpdaterClient.cs` for the view.

- [ ] Add cached status to each installed row. Include installed version, available version, pinned, blocked, current, unchecked, and failed checks. Show a timestamp and retain prior results with a stale indicator when individual lookups fail.
- [ ] Add **Check all** and **Updates available**. Use bounded server-side requests and reuse checks for the same mod, installed version, and game version. Return partial results if one mod fails. A running check must leave the client responsive. A restart or newer check must not let an old reply replace current values.
- [ ] Exercise a long inventory with current, pinned, duplicate, incompatible, and failing entries. Verify filters, partial refresh, and selection retention. Check all must leave the active and staging folders untouched.

## 3. Build Browse ModDB and new installs

**Files.** `ModDb.cs` for catalog contracts, `UpdaterSystem.cs` for the validated admin requests, `UpdaterClient.cs` for the native browser and detail panels, `UpdaterService.cs` and `TrialJournal.cs` for install staging and recovery.

- [ ] Verify live catalog response fields, search parameters, result limits, and paging before choosing how to fetch results. The API documents text search, game version and tag filters, and sorting. Map only fields and capabilities verified against the live API. Keep descriptions and release notes literal or safely rendered and fetch media from approved ModDB origins if thumbnails are available. [ModDB API documentation](https://github.com/anegostudios/vsmoddb/blob/master/README.md#apimods)
- [ ] Add native search, the server game-version filter by default, an explicit all-versions view, and available tags and sorts. Keep results and focus on return. Show loading, empty, unavailable, and retry states. Reuse the exact release list and approval flow. Link to the public ModDB page for account actions.
- [ ] Introduce an install trial whose original state is absence. Resolve the exact ModDB release on the server and verify ZIP metadata, dependencies, expected mod ID and game tags. Check all effective roots for installed and disabled copies, choose an eligible writable root, and keep the verified ZIP outside all roots until arming. Rollback returns the mod to absence. Use the existing durable journal, file validation, and exact startup checks.
- [ ] Test a catalog search and install on the stock egg, an existing disabled copy, a retracted release, and a missing dependency. Verify the mod is absent before arm, present after normal restart, and absent after rollback and restart. Check the ordinary-player join behavior with the applicable preview and publication package modes. Public acquisition remains a separate release check.

## 4. Plan and trial related changes together

**Files.** Add `UpdatePlanner.cs` for dependency planning and `ModSetActivation.cs` for filesystem publication. Extend `TrialJournal.cs`, `UpdaterService.cs`, and `UpdaterClient.cs` to persist and display the reviewed plan.

- [ ] Compute a proposed final inventory using candidate manifests from verified ZIPs. Validate direct and reverse dependencies against that full inventory. Keep compatible installed dependencies when possible. Show proposed installs and version changes, pins and conflicts, and the exact release selected for every member. Require a new review whenever the list or a hash changes. Return an explicit conflict when the plan has no verified solution.
- [ ] Prove an atomic publication mechanism before enabling a batch. First test Linux `renameat2(RENAME_EXCHANGE)` on a single eligible active root and a same-filesystem replacement outside **all** search roots. Linux can exchange two directories atomically. Whether the stock egg, volume, permissions, and loader support this layout is still to be proved. Check that the running server can finish using its loaded mods, that the next boot sees the intended root, and that unrelated files survive unchanged. [Linux rename documentation](https://man7.org/linux/man-pages/man2/rename.2.html)
- [ ] If the probe passes, prepare a complete replacement tree and retained prior tree. Record and sync the plan and intent before publication. Snapshot source paths, hashes and root identity, detect external changes, then publish in one exchange. Reject unsupported mounts, nested search roots, mixed-root plans, or insufficient space with a useful explanation. Preserve the existing single-ZIP route on those hosts. Do not use several per-file moves as a substitute for atomic batch publication.
- [ ] Keep versioned journal records readable across upgrades. Validate legacy pending records and keep their existing recovery path. For new plans, reconcile interrupted operations using expected directory identities and hashes. Detect an ambiguous state, preserve both copies, and give the operator exact recovery paths. Retain previous files until the operator accepts or rolls back. Keep the last accepted plan's rollback material until a later plan takes over its active record.
- [ ] Inject an interruption immediately before and after publication and during rollback. Verify the next stock boot sees a complete old or complete new inventory. Test dependency cycles, reverse dependency conflicts, changed files, duplicates, strict filesystem requirements, and a candidate that fails before the updater can run. Test offline restoration with only the host file manager and saved recovery instructions. A plan counts as running only when every expected ZIP and version is confirmed and the world ticks.

## 5. Add explicit downgrade trials

**Files.** `ModDb.cs`, `UpdatePlanner.cs`, `ModSetActivation.cs`, `UpdaterService.cs`, and the Installed release review in `UpdaterClient.cs`.

- [ ] Offer **Trial older version** only for an exact stable, unretracted release tagged for the current game version and an activation path proved in milestone 4. Keep prerequisites and pins visible. Show the installed and target versions and explain that the older build can be incompatible with newer persistent world or mod data. Require explicit selection and confirmation for a downgrade.
- [ ] Version the plan as a replacement, with the newer ZIP preserved outside all search roots and the older ZIP as the only usable source for that mod in the next inventory. Validate reverse dependencies before arming. Restore the exact newer ZIP on rollback, then use the normal restart and exact boot checks.
- [ ] Exercise a compatible downgrade with two compiled ZIPs, a blocked dependent, a failed startup, and offline restoration. Verify multiplayer reconnect with the correct client-side version. Keep unsupported activation hosts in browse and review mode for downgrades.

## Verification and delivery

- [ ] Run `dotnet test mods-dll/moddbupdater.Tests/moddbupdater.Tests.csproj -c Release` and package with `pwsh -File mods-dll/moddbupdater/package.ps1` against the supported game assemblies. Add focused regressions where the existing suite cannot distinguish old and new behavior.
- [ ] Keep the first PR independently reviewable. Build later milestones in reviewable commits or follow-on draft PRs so the filesystem experiment does not delay the UI, dashboard, or browser. Run exact-head CI and review for each integration candidate. Capture separate evidence for build, runtime, human QA, and publication.
- [ ] Use Agent Control and the named throwaway server for runtime checks. Restore the test client profile, revoke temporary privileges, and leave the host in a known state. Keep production, merging, and public publication separate from the test plan.

The major proof is whether the stock host can publish the whole eligible mod set in one operation. If it cannot, keep the UI and independent operations moving and record the specific limitation before choosing another mechanism. No production filesystem changes are needed to settle that question.
