using Vintagestory.API.Client;

namespace BasicModManager;

internal sealed partial class ServerModsDialog
{
    private UpdatePresentation? report;

    private bool OpenReport(UpdatePresentation content)
    {
        filterRevision++;
        message = feedback = "";
        report = content;
        focusAfterCompose = "report-back";
        Redraw();
        return true;
    }

    private bool BackFromReport()
    {
        focusAfterCompose = report == inventoryReport ? "compatibility"
            : section == Section.Plan ? "prepare-plan" : view == View.Release ? "add-to-plan" : null;
        report = null;
        Redraw();
        return true;
    }

    private void AddReport(GuiComposer composer, UpdatePresentation content, double top, double width, double bottom)
    {
        var conflict = content.ConflictCount > 0;
        var y = bottom - 31;
        AddPresentation(composer, content, 0, top, width, y - 12, conflict ? Warning : Positive,
            conflict ? Icon.Caution : Icon.Check);
        Button(composer, "Back", BackFromReport, 0, y, 96, "report-back");
        if (content.LookupId.Length == 0 || HasTrial) return;
        var id = content.LookupId;
        var right = Math.Min(212, width - 104);
        if (content != inventoryReport && view == View.Release && review?.ReviewedTarget is { } target
            && !draft.ContainsKey(target.ModId))
        {
            right = Math.Min(212, (width - 112) / 2);
            var label = width < 560 ? "Select" : $"Select {target.ModId}";
            var middle = width - 2 * right - 7;
            Button(composer, label, () =>
            {
                if (!AddToPlan(target)) return false;
                focusAfterCompose = "find-dependency";
                return true;
            }, middle, y, right, "report-select", icon: Icon.Plus);
        }
        Button(composer, $"Find {id}", () => FindDependency(id),
            width - right, y, right, "find-dependency", Style.Primary, icon: Icon.Search);
    }

    private bool FindDependency(string id)
    {
        report = null;
        ClearVersions();
        if (installed.Any(item => item.Id == id))
        {
            section = Section.Installed;
            if (updatesOnly) SwitchInventory(false);
            previousSelection = typedSearch = inventorySearch = "";
            focusAfterCompose = null;
            installedScroll = 0;
            installedId = id;
            compactDetail = true;
            return Request("versions");
        }

        section = Section.Browse;
        ClearCatalog();
        // Show why even a library without an exact-patch release is unavailable.
        allGameVersions = true;
        catalogSearch = id;
        return SearchCatalog(1);
    }
}
