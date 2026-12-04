# Agent Control

Agent Control is an explicitly enabled, owner-controlled client mod for deterministic local automation. It exposes these JSON RPC methods over a Windows current-user named pipe:

`hello`, `observe`, `screenshot`, `execute`, `cancel`, `extensions.list`, and `shutdownSession`.

It targets Vintage Story 1.22.7. `vsctl screenshot --file game.png` saves the next finished game frame, including the visible HUD and dialogs. The CLI writes a new PNG at the requested local path. The controller has no remote filesystem or operating-system capture API.

## Safety boundary

The controller starts disabled. Press `Ctrl+Alt+F8` in game to create a session and show the persistent HUD. Press `Ctrl+Alt+F9` to cancel the active execution and release every control asserted by Agent Control. Toggling it off also revokes the in-memory session secret and stops the pipe.

The pipe uses Windows current-user access and each non-hello request requires the random session secret returned by `hello`. The CLI keeps this secret in memory and redacts it from output. Mutations are granted per enabled session by `GrantMutationOnEnable`; sending chat or a command is written to the Vintage Story audit log with redacted content by default.

## Extensions

Client mods reference `agentcontrol.abstractions.dll`, depend on `agentcontrol`, retrieve `IAgentExtensionRegistry` from `api.ObjectCache["agentcontrol:registry"]`, and register a synchronous delegate. Registration and execution happen on the game thread. Restart the client after changing extension assemblies.

See `agentcontrol.sample` for a complete `selection.describe` operation.
