using Vintagestory.API.Client;

namespace BasicModManager;

internal sealed partial class ServerModsDialog
{
    private UpdateResponse? versions;
    private int versionsPage;
    private int selectedRelease;
    private bool compatibleOnly;
    private UpdateResponse? review;

    private void ClearVersions()
    {
        versions = review = null;
        selectedRelease = versionsPage = 0;
        compatibleOnly = false;
        view = View.List;
    }

    private void AddVersions(GuiComposer composer, double top, double width, double bottom, double x = 0)
    {
        Button(composer, "Back", BackToSource, x, top, 62, "back-to-source");
        Button(composer, width < 340 ? "Compatible" : "Compatible only",
            ToggleCompatible, x + 68, top, Math.Min(149, width - 160), "compatible",
            compatibleOnly ? Style.SelectedTab : Style.Secondary);
        Button(composer, "Refresh", () => Request("versions"), x + width - 86, top, 86, "refresh-versions");
        top += 40;
        if (versions is null) return;
        if (versions.Presentation is { } context)
        {
            Caption(composer, context.Context, Body(Accent), x, top, width);
            top += 26;
        }
        var entries = compatibleOnly ? versions.Releases.Where(OperatorView.Compatible).ToArray() : versions.Releases;
        if (entries.Length == 0)
        {
            AddText(composer, compatibleOnly ? local ? "No compatible versions for your game." : "No compatible versions for this server."
                : versions.Presentation?.Summary ?? versions.Text, Body(), x, top, width, bottom - top);
            return;
        }

        const int rowHeight = 35;
        var perPage = Math.Clamp((int)((bottom - top - 36) / rowHeight), 1, 10);
        var pages = (entries.Length - 1) / perPage + 1;
        var revealed = Array.FindIndex(entries, entry => focusAfterCompose == $"release-{entry.Id}");
        if (revealed >= 0) versionsPage = revealed / perPage;
        versionsPage = Math.Clamp(versionsPage, 0, pages - 1);
        var page = entries.Skip(versionsPage * perPage).Take(perPage).ToArray();
        releaseKeys = page.Select(entry => $"release-{entry.Id}").ToArray();
        if (focusAfterCompose == "page-next" && versionsPage == pages - 1
            || focusAfterCompose == "page-prev" && versionsPage == 0)
            focusAfterCompose = releaseKeys[0];
        foreach (var entry in page)
        {
            var release = entry.Id;
            var selected = draft.TryGetValue(Selected, out var change) && change.ReleaseId == release;
            var status = selected ? "Selected" : entry.Status switch
            {
                "Compatible update" => $"Update for {gameVersion}",
                "Compatible install" => $"Install for {gameVersion}",
                "Compatible downgrade" => $"Downgrade for {gameVersion}",
                _ => entry.Status
            };
            Button(composer, $"{entry.Version}   ·   {status}", () => Request("review", release),
                x, top, width, $"release-{release}", release == selectedRelease || selected ? Style.SelectedRow : Style.Row);
            top += rowHeight;
        }
        if (pages > 1)
            AddPager(composer, bottom - 31, width, $"{versionsPage + 1} / {pages}", versionsPage > 0,
                versionsPage + 1 < pages, MoveVersionsPage, x);
    }

    private bool ToggleCompatible()
    {
        compatibleOnly = !compatibleOnly;
        versionsPage = 0;
        focusAfterCompose = "compatible";
        Redraw();
        return true;
    }

    private bool MoveVersionsPage(int change)
    {
        versionsPage += change;
        focusAfterCompose = change > 0 ? "page-next" : "page-prev";
        Redraw();
        return true;
    }

    private bool BackToSource()
    {
        var directReview = view == View.Release && versions is null;
        view = section == Section.Browse && catalogDetail is not null ? View.Detail : View.List;
        versions = review = null;
        versionsPage = selectedRelease = 0;
        compatibleOnly = false;
        message = feedback = "";
        focusAfterCompose = section switch
        {
            Section.Browse => catalogDetail is null && !splitCatalog ? "catalog:" + catalogId : "catalog-versions",
            Section.Plan => "plan:" + draftSelection,
            _ => directReview ? "check" : "versions"
        };
        Redraw();
        return true;
    }

