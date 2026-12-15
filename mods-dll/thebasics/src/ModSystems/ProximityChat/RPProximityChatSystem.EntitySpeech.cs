#nullable enable

using System;
using System.Linq;
using thebasics.Configs;
using thebasics.Extensions;
using thebasics.ModSystems.ProximityChat.Models;
using thebasics.ModSystems.ProximityChat.Transformers;
using thebasics.Utilities;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace thebasics.ModSystems.ProximityChat;

public partial class RPProximityChatSystem
{
    private readonly Random _entitySpeechRandom = new();

    /// <summary>Everything about one entity line that does not depend on who hears it.</summary>
    private sealed record EntitySpeechLine(
        Entity Speaker,
        string RawName,
        string? NameColor,
        string Message,
        string Verb,
        ProximityChatMode Mode,
        Language? Language,
        bool LanguageEnabled,
        int Range,
        int ObfuscationRange,
        int WallPenaltyBlocks,
        bool NeedsClearSoundPath,
        string PresentationMode,
        string BubbleMode)
    {
        public bool Unlimited => ModConfig.IsUnlimitedRange(Range);
    }

    /// <inheritdoc />
    public int SendEntitySpeech(EntitySpeechRequest request)
    {
        var line = PrepareEntitySpeech(request);
        if (line == null)
        {
            return 0;
        }

        var origin = line.Speaker.Pos.AsBlockPos;
        var delivered = 0;
        foreach (var player in API.World.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            if (!TryGetEntityListenerPenalty(line, origin, player, out var penalty))
            {
                continue;
            }

            var (chatLine, bubbleData) = RenderEntitySpeechFor(line, player, penalty);
            player.SendMessage(ProximityChatId, chatLine, EnumChatType.OthersMessage, bubbleData);
            delivered++;
        }

        API.Logger.Chat($"{line.RawName} {line.Verb} {line.Message}");
        return delivered;
    }

    private EntitySpeechLine? PrepareEntitySpeech(EntitySpeechRequest? request)
    {
        var speaker = request?.Speaker;
        if (request == null || speaker?.Pos == null || API?.World == null || Config == null ||
            string.IsNullOrWhiteSpace(request.Message) || Config.DisableRPChat)
        {
            return null;
        }

        var languageEnabled = Config.EnableLanguageSystem && LanguageSystem != null;
        if (!TryResolveEntitySpeechLanguage(request.Language, languageEnabled, out var lang))
        {
            return null;
        }

        var mode = request.Mode;
        var range = Config.GetModeDistance(mode);
        var unlimited = ModConfig.IsUnlimitedRange(range);
        var message = ChatHelper.EscapeMarkup(request.Message.Trim());
        var needsClearPath = !unlimited && Config.RequireClearSoundPathForSpeech != null &&
                             Config.RequireClearSoundPathForSpeech.TryGetValue(mode, out var required) && required;

        return new EntitySpeechLine(
            Speaker: speaker,
            RawName: string.IsNullOrWhiteSpace(request.SpeakerName) ? speaker.GetName() : request.SpeakerName,
            NameColor: request.SpeakerNameColor,
            Message: message,
            Verb: ChatHelper.GetProximityChatVerb(lang, mode, Config, message),
            Mode: mode,
            Language: lang,
            LanguageEnabled: languageEnabled,
            Range: range,
            ObfuscationRange: Config.GetModeObfuscationRange(mode),
            WallPenaltyBlocks: unlimited ? 0 : Math.Max(0, Config.SpeechOcclusionWallPenaltyBlocks),
            NeedsClearSoundPath: needsClearPath,
            PresentationMode: ProximityChatPresentationModes.Normalize(Config.ProximityChatPresentationMode),
            BubbleMode: request.ShowSpeechBubble
                ? OverheadChatBubbleModes.Normalize(Config.OverheadChatBubbleMode, Config.DisableRpOverheadBubbles)
                : OverheadChatBubbleModes.Off);
    }

    /// <summary>
    /// Resolves the requested language. An unknown name is logged and spoken without a language;
    /// sign language is refused, since its line-of-sight retry path is built around players.
    /// </summary>
    private bool TryResolveEntitySpeechLanguage(string? requested, bool languageEnabled, out Language? lang)
    {
        lang = null;
        if (!languageEnabled || string.IsNullOrWhiteSpace(requested))
        {
            return true;
        }

        lang = LanguageSystem.GetLangFromText(requested.Trim(), allowBabble: true, allowHidden: true);
        if (lang == null)
        {
            API.Logger.Warning($"[THEBASICS] Entity speech named unknown language '{requested}'; sent without a language.");
            return true;
        }

        return lang != LanguageSystem.SignLanguage;
    }

    /// <summary>
    /// Same range rules as player speech (Manhattan range, wall muffling as extra distance, optional
    /// clear sound path). Returns false when the player cannot hear the line at all.
    /// </summary>
    private bool TryGetEntityListenerPenalty(EntitySpeechLine line, Vintagestory.API.MathTools.BlockPos origin, IServerPlayer player, out int penalty)
    {
        penalty = 0;
        var listener = player.Entity;
        if (listener?.Pos == null)
        {
            return false;
        }

        if (line.Unlimited)
        {
            return true;
        }

        var distance = listener.Pos.AsBlockPos.ManhattanDistance(origin);
        if (distance >= line.Range)
        {
            return false;
        }

        if (line.WallPenaltyBlocks > 0)
        {
            penalty = VisibilityUtils.CountSoundOccluders(API.World, line.Speaker, listener) * line.WallPenaltyBlocks;
            if (distance + penalty >= line.Range)
            {
                return false;
            }
        }

        return !line.NeedsClearSoundPath ||
               VisibilityUtils.HasLineOfHearing(API.World, line.Speaker, listener, failOpen: false, useMultiPointTargets: true);
    }

    private (string ChatLine, string? BubbleData) RenderEntitySpeechFor(EntitySpeechLine line, IServerPlayer player, int penalty)
    {
        var body = line.Message;
        if (line.Language != null)
        {
            LanguageSystem.ProcessMessage(player, ref body, line.Language);
        }

        if (Config.EnableDistanceObfuscationSystem &&
            EntitySpeechFormatter.ObfuscationFraction(line.Speaker.Pos.DistanceTo(player.Entity.Pos) + penalty, line.ObfuscationRange, line.Range) is double fraction)
        {
            body = ChatHelper.ObfuscateOutsideMarkup(body, fraction, _entitySpeechRandom.NextDouble);
        }

        if (ProximityChatPresentationModes.UsesSpeechQuotes(line.PresentationMode))
        {
            body = ChatHelper.WrapSpeechQuotes(body, line.Language, Config, line.LanguageEnabled);
        }

        if (line.LanguageEnabled && line.Language != null)
        {
            body = ChatVisualPreferenceResolver.FormatLanguageText(body, line.Language, player);
        }

        var name = NameTransformer.FormatName(line.RawName, line.NameColor ?? string.Empty, true, Config,
            player.GetChatVisualPreferences().NicknameColorsEnabled);

        return (
            EntitySpeechFormatter.FormatLine(name, line.Verb, body, line.PresentationMode),
            EntitySpeechFormatter.BuildBubbleData(line.Speaker.EntityId, body, line.Mode, line.BubbleMode));
    }
}
