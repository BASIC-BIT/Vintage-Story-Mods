# The BASICs Feature Inventory

This is the maintainer-facing inventory for release QA and compatibility review. Keep it in sync when adding commands, config keys, network packets, rendering patches, or behavior that needs manual verification.

## Core Systems

The mod currently loads these server-side systems:

- `TPA.TpaSystem`
- `SleepNotifier.SleepNotifierSystem`
- `SaveNotifications.SaveNotificationsSystem`
- `Repair.RepairModSystem`
- `ProximityChat.RPProximityChatSystem`
- `PlayerStats.PlayerStatSystem`

It also loads the client-side `ChatUiSystem` for config sync, chat UI patches, speech bubbles, typing indicators, placed environmental bubbles, RPTTS dispatch, and chatter playback.

## Dice Rolling

- Public /roll and /r; self-only /proll and /privateroll; namespaced fallbacks preserve other mods' short-command ownership.
- Standard dice, arithmetic, keep/drop, exploding dice, per-die rerolls, success pools and optional reasons.
- Current speech range with (W)/(Y) markers; explicit roll history/event kind and existing Th3Essentials relay.
- Single-row drawn dice bubbles, existing bubble policies, and spectator suppression.
- EnableDiceRolling (default true), chat privilege, fixed evaluation limits and a small account burst guard.
- Private command contents bypass vanilla's audited command wrapper and all shared output paths.
- See [syntax, semantics and compatibility](DICE_ROLLING.md).

## Chat History Search

Features:

- Optional server-side chat history capture controlled by `EnableChatHistory`.
- Captures The BASICs RP chat with canonical sender text, source/kind metadata, recipient counts, language/mode metadata, and sender/placed positions when available.
- Optional capture of non-BASICs player chat through Vintage Story's `PlayerChat` event when `ChatHistoryCaptureNonBasicChat=true`.
- JSONL storage under server mod data, with corrupt-line recovery during reads.
- Permission-gated GUI search opened with `/chatlog` or `/chathistory`.
- Text command backup for recent/search/player/view, plus export and purge management.
- Retention can keep forever, cap by age, cap by total entry count, or purge manually.

Commands:

- `/chatlog` or `/chathistory`: open the GUI search surface for player callers.
- `/chatlog recent [count]`
- `/chatlog search <text>`
- `/chatlog player <player> [count]`
- `/chatlog view <id>`
- `/chatlog export [all|search <text>|player <player>|recent [count]]`
- `/chatlog purge retention confirm`
- `/chatlog purge before <date> confirm`
- `/chatlog purge all confirm`

Primary config areas:

- `EnableChatHistory`
- `ChatHistoryCaptureNonBasicChat`
- `ChatHistoryPermission`
- `ChatHistoryManagePermission`
- `ChatHistoryRetentionDays`
- `ChatHistoryMaxEntries`
- `ChatHistorySearchMaxResults`
- `ChatHistoryFlushIntervalMilliseconds`

## Default Configuration Philosophy

Version 5.5.0 shifts the generated/default config toward showcasing RP-server features out of the box. Existing explicit values in `ModConfig/the_basics.json` are still respected, but new configs and missing keys now default to these feature-forward behaviors:

- `ProximityChatAsDefault=true`
- `EnableGlobalOOC=true`
- `SendServerSaveFinishedAnnouncement=true`
- `EnableChatter=true`
- `TpaRequestPrivilege=chat`
- `TpaRequireTemporalGear=true`
- `RequireLineOfSightForSignLanguage=true`
- `NametagRequiresLineOfSight=true`
- `OverheadChatBubbleMode=RpText`

## In-game admin config

`/basic setup` opens a wizard with 40 focused pages across eight topics: Chat, Teleportation, Notifications, Player display, Map visibility, Characters, Roleplay tools, and Server tools. An expandable sidebar keeps all eight category headers visible and lists the selected category's pages. Selecting a category returns to its last visited page. Long page lists scroll independently, and the selected page stays visible. Each page has at most five controls. The wizard and advanced config panel use the same setting registry and validation.

Features:

