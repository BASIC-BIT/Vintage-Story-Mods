using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace BasicModManager;

internal readonly record struct PausePanel(double X, double Y, double Width, double Height, bool Horizontal)
{
    // Logical units. Never move or cover the game's own menu, even when the GUI scale changes.
    internal static PausePanel? Place(double screenWidth, double screenHeight,
        double left, double top, double width, double height, bool both = false)
    {
        const double gap = 16, margin = 8;
        var sideHeight = both ? 136 : 92;
        if (width <= 0 || height <= 0 || screenHeight < sideHeight + 2 * margin) return null;
        var right = left + width;
        var sideWidth = Math.Min(220, Math.Floor(screenWidth - right - gap - margin));
        if (sideWidth >= 154)
            return new(right + gap, Math.Clamp(top, margin, screenHeight - sideHeight - margin), sideWidth, sideHeight, false);

        const double stripHeight = 54;
        if (screenWidth >= 320 && top >= stripHeight + margin + gap)
        {
            var stripWidth = Math.Min(both ? 482 : 370, screenWidth - 2 * margin);
            return new((screenWidth - stripWidth) / 2, top - gap - stripHeight, stripWidth, stripHeight, true);
        }
        return null;
    }
}

internal sealed class PauseMenu : IDisposable
{
    private const string PanelKey = "basicmodmanager-pause";
    private static PauseMenu? current;
    private readonly ICoreClientAPI api;
    private readonly Func<bool> available;
    private readonly Func<bool> allowed;
    private readonly Func<bool> openLocal;
    private readonly Func<bool> open;
    private readonly Harmony harmony = new("basicmodmanager.client.pausemenu");
    private readonly MethodInfo? target;
    private GuiDialog? menu;
    private GuiComposer? home;
    private PausePanel? position;
    private bool failed;

    internal PauseMenu(ICoreClientAPI api, Func<bool> available, Func<bool> allowed, Func<bool> open, Func<bool> openLocal)
    {
        this.api = api;
        this.available = available;
        this.allowed = allowed;
        this.openLocal = openLocal;
        this.open = open;
        var version = typeof(GameVersion).GetField(nameof(GameVersion.ShortGameVersion))?.GetRawConstantValue() as string;
        if (version != "1.22.7")
        {
            api.Logger.Warning("[BASIC Mod Manager] The pause menu panel supports only 1.22.7 and is hidden on {0}. Open My Mods with Ctrl+Shift+M and Server Mods with Ctrl+Shift+U, or the keys bound in Controls.", version ?? "an unknown version");
            return;
        }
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
            || !ReferenceEquals(stock.Api, api) || !available())
        {
            RemovePanel();
            return;
        }
        var bounds = stock.Bounds;
        var scale = GuiElement.scaled(1d);
        var layout = PausePanel.Place(api.Render.FrameWidth / scale, api.Render.FrameHeight / scale,
            bounds.renderX / scale, bounds.renderY / scale, bounds.OuterWidth / scale, bounds.OuterHeight / scale, allowed());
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
        bool OpenChoice(Func<bool> action)
        {
            if (dialog.SingleComposer != stock || !available() || !action()) return false;
            dialog.TryClose();
            return true;
        }
        dialog.Composers[PanelKey] = ComposePanel(api, panel,
            allowed() ? () => allowed() && OpenChoice(open) : null, () => OpenChoice(openLocal));
    }

    internal static GuiComposer ComposePanel(ICoreClientAPI api, PausePanel panel,
        Vintagestory.API.Common.ActionConsumable? server, Vintagestory.API.Common.ActionConsumable? local = null)
    {
        var both = server is not null && local is not null;
        var tight = panel.Horizontal && panel.Width < 400 && both;
        var labelWidth = both ? Math.Max(113, panel.Width * .32) : panel.Width * .5;
        var title = panel.Horizontal ? ElementBounds.Fixed(4, 17, labelWidth - 8, 22)
            : ElementBounds.Fixed(6, 12, panel.Width - 12, 23);
        var buttonWidth = (panel.Width - labelWidth - (both ? 14 : 8)) / (both ? 2 : 1);
        ElementBounds Button(int index) => panel.Horizontal
            ? ElementBounds.Fixed(labelWidth + index * (buttonWidth + 6), 9, buttonWidth, 36)
            : ElementBounds.Fixed(12, 40 + index * 44, panel.Width - 24, 38);
        var root = ElementBounds.Fixed(panel.X, panel.Y, panel.Width, panel.Height);
        var composer = api.Gui.CreateCompo(PanelKey, root);
        composer.AddShadedDialogBG(ElementBounds.Fixed(0, 0, panel.Width, panel.Height), withTitleBar: false)
            .AddStaticText("BASIC Mod Manager", CairoFont.WhiteSmallText().WithFontSize(tight ? 13 : 16).WithColor([1, .84, .56, 1]),
                EnumTextOrientation.Center, title);
        if (local is not null)
            composer.AddButton("My Mods", local, Button(0), CairoFont.ButtonText().WithFontSize(tight ? 14 : 18),
                EnumButtonStyle.Normal, "basicmodmanager-localmods");
        if (server is not null)
            composer.AddButton("Server Mods", server, Button(both ? 1 : 0), CairoFont.ButtonText().WithFontSize(tight ? 14 : 18),
                EnumButtonStyle.Normal, "basicmodmanager-servermods");
        return composer.Compose(focusFirstElement: false);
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
        api.Logger.Warning("[BASIC Mod Manager] Pause panel unavailable: {0}", error.GetBaseException().Message);
    }

    internal bool IsOpen => menu?.IsOpened() == true;

    internal void AccessChanged()
    {
        RemovePanel();
    }

    public void Dispose()
    {
        if (current != this) return;
        current = null;
        RemovePanel();
        if (target is not null) harmony.Unpatch(target, HarmonyPatchType.Prefix, harmony.Id);
    }
}
