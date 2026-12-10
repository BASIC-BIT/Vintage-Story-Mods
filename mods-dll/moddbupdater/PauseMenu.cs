using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace ModDbUpdater;

internal sealed class PauseMenu : IDisposable
{
    private static readonly MethodInfo AddDisconnect = AccessTools.Method(typeof(GuiComposerHelpers),
        nameof(GuiComposerHelpers.AddButton),
        [typeof(GuiComposer), typeof(string), typeof(ActionConsumable), typeof(ElementBounds),
            typeof(EnumButtonStyle), typeof(string)]);
    private static PauseMenu? current;
    private readonly ICoreClientAPI api;
    private readonly Func<bool> allowed;
    private readonly Func<bool> open;
    private readonly Harmony harmony = new("moddbupdater.client.pausemenu");
    private readonly MethodInfo? target;
    private GuiDialog? menu;
    private GuiComposer? home;

    internal PauseMenu(ICoreClientAPI api, Func<bool> allowed, Func<bool> open)
    {
        this.api = api;
        this.allowed = allowed;
        this.open = open;
        // This hook was verified against the stock 1.22.7 client. Other builds keep the shortcut.
        var version = typeof(GameVersion).GetField(nameof(GameVersion.ShortGameVersion))?.GetRawConstantValue() as string;
        if (version != "1.22.7") return;
        var menu = AccessTools.TypeByName("Vintagestory.Client.NoObf.GuiDialogEscapeMenu");
        if (menu is null) return;
        target = AccessTools.DeclaredMethod(menu, "EscapeMenuHome", Type.EmptyTypes);
        if (target is null) return;
        try
        {
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(PauseMenu), nameof(InsertServerMods)));
            current = this;
        }
        catch (Exception ex)
        {
            api.Logger.Warning("[ModDB Updater] Pause-menu shortcut unavailable: {0}", ex.GetBaseException().Message);
        }
    }

    private static IEnumerable<CodeInstruction> InsertServerMods(IEnumerable<CodeInstruction> input)
    {
        var instructions = input.ToList();
        // The home menu ends with AddButton(Disconnect), EndChildElements(), Compose().
        var endChildren = AccessTools.Method(typeof(GuiComposer), nameof(GuiComposer.EndChildElements));
        var compose = AccessTools.Method(typeof(GuiComposer), nameof(GuiComposer.Compose), [typeof(bool)]);
        var matches = Enumerable.Range(0, Math.Max(0, instructions.Count - 3)).Where(i =>
            instructions[i].Calls(AddDisconnect) && instructions[i + 1].Calls(endChildren)
            && instructions[i + 2].opcode == OpCodes.Ldc_I4_0 && instructions[i + 3].Calls(compose)).ToArray();
        if (matches.Length == 1)
        {
            instructions[matches[0]].opcode = OpCodes.Call;
            instructions[matches[0]].operand = AccessTools.Method(typeof(PauseMenu), nameof(AddMenuButtons));
        }
        return instructions;
    }

    private static GuiComposer AddMenuButtons(GuiComposer composer, string text, ActionConsumable disconnect,
        ElementBounds disconnectBounds, EnumButtonStyle style, string key)
    {
        if (current is { } integration && ReferenceEquals(integration.api, composer.Api)
            && !integration.api.IsSinglePlayer && disconnect.Target is GuiDialog menu)
        {
            integration.menu = menu;
            integration.home = composer;
            if (!integration.allowed()) return composer.AddButton(text, disconnect, disconnectBounds, style, key);
            var bounds = ElementStdBounds.MenuButton(0).WithFixedWidth(disconnectBounds.fixedWidth);
            bounds.fixedY = disconnectBounds.fixedY - 40;
            composer.AddButton("Server Mods", () =>
            {
                if (!integration.allowed() || !integration.open()) return false;
                menu.TryClose();
                return true;
            }, bounds, style, "moddbupdater-servermods");
        }
        return composer.AddButton(text, disconnect, disconnectBounds, style, key);
    }

    internal void AccessChanged()
    {
        if (menu is { } shown && shown.IsOpened() && shown.SingleComposer == home)
            target?.Invoke(shown, null);
    }

    public void Dispose()
    {
        if (current != this) return;
        current = null;
        if (target is not null) harmony.Unpatch(target, HarmonyPatchType.Transpiler, harmony.Id);
    }
}