- Server-authoritative admin config panel opened with `/basic config`, `/thebasics config`, or `/tb config`.
- Server-side validation and persistence to `ModConfig/the_basics.json`.
- Shared server config object so live-safe changes update existing systems without replacing stale references.
- Client config resync after successful saves or disk reloads.
- New-setting discovery through persisted `ReviewedConfigSettingKeys`.
- Wizard choices stay in a shared draft while switching pages, categories, Overview and Review. Small dots mark edited pages and categories. Review the changed settings and restart requirements before saving.
- Overview keeps eight topic cards. All settings, Close and Review changes share the footer on ordinary pages; Review replaces its action with Save settings. The sidebar supports mouse, wheel, scrollbar and keyboard navigation.
- The shared registry now exposes existing character-sheet enablement, editing-command permissions, nearby viewing rules, and the required-fields check.
- Permission fields in both editors offer searchable privilege codes from the server, including codes registered by other mods. They also accept typed strings and preserve configured values outside the suggestions. These fields choose a required privilege; they do not assign player roles or grants.
- Map visibility uses a square sample with the game's parchment colors and player icons. Its On/Off management button disables and greys the dependent choices when Off, retaining their values. Hiding other players also disables the range field. The sample does not read or change the live world map.
- Pages about sheet access, nickname policy, scene-marker availability, history retention and note lengths center their controls without an illustration. Other previews show visible outcomes without repeating permission codes, limits or instructions from the controls.

```mermaid
flowchart TD
    Setup["/basic setup"] --> Overview
    Overview -->|Card or sidebar category| Page[Choose a sidebar page]
    Page -->|Edit or switch page| Draft[Shared draft]
    Draft --> Page
    Draft -->|Footer| Review[Review changes]
    Review -->|Sidebar| Page
    Review --> Save[Save settings]
    Config["/basic config"] --> Advanced[Advanced settings] --> Save
    Dedicated["Language and sheet-field commands"] --> Editors[Separate editors] --> Save
    Save --> Live[Apply live changes]
    Save --> Restart[Restart for flagged changes]
```

Admin commands:

- `/basic setup`
- `/basic config`, `/thebasics config`, `/tb config`
- `/basic reloadconfig`, `/thebasics reloadconfig`, `/tb reloadconfig`

Live settings include speech and display options, managed map visibility, teleport timing, notifications, character-sheet viewing rules, notes, chat history, and selected command permissions. Command availability, chat group setup, language enablement, character-sheet enablement and command permissions, character-slot enablement, and player-statistics enablement require a restart.

Individual player-stat toggles remain available in the advanced panel, but tracking subscriptions are chosen at startup. Restart after changing these toggles to apply the tracking choices consistently.

The advanced panel exposes per-mode chat and audio settings, delimiters, stat toggles, and font-size clamps as validated rows. Variable language definitions and character-sheet fields currently use separate editors: `/thebasics config languages` for `Languages` and `/thebasics config charsheetfields` for `CharacterSheetFields`. These editors validate keys, bindings, options, and compatibility with saved sheets. The setup hierarchy will expand to cover more configuration choices.

## RP Proximity Chat

Features:

- Dedicated proximity chat group, or optional General-chat replacement via `UseGeneralChannelAsProximityChat` (see the setup below).
- Whisper, normal, yell, and sign-language ranges. The three speech ranges accept exactly `-1` to deliver server-wide; any other negative value is rejected by config validation, and `SignLanguageRange` has no unlimited sentinel at all. An unlimited range cannot be combined with `RequireClearSoundPathForSpeech`, since the sound-path check needs a bounded range to raycast against.
- Two independent chat axes: range (`/whisper`, `/say`, `/yell`) and sticky override kind (`/me`, `/ooc`, `/gooc`). Whispered OOC and yelled emotes are both valid combinations.
- Sticky override modes toggle: running the same override command again returns you to speech, and running a different one replaces it. An explicit message prefix still wins for that single line.
- Recipient filtering by distance, sign-language line of sight, and chat mode.
- Sign-language line-of-sight checks use multiple target points and can deliver shortly after send if line of sight is acquired within the retry window.
- Sight treats foliage as see-through, so signing carries through a tree canopy and the speech bubble, nametag, typing indicator, and placed environmental bubbles all remain visible under one. They share a single filter deliberately: they previously disagreed, delivering a signed message whose bubble never appeared.
- The character-sheet look-up keeps a stricter filter, where foliage does block. Noticing that someone is standing there and reading their written description off them at close range are different things.
- Experimental, off by default: per-mode `RequireClearSoundPathForSpeech` gating, and wall muffling that converts sound-blocking geometry into extra effective distance. Sound and sight occlude differently: glass and water stop speech but not sight, and foliage stops neither.
- Automatic IC formatting with configurable verbs, punctuation, delimiters, nicknames, nickname colors, OOC styling, and optional global OOC.
- Question verbs: a message ending in `?` uses `ProximityChatModeQuestionVerbs` (default `asks`) instead of the mode's normal verbs.
- Distance obfuscation and distance-based font-size changes.
- RP text opt-out with `/rptext`.
- Emote-only mode with `/emotemode` or a bare `/me`.
- Local OOC and optional global OOC.
- Environmental messages and raycast-placed environmental messages.
- Optional RPTTS bridge for speech text.
- Character chatter sounds using the speaker's seraph voice instrument, with per-player opt-out.

