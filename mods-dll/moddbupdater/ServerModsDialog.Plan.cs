using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog
{
    private readonly Dictionary<string, ChangeTarget> draft = new(StringComparer.Ordinal);
    private string draftSelection = "";
    private float draftScroll;
    private UpdatePresentation? draftFailure;
    private ChangeTarget? removed;

    private bool AddToPlan(ChangeTarget selected)
    {
        if (Busy || draft.Count >= OperatorView.PlanLimit && !draft.ContainsKey(selected.ModId)) return false;
        draft.TryGetValue(selected.ModId, out var prior);
        if (prior is null && selected.Kind != "downgrade") return QueueChange(selected);
        var older = selected.Kind == "downgrade";
        var body = older ? "This version may not read data saved by a newer version. Selecting it won’t download or replace any files."
            : "You can select one version per mod. Switching versions here leaves the server files alone.";
        var details = prior is null ? selected.Label : $"Selected now\n{prior.Label}\n\nNew selection\n{selected.Label}";
        return Ask(new Decision(older ? "Select this older version?" : "Switch versions?", body, details,
            older ? "Select downgrade" : "Switch versions", () => QueueChange(selected), older, "add-to-plan"));
    }

    private bool QueueChange(ChangeTarget selected)
    {
        feedback = section == Section.Plan ? "Selection updated." : "Select more mods or review your changes.";
        removed = null;
        draft[selected.ModId] = selected;
        draftSelection = selected.ModId;
        draftFailure = null;
        focusAfterCompose = section == Section.Plan && view == View.List ? "plan-" + draftSelection : "view-plan";
        Redraw();
        return true;
    }

    private void AddPlan(GuiComposer composer, double top, double width, double bottom)
    {
        if (removed is { } previous)
        {
            var label = width < 500 ? previous.ModId : previous.Label;
            Caption(composer, $"Deselected {label}", Detail(White), 0, top + 7, width - 88);
            Button(composer, "Undo", () => QueueChange(previous), width - 81, top, 81, "undo-remove");
            top += 40;
        }
        if (draft.Count == 0)
        {
            AddEmpty(composer, "No versions selected",
                "Select a version of each mod to check them together. For just one mod, download and verify it directly from the release page.",
                installed.Length > 0 ? "View installed" : "Browse ModDB",
                () => SwitchSection(installed.Length > 0 ? Section.Installed : Section.Browse), top, width, bottom);
            return;
        }
        var title = width < 485 ? $"Selected ({draft.Count}/{OperatorView.PlanLimit})" : "Review changes";
        Caption(composer, title, Title(), 0, top, width - 139);
        if (width >= 485)
            Caption(composer, $"{draft.Count} of {OperatorView.PlanLimit} mods", Detail(), 171, top + 5, width - 316);
        Button(composer, "View version", () => draft.TryGetValue(draftSelection, out var selected)
            && Request("review", selected.ReleaseId), width - 133, top, 133, "review-draft");
        top += 42;
        var hasRoom = bottom - top > 200;
        if (hasRoom && draftFailure is null)
        {
            var hint = HasTrial ? "Finish the pending changes in Update status before downloading more mods."
                : "Downloading leaves Mods untouched. You’ll confirm the folder swap separately.";
            top = AddText(composer, hint, Body(), 0, top, width, 47) + 7;
        }
        var rows = draft.Values.Select(item => new Row(item.ModId, item.Label,
            $"{char.ToUpperInvariant(item.Kind.FirstOrDefault())}{(item.Kind.Length > 1 ? item.Kind[1..] : "")}  ·  ModDB {item.ReleaseId}",
            item.Kind == "downgrade" ? Warning : Positive, ChangeIcon(item.Kind))).ToArray();
        var actionsY = bottom - 31;
        var listHeight = actionsY - top - 12;
        if (draftFailure is not null) listHeight = Math.Min(Math.Max(49, listHeight * .46), rows.Length * 50 + 12);
        AddRows(composer, rows, draftSelection, id =>
        {
            draftSelection = id;
            focusAfterCompose = "plan-" + id;
            Redraw();
            return true;
        }, draftScroll, offset => draftScroll = offset, "plan-", 0, top, width, listHeight);
        top += listHeight + 7;
        if (draftFailure is not null)
            AddPresentation(composer, draftFailure, 0, top, width, actionsY - 6, Warning, Icon.Caution);

        var actionWidth = Math.Min(214, width * .57);
        Button(composer, "Deselect", () => Deselect(draftSelection), 0, actionsY, Math.Min(155, width - actionWidth - 7),
            "remove-plan");
        Button(composer, HasTrial ? "View status" : "Download and verify",
            () => HasTrial ? OpenTrial() : PreparePlan(), width - actionWidth, actionsY, actionWidth, "prepare-plan", Style.Primary,
            icon: HasTrial ? Icon.None : Icon.Download);
    }

    private bool Deselect(string id)
    {
        var index = draft.Keys.ToList().IndexOf(id);
        if (!draft.Remove(id, out removed)) return false;
        if (draftSelection == id)
            draftSelection = draft.Count > 0 ? draft.Keys.ElementAt(Math.Min(index, draft.Count - 1)) : "";
        draftFailure = null;
        if (section == Section.Plan) ClearVersions();
        feedback = view == View.Release ? "Version deselected." : "";
        focusAfterCompose = view == View.Release ? "add-to-plan" : "undo-remove";
        Redraw();
        return true;
    }

    private bool PreparePlan()
    {
        if (Busy || HasTrial || draft.Count == 0) return false;
        return BeforeReplacingRollback("prepare-plan", string.Join("\n", draft.Values.Select(item => item.Label)), () =>
        {
            draftFailure = null;
            removed = null;
            return Dispatch(new UpdateRequest { Action = "plan", Targets = draft.Values.ToArray() });
        });
    }

    private const string RollbackWarning = "Once this download is verified, you can no longer roll back the previous changes in game. "
        + "Earlier backups stay on the host, including any full copies of the Mods folder.";

    private bool BeforeReplacingRollback(string source, string details, ActionConsumable prepare) =>
        trialState != nameof(TrialPhase.Accepted) ? prepare()
        : Ask(new Decision("Replace the previous rollback option?", RollbackWarning, details,
            "Download and verify", prepare, ReturnFocus: source));

    private void ClearPlan()
    {
        draft.Clear();
        removed = null;
        draftSelection = "";
        draftScroll = 0;
        draftFailure = null;
    }
}
