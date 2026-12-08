# Agent Control

Agent Control is an explicitly enabled, owner-controlled client mod for deterministic local automation. It exposes these JSON RPC methods over a Windows current-user named pipe:

`hello`, `observe`, `screenshot`, `execute`, `cancel`, `extensions.list`, and `shutdownSession`.

It targets Vintage Story 1.22.7. `vsctl screenshot --file game.png` saves the next finished game frame, including the visible HUD and dialogs. The CLI writes a new PNG at the requested local path. The controller has no remote filesystem or operating-system capture API.

## Safety boundary

The controller starts disabled. Press `Ctrl+Alt+F8` in game to create a session and show the persistent HUD. Press `Ctrl+Alt+F9` to cancel the active execution and release every control asserted by Agent Control. Toggling it off also revokes the in-memory session secret and stops the pipe.

Windows restricts the pipe to the current user while Agent Control is enabled. Any eligible process can use `hello` to get the current session token, which ties later requests to that enablement. The CLI keeps the token in memory and redacts it from output. Use one newline-delimited JSON request per connection. The server cancels the caller's execution if the connection drops or sends extra input while the execution is pending.

`GrantMutationOnEnable` controls whether an enabled session can change game state. The Vintage Story audit log records direct `send` actions with redacted content by default and logs simulated UI input as an extension call.

## Extensions

Client mods reference `agentcontrol.abstractions.dll`, depend on `agentcontrol`, retrieve `IAgentExtensionRegistry` from `api.ObjectCache["agentcontrol:registry"]`, and register a synchronous delegate. Registration and execution happen on the game thread. Restart the client after changing extension assemblies.

See `agentcontrol.sample` for a complete `selection.describe` operation.