### Use General for proximity chat and remove the Proximity tab

In `/basic config`, open **Chat tabs**, set **Use General as proximity chat** to **On** and save.
Alternatively, set `"UseGeneralChannelAsProximityChat": true` in the server's
`ModConfig/the_basics.json`. Restart the server and reconnect clients.
General then uses proximity chat's distance and formatting rules. The configured
proximity group is removed, including saved memberships for offline players.
Opening chat selects General, ignoring saved choices from separate-channel mode.
Other player-created groups remain available.

```mermaid
flowchart LR
    GUI["/basic config: turn setting On and save"] --> Restart[Restart server]
    File["Edit the_basics.json: set value to true"] --> Restart
    Restart --> Reconnect[Reconnect clients]
    Reconnect --> General["Chat in General with proximity rules"]
```

| UI setting | Config key | What it controls |
| --- | --- | --- |
| Use General as proximity chat | `UseGeneralChannelAsProximityChat` | Uses General for proximity chat and removes the separate configured proximity group. Requires a server restart and client reconnect. |
| Proximity chat as default | `ProximityChatAsDefault` | Selects proximity chat when opening chat. `PreserveDefaultChatChoice` takes precedence when a valid previous selection exists in separate-channel mode. In General mode, the proximity channel is General. Does not hide tabs. |
| Preserve default chat choice | `PreserveDefaultChatChoice` | Restores a valid saved tab in separate-channel mode, otherwise falls back to the configured default. General mode always opens General. |
| Proximity tab position | `ProximityChatTabPosition` | `GameOrder` (default), `First`, or `AfterGeneral`. Moves only Proximity; other tabs keep their order. Saves apply live. Ignored in General mode. |
| Prevent proximity tab switching | `PreventProximityChannelSwitching` | Stops incoming messages from automatically switching away from the active proximity channel. Manual tab selection still works. Does not hide tabs. |
| Enable global OOC | `EnableGlobalOOC` | Allows `/gooc` and `((message))` to reach all players regardless of distance. Turn Off if you do not want this global OOC option. Does not control tab visibility. |

Turning **Use General as proximity chat** Off and restarting restores the separate
proximity group; players join it when they reconnect. If the old tab persists,
check that the setting was saved and that `ProximityChatName` still matches the
old group's name. This setting removes the currently configured group only.

To pin the separate Proximity tab, open **Chat tabs**, choose **Proximity tab position**, and save. **First** puts it before General; **AfterGeneral** puts it directly after General and before logs. Returning to **GameOrder** restores the game's order. Tab placement does not change the selected channel.

```mermaid
flowchart LR
    Config["/basic config"] --> Tabs[Chat tabs]
    Tabs --> Position[Choose proximity tab position]
    Position --> Save[Save]
    Save --> Layout[Tabs update; selected channel stays selected]
```

The BASICs has no switch that disables General itself. Turning off global OOC removes that global speech option, but does not enforce distance restrictions on every form of communication: players with RP text disabled can use vanilla chat, and unrelated groups remain available.

Player-facing commands:

- `/nick`, `/nickname`, `/setnick`
- `/clearnick`
- `/nickcolor`, `/nicknamecolor`, `/nickcol`
- `/clearnickcolor`
- `/me`, `/m`
- `/it`, `/do`
- `/envhere`, `/dohere`, `/ithere`
- `/emotemode`
- `/rptext`
- `/oocToggle`
- `/ooc`
- `/gooc` when `EnableGlobalOOC=true`
- `/chatter`
- `/yell`, `/y`
- `/say`, `/s`, `/normal`
- `/whisper`, `/w`

Admin commands:

