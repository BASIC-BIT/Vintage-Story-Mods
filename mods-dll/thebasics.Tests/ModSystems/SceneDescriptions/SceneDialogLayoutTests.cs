using TheBasics.GuiPreview;
using thebasics.ModSystems.SceneDescriptions;
using thebasics.Tests.GuiPreview;
using thebasics.ModSystems.ChatUiSystem;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace thebasics.Tests.ModSystems.SceneDescriptions;

[Collection("Standalone GUI")]
public class SceneDialogLayoutTests
{
    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void FancyTogglesPreserveSaveValuesAndRespectLockedMarkers(bool locked)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!,
            Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1280, 720, 1.25);
        SceneDescriptionData? saved = null;
        using var dialog = new SceneDescriptionDialog(host.Api,
            new SceneDescriptionData
            {
                Title = "Watchtower",
                Display = SceneDescriptionDisplay.AlwaysNearby,
                LockItemCode = locked ? "ui" : "",
                IdleBobbing = false,
                ShowBase = false,
                ShowBodyInBubble = false
            },
            true, (value, _) => saved = value, () => { }, () => { }, () => { }, _ => { });
        dialog.TryOpen();
        host.RenderGuiDialog(dialog, 0);
        foreach (var key in new[] { "unlimited", "textunlimited", "bobbing", "showbody", "showbase" })
        {
            var toggle = Assert.IsType<GuiElementSetupToggle>(dialog.SingleComposer[key]);
            Assert.Equal(!locked, toggle.Enabled);
            toggle.OnFocusGained();
            toggle.OnKeyDown(host.Api, new KeyEvent { KeyCode = (int)GlKeys.Space });
            Assert.Equal(!locked, toggle.Value);
            Assert.InRange(toggle.Bounds.absY, 0, 720 - toggle.Bounds.OuterHeight);
        }
        Assert.False(dialog.SingleComposer.GetNumberInput("distance").Enabled);
        if (!locked)
        {
            dialog.SingleComposer.FocusElement(dialog.SingleComposer["save"].TabIndex);
            dialog.SingleComposer.OnKeyDown(new KeyEvent { KeyCode = (int)GlKeys.Enter }, true);
            Assert.NotNull(saved);
            Assert.True(saved.UnlimitedIconDistance && saved.UnlimitedTextDistance && saved.IdleBobbing && saved.ShowBodyInBubble && saved.ShowBase);
        }
        Assert.Empty(host.UnsupportedCalls);
    }

    [VisualTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public void NearbyPanelShowsEditForBothRowsAndEnablesPickupForUnlockedRows(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!,
            Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1280, 720, scale);
        var rows = new List<SceneNearbyRow>
        {
            new() { Title = "Watchtower", X = -2, Distance = 2f },
            new() { Title = "Buried clue", X = 4, Distance = 4f, Locked = true }
        };
        using var dialog = new SceneNearbyDialog(host.Api, new SceneNearbyResult { Rows = rows }, _ => { });
        dialog.TryOpen();
        host.RenderGuiDialog(dialog, 0);

        Assert.True(dialog.SingleComposer.GetButton("edit-0").Enabled);
        Assert.True(dialog.SingleComposer.GetButton("edit-1").Enabled);
        Assert.True(dialog.SingleComposer.GetButton("pickup-0").Enabled);
        Assert.False(dialog.SingleComposer.GetButton("pickup-1").Enabled);
        Assert.Null(dialog.SingleComposer.GetElement("show-all"));
        Assert.Null(dialog.SingleComposer.GetElement("owner-0"));
        Assert.Empty(host.UnsupportedCalls);
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdminToggleSendsTheNewFilterForTheOpenSnapshot(bool showAll)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!,
            Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1280, 720, 1.25);
        SceneNearbyRequest? sent = null;
        var rows = new List<SceneNearbyRow>
        {
            new() { Title = "Watchtower", OwnerName = "Arden" },
            new() { Title = "Legacy marker" },
            new() { Title = "Bridge", OwnerName = "Pip" },
            new() { Title = "Cave", OwnerName = "Keek" },
            new() { Title = "Door", OwnerName = "Rowan" }
        };
        using var dialog = new SceneNearbyDialog(host.Api,
            new SceneNearbyResult { CanShowAll = true, ShowAll = showAll, Snapshot = 42, Rows = rows }, request => sent = request);
        dialog.TryOpen();
        host.RenderGuiDialog(dialog, 0);
        var toggle = Assert.IsType<GuiElementSetupToggle>(dialog.SingleComposer["show-all"]);

        Assert.Equal(showAll, toggle.Value);
        for (var index = 0; index < 4; index++)
            Assert.Equal(showAll, dialog.SingleComposer.GetElement("owner-" + index) is GuiElementStaticText);
        Assert.Null(dialog.SingleComposer.GetElement("owner-4"));
        toggle.OnFocusGained();
        toggle.OnKeyDown(host.Api, new KeyEvent { KeyCode = (int)GlKeys.Space });
        Assert.NotNull(sent);
        Assert.Equal(SceneNearbyAction.SetFilter, sent.Action);
        Assert.Equal(42, sent.Snapshot);
        Assert.Equal(!showAll, sent.ShowAll);
        toggle.SetValue(showAll);
        sent = null;
        var x = (int)toggle.Bounds.absX + 18;
        var y = (int)(toggle.Bounds.absY + toggle.Bounds.OuterHeight / 2);
        toggle.OnMouseDownOnElement(host.Api, new MouseEvent(x, y, EnumMouseButton.Left, 0));
        toggle.OnMouseUp(host.Api, new MouseEvent(x, y, EnumMouseButton.Left, 0));
        Assert.NotNull(sent);
        Assert.Equal(!showAll, sent.ShowAll);
        Assert.Empty(host.UnsupportedCalls);
    }

    [VisualTheory]
    [InlineData(1.0, false)]
    [InlineData(1.25, false)]
    [InlineData(1.0, true)]
    [InlineData(1.25, true)]
    public void SmallViewportKeepsTitleFooterAndNearbyControlsOnScreen(double scale, bool nearby)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!,
            Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1280, 720, scale);
        using var dialog = new SceneDescriptionDialog(host.Api,
            new SceneDescriptionData { Title = "Watchtower", Body = "Wind whistles.", Display = nearby ? SceneDescriptionDisplay.AlwaysNearby : SceneDescriptionDisplay.WhenTargeted },
            true, (_, _) => { }, () => { }, () => { }, () => { }, _ => { });
        dialog.TryOpen();
        host.RenderGuiDialog(dialog, 0);
        Assert.True(dialog.SingleComposer.Bounds.absY >= 0);
        foreach (var key in new[] { "title", "body", "size", "bobbing", "save", "color-custom" })
        {
            var bounds = dialog.SingleComposer[key].Bounds;
            Assert.InRange(bounds.absY, 0, 719);
            Assert.True(bounds.absY + bounds.OuterHeight <= 720, key);
        }
        if (nearby)
        {
            var bounds = dialog.SingleComposer["textdistance"].Bounds;
            Assert.True(bounds.absY + bounds.OuterHeight <= dialog.SingleComposer["height"].Bounds.absY);
        }
        Assert.Empty(host.UnsupportedCalls);
    }
}

