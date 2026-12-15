# Preview Server Mods without a server

From the repository root, set `VINTAGE_STORY` to a full Vintage Story 1.22.7 installation and use the .NET 10 SDK. On Windows, for example,

```powershell
$env:VINTAGE_STORY = 'D:\Games\Vintagestory'
dotnet run --project tools/ModDbUpdaterPreview/ModDbUpdaterPreview.csproj -c Release -p:SkipPostBuildPackage=true -- .tmp/server-mods-preview 500
```

The two optional arguments are the output folder and the number of installed mods (8 to 2,000). The defaults are `.tmp/moddbupdater-preview` and 500 rows. Repeating the command replaces the named PNGs in the output folder.

The tool renders the actual updater controls with a local set of sample mods. It advances replies by hand so you can inspect a slow load at the same point every time. It needs no account, running game, server or ModDB connection. The neighboring pause menu buttons are stand-ins. The live game still needs a check for camera movement, focus, menu positioning and clicks.

| Image suffix | What to inspect |
| --- | --- |
| `pause` | The updater has its own panel beside or above the game menu. |
| `opening` | The server has yet to return the installed list. |
| `loading` | Local versions are visible before ModDB answers. |
| `partial` | Four replies have arrived. The selected mod shows its published date and changelog while the rest load. |
| `finding-updates` | Individual results are visible. The bulk action waits for the remaining lookups. |
| `installed` | The selected changelog still describes the running version after all replies arrive. |
| `unavailable` | A failed lookup leaves the installed version and a retry action. |
| `updates` | The explicit Updates filter shows newer versions and the bulk action. |

Each suffix has a `wide-` and a `compact-` PNG. The command fails if it sees an unexpected server action, an unsupported rendering call or the bulk action at the wrong stage. The preview tool and sample data stay outside the mod ZIP.