- `/adminsetnickname`, `/adminsetnick`, `/adminnick`, `/adminnickname`
- `/adminsetnicknamecolor`, `/adminsetnickcolor`, `/adminsetnickcol`

Shortcut delimiters:

- `*message` for emotes.
- `!message` for environmental messages.
- `!!message` for raycast-placed environmental messages.
- `(message)` for local OOC.
- `((message))` for global OOC when enabled.
- `"quoted text"` inside emotes for spoken segments.

Primary config areas:

- `ReviewedConfigSettingKeys`
- `DisableRPChat`
- `ProximityChatName`
- `UseGeneralChannelAsProximityChat`
- `ProximityChatTabPosition`
- `ProximityChatAsDefault`
- `PreserveDefaultChatChoice`
- `PreventProximityChannelSwitching`
- `ProximityChatModeDistances`
- `ProximityChatModeObfuscationRanges`
- `EnableDistanceObfuscationSystem`
- `EnableDistanceFontSizeSystem`
- `ProximityChatDefaultFontSize`
- `ProximityChatClampFontSizes`
- `ProximityChatModeVerbs`
- `ProximityChatModeQuestionVerbs`
- `ProximityChatModePunctuation`
- `RequireClearSoundPathForSpeech`
- `SpeechOcclusionWallPenaltyBlocks`
- `SightPassThroughBlockCodePatterns`
- `SightBlockingBlockCodePatterns`
- `ProximityChatName` defaults to the stable persisted group name `Proximity` when unset.
- `ProximityChatModeBabbleVerb` is a legacy/custom override; default babble text uses lang key `thebasics:chat-babble-verb`.
- `ChatDelimiters`
- `EnableGlobalOOC`
- `AllowOOCToggle`
- `OOCTogglePermission`
- `OOCColor`
- `GlobalOOCColor`
- `UseNicknameInOOC`
- `UseNicknameInGlobalOOC`
- `UseNicknameInSpectatorOOC`
- `AllowSpectatorPlacedEnvironmentalMessages`
- `ProtectSpectatorRoleplayChat`
- `RPTTS_ModeGain`
- `RPTTS_ModeFalloff`
- `EnableChatter`
- `ChatterModeVolume`
- `ChatterModePitch`
- `ChatterSelfVolumeMultiplier`
- `MaxEnvironmentPlacementDistance`

Sight override entries use fully qualified `domain:path` block-code patterns with optional `*` wildcards. They are resolved to block IDs when config loads, so sight raycasts use constant-time lookups. Explicit blocking wins over pass-through, then the normal render-pass and material rules apply. Block-entity-owned selection shapes remain position-aware; an explicitly blocking owning block with no selection boxes falls back to blocking its full cell. Sound occlusion remains separate, and ordinary entities are not treated as sight blockers.

## Scene Markers

Features:

