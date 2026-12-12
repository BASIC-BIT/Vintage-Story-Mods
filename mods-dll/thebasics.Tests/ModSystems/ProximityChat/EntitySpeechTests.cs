using FluentAssertions;
using thebasics.Configs;
using thebasics.ModSystems.ProximityChat;
using thebasics.ModSystems.ProximityChat.Models;

namespace thebasics.Tests.ModSystems.ProximityChat;

public class EntitySpeechTests
{
    [Fact]
    public void SendEntitySpeech_WithoutASpeakerOrWorld_DeliversNothing()
    {
        var system = new RPProximityChatSystem();

        system.SendEntitySpeech(null!).Should().Be(0);
        system.SendEntitySpeech(new EntitySpeechRequest { Message = "Halt." }).Should().Be(0);
    }

    [Fact]
    public void SendEntitySpeech_IsPartOfThePublicApi()
    {
        ITheBasicsProximityChatApi api = new RPProximityChatSystem();

        api.SendEntitySpeech(new EntitySpeechRequest()).Should().Be(0);
    }

    [Theory]
    [InlineData(ProximityChatPresentationModes.StandardRoleplay, "Sir Aldric says \"Halt.\"")]
    [InlineData(ProximityChatPresentationModes.Prose, "Sir Aldric says \"Halt.\"")]
    [InlineData(ProximityChatPresentationModes.SimpleSpeech, "Sir Aldric: \"Halt.\"")]
    [InlineData(ProximityChatPresentationModes.PlainProximity, "Sir Aldric: \"Halt.\"")]
    [InlineData(null, "Sir Aldric says \"Halt.\"")]
    public void FormatLine_FollowsThePresentationMode(string? mode, string expected)
    {
        EntitySpeechFormatter.FormatLine("Sir Aldric", "says", "\"Halt.\"", mode).Should().Be(expected);
    }

    [Fact]
    public void ObfuscationFraction_IsNullInsideTheClearRange()
    {
        EntitySpeechFormatter.ObfuscationFraction(10, 20, 35).Should().BeNull();
    }

    [Fact]
    public void ObfuscationFraction_GrowsTowardTheEdgeAndCapsAtOne()
    {
        EntitySpeechFormatter.ObfuscationFraction(27.5, 20, 35).Should().BeApproximately(0.5, 1e-9);
        EntitySpeechFormatter.ObfuscationFraction(80, 20, 35).Should().Be(1);
    }

    [Fact]
    public void ObfuscationFraction_IsNullForUnlimitedOrDegenerateRanges()
    {
        EntitySpeechFormatter.ObfuscationFraction(500, 20, ModConfig.UnlimitedRange).Should().BeNull();
        EntitySpeechFormatter.ObfuscationFraction(30, 35, 35).Should().BeNull();
    }

    [Fact]
    public void BuildBubbleData_RpModeCarriesEscapedVtmlAndTheModeMarker()
    {
        var data = EntitySpeechFormatter.BuildBubbleData(42, "<i>Halt</i>", ProximityChatMode.Yell, OverheadChatBubbleModes.RpText);

        data.Should().Be("from:42,msg\u001fmode=yell:&lt;i&gt;Halt&lt;/i&gt;");
    }

    [Fact]
    public void BuildBubbleData_NormalModeHasNoMarker()
    {
        EntitySpeechFormatter.BuildBubbleData(42, "Halt", ProximityChatMode.Normal, OverheadChatBubbleModes.RpText)
            .Should().Be("from:42,msg:Halt");
    }

    [Fact]
    public void BuildBubbleData_VanillaModeStripsMarkup()
    {
        EntitySpeechFormatter.BuildBubbleData(42, "<i>Halt</i>", ProximityChatMode.Whisper, OverheadChatBubbleModes.Vanilla)
            .Should().Be("from:42,msg:Halt");
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-3L)]
    [InlineData(3_000_000_000L)]
    public void BuildBubbleData_RefusesIdsTheClientCannotMatch(long entityId)
    {
        EntitySpeechFormatter.BuildBubbleData(entityId, "Halt", ProximityChatMode.Normal, OverheadChatBubbleModes.RpText)
            .Should().BeNull();
    }

    [Fact]
    public void BuildBubbleData_OffModeOrEmptyTextShowsNoBubble()
    {
        EntitySpeechFormatter.BuildBubbleData(42, "Halt", ProximityChatMode.Normal, OverheadChatBubbleModes.Off).Should().BeNull();
        EntitySpeechFormatter.BuildBubbleData(42, "   ", ProximityChatMode.Normal, OverheadChatBubbleModes.RpText).Should().BeNull();
    }
}
