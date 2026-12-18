# Preview My Mods and Server Mods offline

From the repository root, set `VINTAGE_STORY` to a full Vintage Story 1.22.7 installation and use the .NET 10 SDK. On Windows, for example,

```powershell
$env:VINTAGE_STORY = 'D:\Games\Vintagestory'
dotnet run --project tools/BasicModManagerPreview/BasicModManagerPreview.csproj -c Release -p:SkipPostBuildPackage=true -- .tmp/server-mods-preview 500
```

The two optional arguments are the output folder and the number of installed mods (8 to 2,000). The defaults are `.tmp/basicmodmanager-preview` and 500 rows. Repeating the command replaces the named PNGs in the output folder.

The tool renders the actual BASIC Mod Manager controls with a local set of sample mods. It advances replies by hand so you can inspect a slow load at the same point every time. It needs no account, running game, server or ModDB connection. The neighboring pause menu buttons are stand-ins. The live game still needs a check for camera movement, focus, menu positioning and clicks.

| Image suffix | What to inspect |
| --- | --- |
| `pause` | BASIC Mod Manager has its own panel beside or above the game menu. |
| `opening` | The installed list hasn’t arrived yet. |
| `loading` | Local versions are visible before ModDB answers. |
| `partial` | Four replies have arrived. The selected mod shows its published date and changelog while the rest load. |
| `finding-updates` | Individual results are visible. The bulk action waits for the remaining lookups. |
| `installed` | The changelog describes the running version. Eligible mods show a newer version and an action to review it. |
| `comments-loading` | The mod stays named while the discussion loads. |
| `comments` | A direct reply, a nested reply and a sibling appear with author, date and parent. |
| `comments-last` | The remaining messages are reachable with the page controls. |
| `unavailable` | A failed lookup leaves the installed version and a retry action. |
| `updates` | The Updates tab shows newer versions and the bulk action. |
| `browse-loading` | Browse waits for its first page. |
| `browse` | Twelve rows are available and the total is still unknown. |
| `browse-artwork-loading` | The first thumbnail is pending. Three dots occupy its place without hiding the title. |
| `browse-next-loading` | The original results remain visible as the next page loads. |
| `browse-last` | The short last page has a known total and a way back. |
| `browse-link` | An unverified card offers only a link to the ModDB page. |
| `guide` | The walkthrough names the destination and offers Mods by BASIC. |
| `basic` | The contributor shortcut uses a visible BASIC filter with a working Reset. |
| `verified`, `recovery`, `confirm` | My Mods explains the local restart and recovery steps. |
| `row-enabled`, `row-disabled`, `row-disabled-next`, `row-enabled-next` | Each load state is named in the list and the header. Server Mods says “on next restart” and My Mods “on next world load”, unclipped at both sizes. The row offers Remove and only the one of Disable or Enable its flags allow. |
| `row-stale-entry`, `confirm-unblock` | An enabled mod whose disabled list names only another version offers Disable, Unblock and Remove in one row without clipping. Unblock says it removes that entry and changes nothing that loads. |
| `confirm-disable`, `confirm-enable`, `confirm-disable-pending` | The confirmation names the mod and version and says when the change takes effect. Reversing a pending change needs no restart. |
| `refused` | A refused disable names the mods that still require it, in place of the changelog. |
| `updates-disabled` | A mod disabled from Updates leaves the list. The footer reports the result and the next update is selected and focused. |
| `removal-selected`, `changes-removal` | Remove joins Changes as “Remove <name> <version>”. Update all keeps it beside the updates. A removal has no release to view. |
| `status-removal`, `confirm-removal` | A verified selection with a removal says its ZIP moves to backup when loaded. |

The server views use `wide-` and `compact-`. The client views use `local-wide-` and `local-compact-`. The pause panel shows both destinations for operators and only My Mods for other players. The command fails if it sees an unexpected server action, an unsupported rendering call, a lost selection on return from Comments, a wrong page bookmark, an install action on an unverified listing, the bulk action at the wrong stage, a row action its flags don’t allow or a disable request without the installed version. The preview tool and sample data stay outside the mod ZIP.
