using Vintagestory.API.Client;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog
{
    private readonly Dictionary<string, ChangeTarget> draft = new(StringComparer.Ordinal);
    private string draftSelection = "";
    private float draftScroll;
    private UpdatePresentation? draftFailure;

    private bool AddToPlan(ChangeTarget selected)
    {
        if (Busy || draft.Count >= 12 && !draft.ContainsKey(selected.ModId)) return false;
        if (selected.Kind != "downgrade") return QueueChange(selected);

        confirmation?.Dispose();
        confirmation = new GuiDialogConfirm(capi,
            $"Trial an older release?\n\n{selected.Label}\n\nAn older mod can be incompatible with newer world or mod data.",
            ok => { if (ok && IsOpened() && !Busy) QueueChange(selected); });
        return confirmation.TryOpen();
    }

    private bool QueueChange(ChangeTarget selected)
    {
        draft[selected.ModId] = selected;
        draftSelection = selected.ModId;
        draftFailure = null;
        message = "Added to plan. Review all changes before arming.";
        Redraw();
        return true;
    }

    private Action? AddPlan(GuiComposer composer, double top, double width, double height)
    {
        top = AddText(composer, "Planned changes", CairoFont.WhiteMediumText().WithColor(Accent), 0, top, width, 41);
        if (draft.Count == 0)
        {
            AddText(composer, "Add an exact release from Installed or Browse ModDB.", CairoFont.WhiteSmallText(),
                0, top, width, 54);
            return null;
        }

        var rows = draft.Values.Select(item => new Row(item.ModId, $"{item.Label}  ·  {item.Kind}")).ToArray();
        var listHeight = Math.Clamp(height - top - 187, 66, Math.Min(302, rows.Length * 35 + 35));
        var restore = AddRows(composer, rows, draftSelection, id =>
        {
            draftSelection = id;
            focusAfterCompose = "plan-" + id;
            Redraw();
            return true;
        }, draftScroll, offset => draftScroll = offset, "plan-", top, width, listHeight);
        top += listHeight + 10;
        Button(composer, "Remove selected", RemoveFromPlan, 0, top, 121, "remove-plan");
        Button(composer, "Download and verify plan", PreparePlan, Math.Max(128, width - 189), top, 189, "prepare-plan");
        top += 42;
        if (draftFailure is not null)
            AddPresentation(composer, draftFailure, top, width, height);
        else
            AddText(composer, "The updater verifies ZIPs and checks the final dependency set. Arming is a separate step.",
                CairoFont.WhiteDetailText(), 0, top, width, 52);
        return restore;
    }

    private bool RemoveFromPlan()
    {
        if (!draft.Remove(draftSelection)) return false;
        draftSelection = draft.Keys.FirstOrDefault() ?? "";
        draftFailure = null;
        Redraw();
        return true;
    }

    private bool PreparePlan()
    {
        if (Busy || draft.Count == 0) return false;
        draftFailure = null;
        return send(new UpdateRequest { Action = "plan", Targets = draft.Values.ToArray() });
    }

    private void ClearPlan()
    {
        draft.Clear();
        draftSelection = "";
        draftScroll = 0;
        draftFailure = null;
    }
}
