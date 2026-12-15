using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace ModDbUpdater;

internal readonly record struct PausePanel(double X, double Y, double Width, double Height, bool Horizontal)
{
    // Logical units. Never move or cover the game's own menu, even when the GUI scale changes.
    internal static PausePanel? Place(double screenWidth, double screenHeight,
        double left, double top, double width, double height)
    {
        const double gap = 16, margin = 8, sideHeight = 92;
        if (width <= 0 || height <= 0 || screenHeight < sideHeight + 2 * margin) return null;
        var right = left + width;
        var sideWidth = Math.Min(220, Math.Floor(screenWidth - right - gap - margin));
        if (sideWidth >= 154)
            return new(right + gap, Math.Clamp(top, margin, screenHeight - sideHeight - margin), sideWidth, sideHeight, false);

        const double stripHeight = 54;
        if (screenWidth >= 320 && top >= stripHeight + margin + gap)
        {
            var stripWidth = Math.Min(370, screenWidth - 2 * margin);
            return new((screenWidth - stripWidth) / 2, top - gap - stripHeight, stripWidth, stripHeight, true);
        }
        return null;
    }
}

internal sealed class PauseMenu : IDisposable
{
    private const string PanelKey = "moddbupdater-pause";
    private static PauseMenu? current;
    private readonly ICoreClientAPI api;
    private readonly Func<bool> allowed;
    private readonly Func<bool> open;
    private readonly Harmony harmony = new("moddbupdater.client.pausemenu");
    private readonly MethodInfo? target;
    private GuiDialog? menu;
    private GuiComposer? home;
    private PausePanel? position;
    private bool failed;

    internal PauseMenu(ICoreClientAPI api, Func<bool> allowed, Func<bool> open)
    {
        this.api = api;
        this.allowed = allowed;
        this.open = open;
        var version = typeof(GameVersion).GetField(nameof(GameVersion.ShortGameVersion))?.GetRawConstantValue() as string;
        if (version != "1.22.7") return;
        var type = AccessTools.TypeByName("Vintagestory.Client.NoObf.GuiDialogEscapeMenu");
        if (type is null) return;
        target = AccessTools.DeclaredMethod(type, nameof(GuiDialog.OnRenderGUI), [typeof(float)]);
        if (target is null) return;
        try
        {
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(PauseMenu), nameof(BeforeRender)));
            current = this;
        }
        catch (Exception ex) { DisablePanel(ex); }
    }

    // The game uses the same dialog for Settings and confirmation. A second composer participates
    // in the dialog's input routing, without replacing any button, callback or bounds on the first.
    private static void BeforeRender(GuiDialog __instance)
    {
        if (current is not { failed: false } integration) return;
        try { integration.Sync(__instance); }
        catch (Exception ex) { integration.DisablePanel(ex); }
    }

    private void Sync(GuiDialog dialog)
    {
        if (dialog.SingleComposer is not { DialogName: "escapemenu" } stock
            || !ReferenceEquals(stock.Api, api) || api.IsSinglePlayer || !allowed())
        {
            RemovePanel();
            return;
        }
        var bounds = stock.Bounds;
        var scale = GuiElement.scaled(1d);
        var layout = PausePanel.Place(api.Render.FrameWidth / scale, api.Render.FrameHeight / scale,
            bounds.renderX / scale, bounds.renderY / scale, bounds.OuterWidth / scale, bounds.OuterHeight / scale);
        if (layout is not { } panel)
        {
            RemovePanel();
            return;
        }
        if (ReferenceEquals(home, stock) && position == panel && dialog.Composers[PanelKey] is not null) return;
        RemovePanel();
        menu = dialog;
        home = stock;
        position = panel;
        dialog.Composers[PanelKey] = ComposePanel(api, panel, () =>
        {
            if (dialog.SingleComposer != stock || !allowed() || !open()) return false;
            dialog.TryClose();
            return true;
        });
    }

    internal static GuiComposer ComposePanel(ICoreClientAPI api, PausePanel panel, Vintagestory.API.Common.ActionConsumable open)
    {
        var title = panel.Horizontal ? ElementBounds.Fixed(10, 17, panel.Width * .5 - 16, 22)
            : ElementBounds.Fixed(6, 12, panel.Width - 12, 23);
        var button = panel.Horizontal ? ElementBounds.Fixed(panel.Width * .5, 9, panel.Width * .5 - 10, 36)
            : ElementBounds.Fixed(12, 40, panel.Width - 24, 38);
        var root = ElementBounds.Fixed(panel.X, panel.Y, panel.Width, panel.Height);
        var composer = api.Gui.CreateCompo(PanelKey, root);
        return composer.AddShadedDialogBG(ElementBounds.Fixed(0, 0, panel.Width, panel.Height), withTitleBar: false)
            .AddStaticText("ModDB Updater", CairoFont.WhiteSmallText().WithFontSize(16).WithColor([1, .84, .56, 1]),
                EnumTextOrientation.Center, title)
            .AddButton("Server Mods", open, button, CairoFont.ButtonText().WithFontSize(18), EnumButtonStyle.Normal, "moddbupdater-servermods")
            .Compose(focusFirstElement: false);
    }

    private void RemovePanel()
    {
        if (menu?.Composers[PanelKey] is { } panel)
        {
            menu.Composers.Remove(PanelKey);
            panel.Dispose();
        }
        menu = null;
        home = null;
        position = null;
    }

    private void DisablePanel(Exception error)
    {
        failed = true;
        RemovePanel();
        api.Logger.Warning("[ModDB Updater] Pause panel unavailable: {0}", error.GetBaseException().Message);
    }

    internal void AccessChanged()
    {
        if (!allowed()) RemovePanel();
    }

    public void Dispose()
    {
        if (current != this) return;
        current = null;
        RemovePanel();
        if (target is not null) harmony.Unpatch(target, HarmonyPatchType.Prefix, harmony.Id);
    }
}
