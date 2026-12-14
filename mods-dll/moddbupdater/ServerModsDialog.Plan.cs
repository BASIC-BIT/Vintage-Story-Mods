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
        var body = older ? "An older version may not read data saved by a newer mod. This adds it to your draft only."
            : "Your draft can contain one release per mod. This replaces the previous selection.";
        var details = prior is null ? selected.Label : $"In your plan\n{prior.Label}\n\nNew selection\n{selected.Label}";
        return Ask(new Decision(older ? "Plan a downgrade?" : "Replace this version?", body, details,
            prior is not null ? "Replace in plan" : "Add downgrade", () => QueueChange(selected), older, "add-to-plan"));
    }

    private bool QueueChange(ChangeTarget selected)
    {
        feedback = draft.ContainsKey(selected.ModId) ? "Version replaced in your draft." : "Added to your draft. No files changed.";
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
            Caption(composer, $"Removed {label}", Detail(White), 0, top + 7, width - 88);
            Button(composer, "Undo", () => QueueChange(previous), width - 81, top, 81, "undo-remove");
            top += 40;
        }
        if (draft.Count == 0)
        {
            AddEmpty(composer, "Try several changes together",
                "Choose Add to plan on a release. You can combine installs, updates and downgrades, then verify their dependencies together before one restart.",
                installed.Length > 0 ? "View installed" : "Browse ModDB",
                () => SwitchSection(installed.Length > 0 ? Section.Installed : Section.Browse), top, width, bottom);
            return;
        }
        var title = width < 475 ? $"Draft ({draft.Count}/{OperatorView.PlanLimit})" : "Your draft";
        Caption(composer, title, Title(), 0, top, width - 139);
        if (width >= 475)
            Caption(composer, $"{draft.Count} of {OperatorView.PlanLimit} mods", Detail(), 121, top + 5, width - 266);
        Button(composer, "Review release", () => draft.TryGetValue(draftSelection, out var selected)
            && Request("review", selected.ReleaseId), width - 133, top, 133, "review-draft");
        top += 42;
        var hasRoom = bottom - top > 200;
        if (hasRoom && draftFailure is null)
        {
            var hint = HasTrial ? "Finish the current trial before verifying this draft."
                : "Verify these ZIPs and their dependencies together. You’ll decide what loads in Trial.";
            top = AddText(composer, hint, Body(), 0, top, width, 47) + 7;
        }
        var rows = draft.Values.Select(item => new Row(item.ModId, item.Label,
            $"{char.ToUpperInvariant(item.Kind.FirstOrDefault())}{(item.Kind.Length > 1 ? item.Kind[1..] : "")}  ·  ModDB {item.ReleaseId}",
            item.Kind == "downgrade" ? Warning : Positive)).ToArray();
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
            AddPresentation(composer, draftFailure, 0, top, width, actionsY - 6, Warning);

        var actionWidth = Math.Min(214, width * .57);
        Button(composer, width < 410 ? "Remove" : "Remove selected", RemoveFromPlan, 0, actionsY, Math.Min(155, width - actionWidth - 7),
            "remove-plan", Style.Caution);
        Button(composer, HasTrial ? "Open trial" : width < 410 ? "Verify plan" : "Download and verify plan",
            () => HasTrial ? OpenTrial() : PreparePlan(), width - actionWidth, actionsY, actionWidth, "prepare-plan", Style.Primary);
    }

    private bool RemoveFromPlan()
    {
        var index = draft.Keys.ToList().IndexOf(draftSelection);
        if (!draft.Remove(draftSelection, out removed)) return false;
        draftSelection = draft.Count > 0 ? draft.Keys.ElementAt(Math.Min(index, draft.Count - 1)) : "";
        draftFailure = null;
        feedback = "";
        focusAfterCompose = "undo-remove";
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

    private bool BeforeReplacingRollback(string source, string details, ActionConsumable prepare) =>
        trialState != nameof(TrialPhase.Accepted) ? prepare()
        : Ask(new Decision("Start a new trial?",
            "Preparing this change replaces the previous trial’s in-game rollback option. The earlier files stay on the host. A kept plan retains a full copy of the previous Mods folder.",
            details, "Download and verify", prepare, ReturnFocus: source));

    private void ClearPlan()
    {
        draft.Clear();
        removed = null;
        draftSelection = "";
        draftScroll = 0;
        draftFailure = null;
    }
}
