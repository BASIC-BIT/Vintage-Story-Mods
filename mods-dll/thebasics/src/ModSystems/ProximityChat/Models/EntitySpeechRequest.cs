#nullable enable

using Vintagestory.API.Common.Entities;

namespace thebasics.ModSystems.ProximityChat.Models;

/// <summary>
/// A line spoken aloud by a non-player entity (an NPC, a trader, a scripted creature) through
/// The BASICs proximity chat. See <see cref="ITheBasicsProximityChatApi.SendEntitySpeech"/>.
/// </summary>
public sealed class EntitySpeechRequest
{
    /// <summary>The speaking entity. Range, wall muffling and the overhead bubble are measured from it.</summary>
    public Entity? Speaker { get; init; }

    /// <summary>
    /// Name shown in chat. Plain text: it is escaped before display. When empty, the entity's own
    /// display name is used.
    /// </summary>
    public string? SpeakerName { get; init; }

    /// <summary>Optional name colour as a hex string such as <c>#c0a060</c>. Ignored when a recipient turned name colours off.</summary>
    public string? SpeakerNameColor { get; init; }

    /// <summary>The spoken text. Plain text: it is escaped before display.</summary>
    public string? Message { get; init; }

    /// <summary>Normal, whisper or yell. Selects the range, the obfuscation range and the verb list from the server config.</summary>
    public ProximityChatMode Mode { get; init; } = ProximityChatMode.Normal;

    /// <summary>
    /// Name or prefix of a configured language, such as <c>common</c> or <c>c</c>. Listeners who do
    /// not know it read scrambled text, exactly as with player speech. Null speaks without a language.
    /// Sign language is refused: an entity has no hands for the line-of-sight retry path.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>Whether to show the overhead speech bubble on the entity (subject to the server's bubble mode).</summary>
    public bool ShowSpeechBubble { get; init; } = true;
}
