using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace thebasics.ModSystems.ChatUiSystem;

public class CharacterSheetMessageDialog : GuiDialog
{
    private readonly string _message;

    public CharacterSheetMessageDialog(ICoreClientAPI capi, string message) : base(capi)
    {
        _message = message;
        ComposeDialog();
    }

    public override string ToggleKeyCombinationCode => null;

    public override double DrawOrder => 2;

    private void ComposeDialog()
    {
        SingleComposer?.Dispose();

        const double width = 360;
        var font = CairoFont.WhiteSmallText();
        var scale = RuntimeEnv.GUIScale;
        var textHeight = System.Math.Max(30, new TextDrawUtil().GetMultilineTextHeight(font, _message, width * scale) / scale + 6);
        var textBounds = ElementBounds.Fixed(0, 32, width, textHeight);
        var buttonBounds = ElementBounds.Fixed((width - 120) / 2, 32 + textHeight + 14, 120, 30);
        var bodyBounds = ElementBounds.Fixed(0, 0, width, buttonBounds.fixedY + 54).WithFixedPadding(GuiStyle.ElementToDialogPadding);
        var dialogBounds = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterMiddle);

        SingleComposer = capi.Gui.CreateCompo("thebasics-character-sheet-message", dialogBounds)
            .AddShadedDialogBG(bodyBounds)
            .AddDialogTitleBar(Lang.Get("thebasics:charsheet-gui-title"), OnTitleBarCloseClicked)
            .BeginChildElements(bodyBounds)
            .AddStaticText(_message, font, EnumTextOrientation.Center, textBounds)
            .AddSmallButton(Lang.Get("OK"), OnOk, buttonBounds)
            .EndChildElements()
            .Compose();
    }

    private bool OnOk()
    {
        TryClose();
        return true;
    }

    private void OnTitleBarCloseClicked()
    {
        TryClose();
    }
}