- Durable roleplay descriptions attached to a small physical marker, rather than literal writing rendered on a sign face.
- A shapeless two-loose-stone recipe with no ink requirement. In inventory, in hand, and as a dropped item the marker shows its exclamation glyph instead of the stone base.
- Ground and wall placement using the same familiar placement behavior as signs.
- Plain right-click opens the complete description in a book-style read-only reader, headed by the marker's title icon and its title in bold, in every display mode. Shift-right-click opens the editor, which requires normal land-claim build permissions and standing within 8 blocks. Save & Close sits at the bottom right of the editor, and closing the editor with unsaved changes asks for confirmation before discarding them. The top-middle inspector shows the title as the block name with a short preview under it, and Shift-right-click reads a written marker while it is held.
- Six-symbol indicator picker with a live preview: exclamation, question, information, solid dot, hollow ring, and diamond, drawn as camera-facing billboards. Colors are Yellow, White, Blue, Green, and Red. An `Other icons...` button beside the Symbol label opens the same catalog the title icon uses, so the billboard can be any catalog icon tinted with the marker's color; picking one of the six tiles clears it again, and an icon that cannot be drawn falls back to the chosen symbol rather than to nothing.
- One fixed translucent indicator style (68 percent opacity before distance fade). There is no effect or hologram picker; markers saved under the retired styles display in the current style without content or ownership changes.
- Indicator size is adjustable from 25 to 300 percent (default 100) independently of bubble size, height offset runs from -2 to 4 blocks, and a per-marker Idle bobbing switch (default on) moves the symbol 0.05 blocks on a four-second cycle. The symbol grows about 10 percent while targeted; the floating bubble stays still through both animations.
- Indicator distance is saved per marker (1-1024 blocks, default 24) with an Unlimited option bounded by loaded terrain. Indicators fade through the outer quarter of the chosen distance and are obscured by walls.
- **Show base** adds a visible, selectable plate. Fresh markers have a visible base by default. Turn off **Show base** to hide it, or use **Set as my defaults** to hide bases on future markers. Existing markers keep their saved base visibility. Use **Nearby markers** in the editor or run `/basic markers` to find your own markers in loaded chunks within 8 blocks. Server admins with `controlserver` can turn on **Admin: Show all nearby** to see other owners' markers. Claim permissions and marker locks still apply. Ask the owner or a server admin for help recovering an out-of-reach hidden marker you did not place.
- Three display modes for the floating bubble: When targeted (default), Always nearby (its own text distance, default 8 blocks, with its own Unlimited option, fading independently of the indicator), or On interaction (no floating bubble at all; reading and the inspector still work). The bubble is drawn screen-aligned above the indicator rather than as a billboard in the world, so it stays upright and never intersects a block; when a wall blocks the line of sight to the marker the bubble is hidden entirely instead of being clipped. The indicator itself is unchanged.
- Bubble size scales the text and its panel together from 40 to 350 percent (default 100) at constant letter density, so a longer description grows the panel instead of shrinking the letters. Floating body text is a bounded preview (first 12 lines, 600 characters); the reader keeps the full text.
- Optional title icon drawn to the left of a non-empty title, chosen from a searchable, paginated catalog of built-in game icons, registered mod icons, and loaded SVG textures, plus None to clear it. A reserved icon column keeps wrapping from moving the icon above the title; untitled bubbles carry no icon.
- Show description in bubble is off by default, so the bubble shows the title only. Turning it on adds the description to the bubble.
- Title (80 characters, single line), body (4096 characters), display mode, appearance, creator, and lock state persist in the world and on the dropped item when the marker is broken and placed again. All text is VTML-escaped in the bubble, reader, inspector, and item tooltip.
- Fresh crafted markers inherit the appearance explicitly set with Set as my defaults on that server, with empty content. Save & Close changes only the current marker; picked-up markers keep their own settings.
- Read marks are per player. The reader has a Mark as read / Mark as unread button; a marker you have read shows no floating bubble in any display mode and draws its indicator at half opacity, bobbing at half height and half speed, while plain right-click still opens the full text. Marking read needs no build permission. Saving an edit, picking the marker up and placing it again, and the editor's Clear read button (confirmed, disabled while locked, same permissions as Save & Close) all issue a fresh stamp that makes the marker unread again for everyone. Your marks are stored per player on the server and sent to your client on join.
- Creator lock via the lock glyph at the top right of the editor: only the creator can arm it, and Save & Close applies the lock; Cancel discards a pending lock. No padlock item is involved.
- A locked marker opens read-only for everyone, including its creator - every field and Save & Close are disabled until it is unlocked. The creator, or a server admin with the `controlserver` privilege, clicks the same glyph to unlock and reopen the editor editable. Land-claim build access is still required for both, and while a marker is locked nobody can break or pick it up - not its creator, not an admin - until it is unlocked in the editor.
- Creator and lock metadata survive world reload. A locked marker cannot be picked up until its creator or an admin unlocks it. Normal pickup and replacement preserve creator metadata; creative pick-block copies the content and creator metadata but clears the lock. Editing an unlocked marker does not transfer ownership. Locked markers resist explosions. Edits and unlocks are written to the server audit log.
- `EnableSceneMarkers` (default `true`) gates the whole feature server-side. With it set to `false`, existing markers stay in the world as plain blocks, but placement, editing, floating bubbles, indicators, and the crafting recipe are all disabled. The setting is read at startup, so changing it requires a server restart.

Scene markers are independent world content. They borrow visual conventions from cast environmental messages, but do not use the RP chat pipeline or the local/global OOC chat toggles.

## Languages And Heritage Grants

Features:

