using System;
using thebasics.ModSystems.ProximityChat.Models;
using thebasics.ModSystems.ProximityChat.Semantics;

namespace thebasics.ModSystems.ProximityChat;

public interface ITheBasicsProximityChatApi
{
    /// <summary>
    /// Fired once for a proximity message that The BASICs accepted, logged, and delivered
    /// to at least one immediate or delayed recipient.
    /// </summary>
    event EventHandler<ProximityChatMessageEventArgs> ProximityChatMessageProcessed;

    /// <summary>
    /// The chat group The BASICs currently uses for proximity chat.
    /// </summary>
    int ProximityChatGroupId { get; }

    /// <summary>
    /// Registers an optional embedding provider used for semantic language-learning features.
    /// </summary>
    bool RegisterSemanticEmbeddingProvider(ITheBasicsSemanticEmbeddingProvider provider);

    /// <summary>
    /// Human-readable semantic provider status for diagnostics.
    /// </summary>
    string SemanticEmbeddingProviderStatus { get; }

    /// <summary>
    /// Speaks a line aloud from a non-player entity. Players in range receive it in the proximity
    /// chat group with the server's range, wall muffling, distance obfuscation, language scrambling,
    /// speech verbs and overhead bubble rules, the same as a player saying it.
    /// Server side only. Does not raise <see cref="ProximityChatMessageProcessed"/>, which describes
    /// player messages. Returns how many players received the line; 0 when the request is invalid,
    /// proximity chat is unavailable, or nobody was in range.
    /// </summary>
    int SendEntitySpeech(EntitySpeechRequest request);
}
