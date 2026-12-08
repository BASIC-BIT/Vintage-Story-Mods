# Agent Control 0.1.0 runbook

## Build and package

```powershell
dotnet test mods-dll/agentcontrol.Tests/agentcontrol.Tests.csproj -c Release
dotnet build mods-dll/agentcontrol/agentcontrol.csproj -c Release
dotnet build mods-dll/agentcontrol.sample/agentcontrol.sample.csproj -c Release
dotnet publish tools/vsctl/vsctl.csproj -c Release
```

The mod builds create:

- `mods-dll/agentcontrol/agentcontrol_0_1_0.zip`
- `mods-dll/agentcontrol.sample/agentcontrol_sample_0_1_0.zip`
- `tools/vsctl/bin/Release/net10.0/publish/vsctl.exe`

Install both zips in the disposable client's `Mods` directory and restart the client. Agent Control intentionally has no hot reload.

## Enable and inspect

1. Join only the disposable Profile2 test world.
2. Press `Ctrl+Alt+F8`. Confirm the `AGENT CONTROL: READY` HUD and mutation-grant status.
3. Run:

```powershell
tools/vsctl/bin/Release/net10.0/publish/vsctl.exe hello
tools/vsctl/bin/Release/net10.0/publish/vsctl.exe extensions
tools/vsctl/bin/Release/net10.0/publish/vsctl.exe observe
```

The hello output must report protocol `1.0`, mod `0.1.0`, game `1.22.7`, the `screenshot` method, and a redacted secret. Extensions must include `selection.describe`.

## Capture the current game view

Run `vsctl screenshot --pipe vintage-story-agentcontrol-profile2 --file qa-frame.png` while Profile2 is in the QA world and Agent Control is enabled. The PNG contains the viewport and whatever game UI was visible at capture time. The CLI reports the path and dimensions and refuses to overwrite a file. The game handles one pending capture with a five-second deadline, a 4096-pixel limit per axis, and a 16 MiB PNG limit.

## Sample extension acceptance

Use `examples/selection-describe.json`:

```powershell
tools/vsctl/bin/Release/net10.0/publish/vsctl.exe execute --file mods-dll/agentcontrol/examples/selection-describe.json
```

Aim at a block and run the command. The completed action receipt must contain the selected block code and position. `selection.describe` must not appear in the RPC method list.

## `/top` acceptance

This is a disposable-server test. First enable `Teleportation.TopRequireTemporalGear`, put at least two temporal gears in a Profile2 hotbar slot, select that slot so a gear is held, and note the observation's starting gear count and chat sequence.

Completion batch (`top-complete.json`):

```json
[
  {"type":"send","text":"/top"},
  {"type":"wait_for","timeoutMs":10000,"condition":{"kind":"chat_contains","afterSequence":0,"text":"teleport"}},
  {"type":"wait_for","timeoutMs":10000,"condition":{"kind":"inventory_count","code":"game:gear-temporal","operator":"eq","count":1}}
]
```

Replace `afterSequence` and `count` with values derived from the immediately preceding `observe` receipt. Success is server-authoritative: the client mod only sends `/top` and waits for server-produced chat/inventory state.

Cancellation batch (`top-cancel.json`):

```json
[
  {"type":"send","text":"/top"},
  {"type":"wait","durationMs":1000},
  {"type":"control","controls":{"forward":true},"durationMs":5000}
]
```

Start it, then run `vsctl cancel --execution-id <id>` from a second terminal during warmup. Verify a `cancelled` receipt, unchanged temporal-gear count, server cancellation chat/log evidence, and no continued movement. Repeat using `Ctrl+Alt+F9`, then repeat by terminating the executing CLI to exercise disconnect cancellation.

## Human/in-client checks

Human observation is still required to check that the HUD is conspicuous, physical input feels released immediately, movement visibly stops, and no control remains asserted after cancel, timeout, CLI disconnect, leaving the world, disabling the mod, or closing the client.

Do not use this runbook on a public server without separate owner and server-policy approval.

## In-game UI QA

For unattended QA, `EnableOnStartup` enables the controller once after the player
is ready. Keep it off on normal play profiles.

World clicks use a bounded `control` action with `primary` or `secondary`.
Aim with `look` first, close any dialog and start cursor isolation. The click targets
the center of the viewport through the game's world input. Include `shift` to
Shift-click. For example, `{"type":"control","controls":{"shift":true,"secondary":true},"durationMs":250}`.
Shift-click holds Shift for at least 100 ms before pressing the mouse button.
The action timeout applies to the mouse hold. The batch deadline covers both.

Discover `ui.input`, `ui.chat`, `ui.key_timing`, and `ui.cursor.*` with `vsctl extensions`.
Invoke them in an execution batch using `extension.invoke` and the operation name.
`ui.cursor.begin` requires an already free physical cursor. It suppresses the
Windows game's cursor-grab transitions while QA runs, including when a delayed
server reply opens or closes a dialog. End the lease with `ui.cursor.end`
or the Agent Control kill switch. Ending the lease does not reposition the cursor.
For unattended QA, use `EnableOnStartup`, `GrantMutationOnEnable`, and
`IsolateCursorOnStartup` together to attempt isolation before the game first
grabs the cursor. Confirm that the HUD shows `CURSOR: ISOLATED` before sending input.
`ui.input` requires a mutation grant and uses the normal game keyboard and GUI
mouse handlers. Coordinates are viewport pixels measured from the top left.
Examples of `arguments` for `ui.input`:

    {"kind":"click","x":320,"y":240}
    {"kind":"drag","x":320,"y":240,"toX":420,"toY":240}
    {"kind":"wheel","x":320,"y":240,"steps":-3}
    {"kind":"text","text":"a"}
    {"kind":"key","key":"Enter"}

`ui.chat` reports the active group's composed chat text, including rows reachable
by scrolling. Use `open` to check whether it is currently drawn. The read is
bounded and reports truncation. The recent-chat event log is available separately
through `observe`.

For search timing, submit one character in its own execution and read
`ui.key_timing` after the next finished frame. Match the returned `inputId` to
the input receipt. `dispatchMs` includes the game's synchronous input handler.
`toFrameDoneMs` includes the next frame's work, up to the Done render stage.
Measure without a screenshot request in flight. Neither value measures monitor
presentation time.