- Config-defined languages with name, prefix, description, syllables, color, default flag, and hidden flag.
- Built-in pseudo-languages for babble and sign language.
- Prefix-based speaking language selection, including default-language selection.
- Unknown spoken language scrambling using configured syllables while preserving words that match the listener's account name or nickname.
- Unknown sign language rendering as deterministic gesture-symbol text while preserving listener name words.
- Language grants from character class, class traits, extra traits, PlayerModelLib model, and PlayerModelLib model group.
- Optional removal of auto-granted languages when the source class, trait, or model changes.

Commands:

- `/addlang`, `/addlanguage`
- `/removelang`, `/removelanguage`, `/remlang`, `/remlanguage`
- `/listlang`, `/listlanguage`, `/listlanguages`
- `/adminaddlang`, `/adminaddlanguage`
- `/adminremovelang`, `/adminremovelanguage`
- `/adminlistlang`, `/adminlistlanguage`

Primary config areas:

- `EnableLanguageSystem`
- `ChangeOwnLanguagePermission`
- `ChangeOtherLanguagePermission`
- `MaxLanguagesPerPlayer`
- `SignLanguageRange`
- `RequireLineOfSightForSignLanguage`
- `Languages`
- `RemoveGrantedLanguagesOnChange`

## Nicknames And Nametags

Features:

- RP nicknames separate from Vintage Story account names.
- Nickname color support.
- Admin nickname and nickname-color assignment.
- Configurable nickname length limits and change permissions.
- Configurable nametag content and range.
- Optional custom nametag background and border colors.
- Optional player-selected nametag background and border colors, falling back to server defaults.
- Optional hide-unless-targeting nametags for other players; the local player's own nametag still
  follows vanilla first-person/third-person camera behavior.
- Multi-point line-of-sight gating for nametags when LOS is required.

Primary config areas:

- `DisableNicknames`
- `ProximityChatAllowPlayersToChangeNicknames`
- `ProximityChatAllowPlayersToChangeNicknameColors`
- `ChangeNicknameColorPermission`
- `BoldNicknames`
- `ApplyColorsToNicknames`
- `ApplyColorsToPlayerNames`
- `ShowNicknameInNametag`
- `ShowPlayerNameInNametag`
- `HideNametagUnlessTargeting`
- `NametagRenderRange`
- `NametagRequiresLineOfSight`
- `NametagBackgroundColor`
- `NametagBorderColor`
- `AllowPlayersToChangeNametagColors`
- `ChangeNametagColorPermission`
- `MinNicknameLength`
- `MaxNicknameLength`

## Map Player Visibility

Features:

- Optional The BASICs management of vanilla player map marker world config.
- Applies to both minimap and full world map because both use Vintage Story's player map marker tracking.
- Can hide other players completely with `MapHideOtherPlayers=true`.
- Can limit visible player marker range with `MapPlayerRenderDistance`; `-1` means unlimited.
- Forces vanilla `mapShowGroupPlayers=false` while managed, because The BASICs Proximity chat is a player group and same-group map visibility can otherwise reveal everyone.

Primary config areas:

- `ManageMapPlayerVisibility`
- `MapHideOtherPlayers`
- `MapPlayerRenderDistance`

## Client UI And Rendering

Features:

- Server config sync to clients after local player join.
- Safe client network send wrapper for early-join timing.
- Proximity chat tab persistence and default tab behavior.
- Prevention of unwanted chat tab auto-switching while in the proximity tab.
- Configurable overhead chat bubble modes: RP VTML text, vanilla plain text, or off.
- VTML-capable overhead speech bubbles when `OverheadChatBubbleMode=RpText`.
- Bubble styling for speech, emote, OOC, and environmental messages.
- Bubble scaling for yell and whisper.
- Multi-point line-of-sight gating for RP speech bubbles.
- Raycast-placed environmental bubbles at world positions.
- Typing indicators above other players with chat-open, composing, and actively-typing states.
- Typing indicator range and multi-point line-of-sight gating.
- Typing indicator display modes: icon, text, or both.
- Client-side nametag range/target sync.
- Debug/perf logging when `DebugMode=true`.

Primary config areas:

- `EnableTypingIndicator`
- `TypingIndicatorMaxRange`
- `TypingIndicatorTimeoutSeconds`
- `TypingIndicatorTextOverride`
- `TypingIndicatorDisplayMode`
- `OverheadChatBubbleMode`
- `DebugMode`
- `DisableRpOverheadBubbles` is deprecated and only used as a legacy fallback when `OverheadChatBubbleMode` is missing or empty.
- `OverrideSpeechBubblesWithRpText` is deprecated and ignored; use `OverheadChatBubbleMode=Vanilla` to fall back to vanilla plain-text bubbles or `OverheadChatBubbleMode=Off` to suppress overhead chat bubbles entirely.

