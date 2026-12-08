using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace AgentControl;

internal sealed class AgentControlHud : HudElement
{
    private string _text = string.Empty;

    public AgentControlHud(ICoreClientAPI api) : base(api)
    {
        var textBounds = ElementBounds.Fixed(EnumDialogArea.None, 0, 0, 230, 102);
        var backgroundBounds = textBounds.ForkBoundingParent(5, 5, 5, 5);
        var bounds = ElementStdBounds.AutosizedMainDialog
            .WithAlignment(EnumDialogArea.LeftTop)
            .WithFixedAlignmentOffset(GuiStyle.DialogToScreenPadding, GuiStyle.DialogToScreenPadding + 70);
        SingleComposer = api.Gui.CreateCompo("agentcontrolhud", bounds)
            .AddGameOverlay(backgroundBounds)
            .AddDynamicText("", CairoFont.WhiteSmallishText(), textBounds, "text")
            .Compose();
    }

    public override string? ToggleKeyCombinationCode => null;

    public void SetState(bool enabled, bool active, bool mutationGranted, bool cursorIsolated)
    {
        if (!enabled && !cursorIsolated)
        {
            if (IsOpened())
            {
                TryClose();
            }
            return;
        }

        var text = enabled
            ? $"AGENT CONTROL: {(active ? "ACTIVE" : "READY")}\nMUTATION: {(mutationGranted ? "GRANTED" : "DENIED")}\nCancel work: Ctrl+Alt+F9\nDisable: Ctrl+Alt+F8"
            : "AGENT CONTROL: STARTING\nRelease cursor: Ctrl+Alt+F9";
        if (cursorIsolated)
            text += "\nCURSOR: ISOLATED";
        if (text != _text)
        {
            _text = text;
            SingleComposer.GetDynamicText("text").SetNewText(_text);
        }
        if (!IsOpened())
        {
            TryOpen();
        }
    }
}
