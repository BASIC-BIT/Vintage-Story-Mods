using System;
using thebasics.ModSystems.ChatUiSystem;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace thebasics.ModSystems.SceneDescriptions;

internal sealed class SceneNearbyDialog : GuiDialog
{
    private readonly SceneNearbyResult _result;
    private readonly Action<SceneNearbyRequest> _send;
    private int _page;
    private GuiDialogConfirm _confirm;

    internal SceneNearbyDialog(ICoreClientAPI api, SceneNearbyResult result, Action<SceneNearbyRequest> send) : base(api)
    {
        _result = result;
        _send = send;
        Compose();
    }

    public override string ToggleKeyCombinationCode => null;
    public override bool UnregisterOnClose => true;
    public override bool PrefersUngrabbedMouse => true;
    public override bool DisableMouseGrab => true;

    private void Compose()
    {
        const double width = 520;
        const double footer = 340;
        var pageSize = _result.ShowAll ? 4 : 5;
        var rowHeight = _result.ShowAll ? 68 : 55;
        SingleComposer?.Dispose();
        var area = ElementBounds.Fixed(0, 0, width, footer + 36).WithFixedPadding(GuiStyle.ElementToDialogPadding);
        var composer = capi.Gui.CreateCompo("thebasics-scene-nearby", ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterMiddle))
            .AddShadedDialogBG(area)
            .AddDialogTitleBar(Lang.Get("thebasics:scene-nearby"),
                () => capi.Event.EnqueueMainThreadTask(() => TryClose(), "thebasics-scene-nearby-close"))
            .BeginChildElements(area);
        if (_result.Rows.Count == 0)
            Text(composer, Lang.Get("thebasics:scene-nearby-empty"), 44, width);

        var end = Math.Min((_page + 1) * pageSize, _result.Rows.Count);
        for (var index = _page * pageSize; index < end; index++)
        {
            var row = _result.Rows[index];
            var selected = index;
            var y = 42 + (index % pageSize) * rowHeight;
            var title = Title(row);
            Text(composer, Shorten(title), y, 302);
            Text(composer, Lang.Get("thebasics:scene-nearby-position", row.X, row.Y, row.Z, row.Distance)
                + (row.Locked ? " · " + Lang.Get("thebasics:scene-nearby-locked") : ""), y + 23, 302);
            if (_result.ShowAll)
            {
                var owner = string.IsNullOrWhiteSpace(row.OwnerName)
                    ? Lang.Get("thebasics:scene-nearby-owner-unknown")
                    : Shorten(SingleLine(row.OwnerName));
                Text(composer, Lang.Get("thebasics:scene-nearby-owner", owner), y + 43, 302, "owner-" + index);
            }
            composer.AddSmallButton(Lang.Get("thebasics:scene-nearby-edit"), () => Edit(selected),
                ElementBounds.Fixed(310, y + 5, 85, 30), key: "edit-" + index);
            composer.AddSmallButton(Lang.Get("thebasics:scene-nearby-pick-up"), () => ConfirmPickUp(selected, row),
                ElementBounds.Fixed(405, y + 5, 115, 30), key: "pickup-" + index);
            composer.GetButton("pickup-" + index).Enabled = !row.Locked;
        }
        if (_result.Truncated) Text(composer, Lang.Get("thebasics:scene-nearby-truncated"), 318, width);
        if (_page > 0) composer.AddSmallButton(Lang.Get("thebasics:scene-nearby-previous"), () => ChangePage(-1), ElementBounds.Fixed(0, footer, 105, 30));
        if (end < _result.Rows.Count) composer.AddSmallButton(Lang.Get("thebasics:scene-nearby-next"), () => ChangePage(1), ElementBounds.Fixed(115, footer, 105, 30));
        if (_result.CanShowAll)
        {
            composer.AddInteractiveElement(new GuiElementSetupToggle(capi, _result.ShowAll,
                showAll =>
                {
                    ((GuiElementSetupToggle)composer["show-all"]).SetValue(_result.ShowAll);
                    Send(SceneNearbyAction.SetFilter, showAll: showAll);
                }, ElementBounds.Fixed(width - 280, footer - 3, 280, 36))
            {
                Caption = Lang.Get("thebasics:scene-nearby-show-all")
            }, "show-all");
        }
        SingleComposer = composer.EndChildElements().Compose();
    }

    private void Send(SceneNearbyAction action, int row = 0, bool showAll = false) =>
        _send(new SceneNearbyRequest { Action = action, Snapshot = _result.Snapshot, Row = row, ShowAll = showAll });

    private static void Text(GuiComposer composer, string text, double y, double width, string key = null) =>
        composer.AddStaticText(text, CairoFont.WhiteSmallText().WithFontSize(14), ElementBounds.Fixed(0, y, width, 21), key);

    private static string Title(SceneNearbyRow row) =>
        string.IsNullOrWhiteSpace(row.Title) ? Lang.Get("thebasics:scene-nearby-untitled") : SingleLine(row.Title);

    private static string SingleLine(string text) => text.Replace('\n', ' ').Replace('\r', ' ');

    private static string Shorten(string text) =>
        text.Length > 40 ? SceneDescriptionData.TruncateToCodeUnits(text, 40) + "…" : text;

    private bool ChangePage(int delta)
    {
        capi.Event.EnqueueMainThreadTask(() =>
        {
            if (!IsOpened()) return;
            _page += delta;
            Compose();
        }, "thebasics-scene-nearby-page");
        return true;
    }

    private bool Edit(int index)
    {
        capi.Event.EnqueueMainThreadTask(() =>
        {
            if (IsOpened() && TryClose()) Send(SceneNearbyAction.Edit, index);
        }, "thebasics-scene-nearby-edit");
        return true;
    }

    private bool ConfirmPickUp(int index, SceneNearbyRow row)
    {
        if (_confirm?.IsOpened() == true) return false;
        _confirm = new GuiDialogConfirm(capi, Lang.Get("thebasics:scene-nearby-confirm", Title(row), row.X, row.Y, row.Z),
            confirmed =>
            {
                _confirm = null;
                if (confirmed && IsOpened()) Send(SceneNearbyAction.PickUp, index);
            });
        return _confirm.TryOpen();
    }

    public override void OnGuiClosed()
    {
        _confirm?.TryClose();
        _confirm = null;
        base.OnGuiClosed();
        capi.Event.EnqueueMainThreadTask(Dispose, "thebasics-scene-nearby-dispose");
    }
}
