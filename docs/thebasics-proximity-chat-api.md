# The BASICs Proximity Chat API

The BASICs exposes a small public server-side API for mods that want to observe processed proximity chat without subscribing to vanilla chat events or duplicating The BASICs parsing rules.

## Access

```csharp
using thebasics.ModSystems.ProximityChat;

var proximityApi = api.ModLoader.GetModSystem<RPProximityChatSystem>() as ITheBasicsProximityChatApi;
if (proximityApi != null)
{
    proximityApi.ProximityChatMessageProcessed += OnTheBasicsProximityChatMessage;
}
```

## Event

`ProximityChatMessageProcessed` fires once for a proximity message that The BASICs accepted, logged, and delivered to at least one immediate or delayed recipient.

Event handlers are isolated: if one add-on throws, The BASICs logs the failure once and continues running the remaining handlers.

## Event Data

`ProximityChatMessageEventArgs` includes:

- `SendingPlayer`: the player who sent the message.
- `Recipients`: immediate recipients determined by The BASICs.
- `PendingRecipients`: delayed sign-language recipients waiting for line of sight.
- `GroupId`: the chat group The BASICs processed.
- `Kind`: speech, emote, environmental, placed environmental, local OOC, or global OOC.
- `ProcessedMessage`: sender-phase message after The BASICs parsing/sanitization.
- `RenderedMessage`: The BASICs' trusted VTML-formatted log/chat representation.
- `PlainTextMessage`: VTML-stripped text for non-VTML surfaces such as Discord/webhooks.
- `Mode`: proximity mode when one applies.
- `Language`: language metadata when one applies; otherwise `null`.
- `FromCommand`: whether the message originated from a The BASICs command path.

## Integration Guidance

Prefer this event over `ICoreServerAPI.Event.PlayerChat` when integrating with The BASICs proximity chat. The vanilla event sees the raw player input and can miss The BASICs' accepted/re-emitted proximity messages because The BASICs consumes the original chat event to preserve proximity privacy.

Do not mutate player chat state from this event. Treat it as an observation/relay hook for logging, Discord/webhook bridges, analytics, RP add-ons, and moderation tools.

Use `PlainTextMessage` for external services unless the destination understands Vintage Story VTML.

## Entity Speech

`SendEntitySpeech` lets a server-side mod make a non-player entity (an NPC, a trader, a scripted creature) speak aloud through proximity chat. Listeners get the same treatment as player speech: the mode's range, wall muffling, distance obfuscation, language scrambling for listeners who do not know the language, the configured speech verbs and presentation mode, and an overhead bubble on the entity.

```csharp
var proximityApi = api.ModLoader.GetModSystem<RPProximityChatSystem>() as ITheBasicsProximityChatApi;
var heard = proximityApi?.SendEntitySpeech(new EntitySpeechRequest
{
    Speaker = npcEntity,
    SpeakerName = "Sir Aldric",       // plain text, escaped; defaults to the entity's name
    SpeakerNameColor = "#c0a060",     // optional
    Message = "Halt! Who goes there?", // plain text, escaped
    Mode = ProximityChatMode.Yell,
    Language = "common",              // name or prefix; null for no language
}) ?? 0;
```

It returns how many players received the line. Notes:

- It does not raise `ProximityChatMessageProcessed`; that event describes player messages and carries a `SendingPlayer`.
- Sign language is refused (returns 0). An unknown language name is logged once per call and the line is sent without a language.
- The line is written to the server chat log as `Name verb text`.
- Mods that want a soft dependency can call it through reflection, so they still load when The BASICs is absent.
