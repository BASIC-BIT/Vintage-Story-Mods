# Vintage Story Mods

The BASICs is a C# roleplay mod in `mods-dll/thebasics`. Client dialogs and server
features share configuration, language, chat and character data. The regular build
validates compilation, tests and the graphics comparison tools independently.

GUI Captures renders the setup wizard with production widgets through `tools/GuiPreview`.
The scenes cover chat, languages, travel, character sheets, display, notes, privileges,
map previews, player models and poses. Shared settings, fonts, color helpers, scale
and layout can affect many scenes. It does not play the game or connect to a server.

CI sends these notes from the PR base and changed paths to Luna. Manual captures
and full reruns always render. `ci:full` or `ci:visuals` forces the next matching PR run.
