# Standalone ModDB updater implementation

The first milestone gives a dedicated-server admin a Server Mods window for one existing ZIP update at a time. The admin reviews an exact release, downloads and verifies it, arms a trial, restarts the server normally, then accepts or rolls back after testing. The operator console uses the same workflow. The server uses the existing `controlserver` privilege and owns file paths, release resolution and state.

The approved design is in [Standalone ModDB updater for Vintage Story](../research/2026-12-09-standalone-moddb-updater-design.md). Build and test on Linux 1.22.7 first. The completed stock-egg ZIP tests cover code compiled by the game and content ZIPs. The precompiled DLL comparison was skipped by decision. Treat equivalent loader behavior as an assumption until a compiled target is exercised in product QA. Catalog browsing and new installs follow the first milestone, as specified in the design.

## Implementation order

1. Implement the ZIP and journal boundary. Store the original and candidate paths, hashes, and operation intent outside all game search roots. Recover interrupted arm, withdrawal and archival moves using those hashes. Preserve files and stop accepting mutations on ambiguity.
2. Connect exact ModDB release review and bounded download. Use the effective game loader roots and enabled mod inventory. Check disabled duplicates and pins, verify candidate metadata, and check dependencies in both directions. Revalidate immediately before arming.
3. Add the native Installed dialog and operator console on the same service. Check access server-side for the initial state and each action. Bind every mutation to the exact reviewed release or pending trial. Keep backup and host file-manager access as guidance. Show an explicit failure or pending state whenever boot verification is incomplete.
4. Package one universal ZIP. Exercise service faults (interrupted moves, changed hashes, conflicts, dependency blockers, malformed releases and ZIPs) and agent-controlled UI. On the disposable stock egg, verify staged versus armed restarts, version/source evidence, cancellation, acceptance and rollback before and after acceptance. Include failed boot and offline recovery. Check ordinary player access with an unpublished side-loaded client. Preserve evidence and leave the instance in a known state.
5. Open a draft PR from the isolated branch, get independent review and address valid feedback. Refresh required and informational CI, review threads, comments, review summaries and mergeability for the latest head before calling it merge-ready.

The rebindable hotkey is the initial entry point. Treat a pause-menu entry and archive retention as follow-up choices if they are unnecessary to exercise the approved trial. Reachable rollback changes ZIP files and still requires an operator restart. Offline recovery remains a documented host-file operation. PR merge and publication are separate actions.

Retire this packet when the first milestone is merge-ready and its remaining release-only checks are recorded in the PR.
