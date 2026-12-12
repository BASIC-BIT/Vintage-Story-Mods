#nullable enable

using thebasics.Configs;
using thebasics.ModSystems.ProximityChat.Models;
using thebasics.Utilities;

namespace thebasics.ModSystems.ProximityChat;

/// <summary>
/// The engine-free parts of entity speech: the chat line, the bubble data string and the fade.
/// Kept apart from <see cref="RPProximityChatSystem.SendEntitySpeech"/> so they can be tested
/// without a running world.
/// </summary>
internal static class EntitySpeechFormatter
{
    /// <summary>The chat line, laid out like a player's speech in the same presentation mode.</summary>
    /// <remarks>
    /// Prose mode is built for player-typed lines that mix narration and quotes. An entity line is
    /// always pure speech, so it falls back to the standard "Name verb "text"" layout there.
    /// </remarks>
    public static string FormatLine(string formattedName, string verb, string formattedBody, string? presentationMode)
    {
        return ProximityChatPresentationModes.Normalize(presentationMode) switch
        {
            ProximityChatPresentationModes.SimpleSpeech => $"{formattedName}: {formattedBody}",
            ProximityChatPresentationModes.PlainProximity => $"{formattedName}: {formattedBody}",
            _ => $"{formattedName} {verb} {formattedBody}"
        };
    }

    /// <summary>
    /// How far toward unintelligible the line is for a listener, from 0 (clear) to 1. Null means
    /// no obfuscation: the listener is inside the clear range or the range is unlimited.
    /// </summary>
    public static double? ObfuscationFraction(double effectiveDistance, int obfuscationRange, int maxRange)
    {
        if (ModConfig.IsUnlimitedRange(maxRange) || effectiveDistance < obfuscationRange || maxRange <= obfuscationRange)
        {
            return null;
        }

        var fraction = (effectiveDistance - obfuscationRange) / (maxRange - obfuscationRange);
        return fraction > 1 ? 1 : fraction;
    }

    /// <summary>
    /// The <c>data</c> argument that makes the client's EntityShapeRenderer draw an overhead bubble
    /// on the speaking entity. Same format the player pipeline produces. Null when no bubble shows.
    /// </summary>
    public static string? BuildBubbleData(long entityId, string bubbleVtml, ProximityChatMode mode, string bubbleMode)
    {
        if (bubbleMode == OverheadChatBubbleModes.Off || entityId <= 0 || entityId > int.MaxValue)
        {
            return null;
        }

        if (bubbleMode == OverheadChatBubbleModes.Vanilla)
        {
            var plain = VtmlUtils.StripVtmlTags(bubbleVtml).Trim();
            return plain.Length == 0 ? null : $"from:{entityId},msg:{VtmlUtils.EscapeVtml(plain)}";
        }

        var text = (bubbleVtml ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return null;
        }

        var marker = mode switch
        {
            ProximityChatMode.Yell => "\u001fmode=yell",
            ProximityChatMode.Whisper => "\u001fmode=whisper",
            _ => string.Empty
        };
        return $"from:{entityId},msg{marker}:{VtmlUtils.EscapeVtml(text)}";
    }
}