    private bool BackToVersions()
    {
        if (versions is null) return Request("versions");
        view = View.Versions;
        message = feedback = "";
        focusAfterCompose = selectedRelease > 0 ? $"release-{selectedRelease}" : "compatible";
        Redraw();
        return true;
    }

    private void AddRelease(GuiComposer composer, double top, double width, double bottom, double x = 0)
    {
        if (review is null) return;
        if (versions is null)
        {
            Button(composer, "Back", BackToSource, x, top, 62, "release-back");
            Button(composer, "All versions", BackToVersions, x + 68, top, 112, "back-to-versions");
        }
        else Button(composer, "Back to versions", BackToVersions, x, top, 145, "back-to-versions");
        Button(composer, "Check again", () => Request("review", selectedRelease),
            x + width - 113, top, 113, "check-again");
        top += 43;
        var p = review.Presentation ?? new UpdatePresentation { Heading = "Release check", Summary = review.Text };
        var target = review.ReviewedTarget;
        var y = bottom - 31;
        if (target is not null)
        {
            var selected = draft.TryGetValue(target.ModId, out var previous) && previous.ReleaseId == target.ReleaseId;
            var single = review.Actions.FirstOrDefault(action => action is "download" or "install");
            var older = target.Kind == "downgrade";
            var showSingle = !HasTrial && draft.Count == 0 && (single is not null || older);
            var primaryWidth = Math.Min(190, width * .57);
            if (showSingle)
            {
                Button(composer, "Download and verify", () => older ? ConfirmDowngrade(target) : PrepareSingle(single!),
                    x + width - primaryWidth, y, primaryWidth, older ? "download-older" : single!, Style.Primary, icon: Icon.Download);
            }
            if (selected)
            {
                Button(composer, section == Section.Plan ? "Back to changes" : $"Review changes ({draft.Count})", () => SwitchSection(Section.Plan),
                    x + width - primaryWidth, y, primaryWidth, "view-plan", Style.Primary);
                Button(composer, "Deselect", () => Deselect(target.ModId),
                    x, y, Math.Min(125, width - primaryWidth - 6), "deselect");
            }
            else
            {
                var full = previous is null && draft.Count >= OperatorView.PlanLimit;
                var label = full ? "Review changes" : previous is not null ? "Select instead"
                    : older && !showSingle ? "Select downgrade" : "Select version";
                var w = showSingle ? Math.Min(148, width - primaryWidth - 6) : Math.Min(190, width);
                Button(composer, label, () => full ? SwitchSection(Section.Plan) : AddToPlan(target),
                    showSingle ? x : x + width - w, y, w, "add-to-plan",
                    showSingle || full ? Style.Secondary : older ? Style.Caution : Style.Primary);
                if (full) Caption(composer, $"{OperatorView.PlanLimit} of {OperatorView.PlanLimit} selected", Detail(Warning), x, y + 7, width - w - 6);
            }
            bottom = y - 12;
        }
        AddPresentation(composer, p, x, top, width, bottom, target is null or { Kind: "downgrade" } ? Warning
            : Positive, target is null ? Icon.Caution : ChangeIcon(target.Kind));
    }

    private bool ConfirmDowngrade(ChangeTarget target)
    {
        if (Busy || HasTrial || draft.Count != 0 || review?.ReviewedTarget != target || target.Kind != "downgrade") return false;
        return Ask(new Decision("Download this older version?",
            "This version may not read data saved by a newer mod. Downloading leaves the installed version in place."
            + (trialState == nameof(TrialPhase.Accepted) ? "\n\n" + RollbackWarning : ""), target.Label, "Download and verify",
            () => Dispatch(new UpdateRequest { Action = "plan", Targets = [target] }), true, "download-older"));
    }

    private bool PrepareSingle(string action)
    {
        if (HasTrial || review?.ReviewedTarget is not { } target) return false;
        return BeforeReplacingRollback(action, target.Label, "Download and verify", () => Request(action));
    }
}