## TPA

Features:

- `/tpa` request to teleport requester to target.
- `/tpahere` request to bring target to requester.
- Optional `tpa` privilege or default chat privilege.
- Optional temporal gear requirement.
- Gear consumption only after validation.
- Gear return on deny, timeout, clear, cancel, or rejoin-expired recovery.
- Optional cooldown in in-game hours.
- Optional timeout in real minutes.
- Multiple incoming request support.
- Request listing and cancel/clear flows.
- Teleport request and teleport particles.

Commands:

- `/tpa <player>`
- `/tpahere <player>`
- `/tpaccept [player]`
- `/tpdeny [player]`
- `/tpalist`
- `/tpallow <on|off>`
- `/cleartpa`
- `/tpacancel`

Primary config areas:

- `AllowPlayerTpa`
- `TpaRequestPrivilege`
- `TpaRequireTemporalGear`
- `TpaUseCooldown`
- `TpaCooldownInGameHours`
- `TpaUseTimeout`
- `TpaTimeoutMinutes`

## Player Stats

Tracked stats:

- Deaths.
- Player kills.
- NPC kills.
- Block breaks.
- Distance travelled.

Commands:

- `/playerstats [player]`
- `/pstats [player]`
- `/clearstats <player> [confirm]`
- `/clearstat <player> <statName> [confirm]`

Primary config areas:

- `PlayerStatSystem`
- `PlayerStatToggles`
- `PlayerStatClearPermission`
- `PlayerStatDistanceTravelledTimer`

## Save Notifications

Features:

- Announce server save start.
 - Announce save completion when enabled.
- Send as notification popups or chat lines.

Primary config areas:

- `SendServerSaveAnnouncement`
- `SendServerSaveFinishedAnnouncement`
- `ServerSaveAnnouncementAsNotification`
- `ServerSaveFinishedAsNotification`
- `TEXT_ServerSaveAnnouncement`
- `TEXT_ServerSaveFinished`

## Sleep Notifications

Features:

- Counts online players mounted on beds.
- Broadcasts when sleeping players cross `SleepNotificationThreshold`.
- Avoids spam while the count remains above the threshold.
- Does not notify for single-player or all-players-sleeping cases.

Primary config areas:

- `EnableSleepNotifications`
- `SleepNotificationThreshold`
- `TEXT_SleepNotification`

## Repair/Admin Utility

Command:

- `/setdurability <durability>` where durability is an absolute value (`250`) or percentage (`100%`).

Behavior:

- Requires root privilege.
- Requires an item in the active hotbar slot.
- Rejects blocks and non-durability items.
- Clamps over-max durability to the item's maximum.
- Rejects negative and invalid values with a clear error.
- Reports the result as current durability over maximum durability.

## Network Messages

Channel: `thebasics`.

Messages:

- `TheBasicsClientReadyMessage`: client to server, requests config after local join.
- `TheBasicsConfigMessage`: server to client, includes proximity group, config, and last selected group.
- `ChannelSelectedMessage`: client to server, persists selected chat tab.
- `ChatTypingStateMessage`: client to server and server to clients, synchronizes typing state.
- `ProximitySpeechMessage`: server to client, dispatches RPTTS text/gain/falloff.
- `ChatterSoundMessage`: server to clients, dispatches speaker entity, talk type, note count, volume, and pitch.
- `PlacedEnvironmentMessage`: server to clients, dispatches placed bubble position and text.

## Follow-Up Candidates

- Expand custom nested editors for any remaining variable-length config collections.
- Investigate a targeted decompiled Vintage Story API diff between the previous supported version and the current version before major compatibility releases.

## Chat formatting isolation

IsolateChatMessageFormatting defaults to true. Each message in the chat window keeps its own formatting scope, so an unfinished tag in a server announcement cannot change later messages. This covers all chat tabs and message sources.

Admins can change **Prevent chat formatting leaks** under **Client UX** in the config editor. Setting it to false restores vanilla history rendering for clients. Changes apply on the next chat update. Overhead bubbles and other UI text are unaffected.

Independent parsing can introduce a small spacing difference in multiline histories with empty entries. In the measured case this was one pixel at UI scale 1.
