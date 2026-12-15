using System.Globalization;
using Vintagestory.API.Client;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog
{
    private InstalledModEntry[] installed = [];
    private string installedId = "";
    private string inventoryMessage = "";
    private string inventorySearch = "";
    private string typedSearch = "";
    private int? searchCaret;
    private bool updatesOnly;
    private bool inventoryFailed;
    private UpdatePresentation? inventoryReport;
    private float installedScroll;
    private int filterRevision;
    private readonly InventoryLookup lookup = new();
    private bool metadataChanged;
    private string retryId = "";
    private float notesScroll;
    private string notesFor = "";
    private UpdatePresentation? dependencyReport;
    private string previousSelection = "";
    private float previousScroll;

    private string InventorySummary()
    {
        var pendingCount = installed.Count(item => item.DetailsPending);
        var summary = inventorySearch.Length > 0 || updatesOnly
            ? $"{VisibleInventory().Length} of {installed.Length} shown" : $"{installed.Length} installed";
        return pendingCount == 0 ? summary : $"{summary}  ·  Loading from ModDB ({pendingCount} left)";
    }

    internal bool ExpectsMetadata(int number) => IsOpened() && lookup.Expects(number);

    internal void ReceiveMetadata(UpdateResponse packet)
    {
        metadataChanged |= lookup.Complete(installed, packet.Sequence, packet.InstalledMods);
    }

    internal void PollMetadata(long now)
    {
        metadataChanged |= lookup.Expire(installed, now);
        if (Busy || Loading || section != Section.Installed || guide || report is not null || decision is not null
            || view != View.List || inventoryFailed || typedSearch != inventorySearch || capi.Input.MouseButton.Left) return;
        if (metadataChanged)
        {
            metadataChanged = false;
            PreserveInventoryFocus();
            SelectFirstVisible();
            Redraw();
        }
        if (lookup.InFlight || !installed.Any(row => row.DetailsPending)) return;
        var retry = retryId.Length > 0;
        var ids = retry ? [retryId] : InventoryLookup.Next(installed, installedId, inventorySearch, (int)(installedScroll / 50));
        if (ids.Length == 0) return;
        var request = lookup.Start(ids, now);
        request.ModId = retryId;
        retryId = "";
        if (!send(request)) metadataChanged = lookup.Complete(installed, request.Sequence, []);
    }

    private bool RetryDetails(InstalledModEntry item)
    {
        if (retryId.Length > 0 || item.DetailsPending) return false;
        item.DetailsPending = true;
        retryId = item.Id;
        Redraw();
        return true;
    }

    private void PreserveInventoryFocus()
    {
        if (focusAfterCompose is not null || SingleComposer?.CurrentTabIndexElement is not { HasFocus: true } current) return;
        if (current is GuiElementTextInput input)
        {
            searchCaret = input.CaretPosInLine;
            focusAfterCompose = "installed-search";
            return;
        }
        string[] controls = ["updates-filter", "compatibility", "update-all", "versions", "check", "guide",
            "section-Installed", "section-Browse", "section-Plan", "section-Trial", "clear-search", "installed-back", "notes-scroll"];
        focusAfterCompose = controls.Concat(rowKeys).FirstOrDefault(key => SingleComposer.GetElement(key) == current);
    }

    private void ClearInventory()
    {
        installed = [];
        inventoryReport = dependencyReport = null;
        lookup.Reset();
        metadataChanged = false;
        retryId = notesFor = "";
        notesScroll = 0;
        previousSelection = installedId = typedSearch = inventorySearch = inventoryMessage = "";
        updatesOnly = inventoryFailed = false;
        installedScroll = previousScroll = 0;
        filterRevision++;
    }

    private void ReceiveInventory(UpdateResponse packet)
    {
        inventoryFailed = packet.InstalledMods.Length == 0 && packet.Text.Trim().Length > 0
            && packet.InventoryWarning.Length == 0;
        inventoryMessage = inventoryFailed ? packet.Text.Trim() : packet.InventoryWarning;
        if (inventoryFailed)
        {
            if (section == Section.Installed) ClearVersions();
            return;
        }
        lookup.Reset();
        metadataChanged = false;
        retryId = "";
        dependencyReport = packet.Presentation;
        installed = packet.InstalledMods.DistinctBy(item => item.Id).ToArray();
        SelectFirstVisible();
    }

    private InstalledModEntry[] VisibleInventory() => OperatorView.Filter(installed, inventorySearch, updatesOnly);

    private void SelectFirstVisible()
    {
        var shown = VisibleInventory();
        if (shown.Any(entry => entry.Id == installedId)) return;
        installedId = shown.FirstOrDefault()?.Id ?? "";
        if (section == Section.Installed)
        {
            compactDetail = false;
            ClearVersions();
        }
    }

    private void OnInventoryText(string value)
    {
        if (typedSearch == value || Busy) return;
        if (typedSearch.Length == 0 && !updatesOnly) (previousSelection, previousScroll) = (installedId, installedScroll);
        typedSearch = value;
        var revision = ++filterRevision;
        capi.Event.RegisterCallback(_ =>
        {
            if (revision != filterRevision || Busy || !IsOpened() || guide || report is not null || section != Section.Installed
                || decision is not null || compactDetail) return;
            ApplyInventoryFilter(focusList: false);
        }, 160);
    }

    private void ApplyInventoryFilter(bool focusList)
    {
        filterRevision++;
        inventorySearch = typedSearch;
        installedScroll = 0;
        if (inventorySearch.Length == 0 && !updatesOnly && previousSelection.Length > 0)
        {
            installedId = previousSelection;
            installedScroll = previousScroll;
            previousSelection = "";
        }
        compactDetail = false;
        ClearVersions();
        SelectFirstVisible();
        var box = SingleComposer?.GetTextInput("installed-search");
        if (focusList && installedId.Length > 0) focusAfterCompose = "installed-" + installedId;
        else if (box is { HasFocus: true })
        {
            searchCaret = box.CaretPosInLine;
            focusAfterCompose = "installed-search";
        }
        Redraw();
    }

    private bool ResetFilters()
    {
        typedSearch = "";
        updatesOnly = false;
        ApplyInventoryFilter(focusList: true);
        return true;
    }

    private bool ToggleUpdates()
    {
        if (!updatesOnly && typedSearch.Length == 0) (previousSelection, previousScroll) = (installedId, installedScroll);
        updatesOnly = !updatesOnly;
        ApplyInventoryFilter(focusList: false);
        focusAfterCompose = "updates-filter";
        return true;
    }

    private bool SelectInstalled(string id)
    {
        filterRevision++;
        installedId = id;
        compactDetail = true;
        message = feedback = "";
        ClearVersions();
        focusAfterCompose = "installed-" + id;
        Redraw();
        return true;
    }

    private bool BackToInstalled()
    {
        compactDetail = false;
        focusAfterCompose = "installed-" + installedId;
        Redraw();
        return true;
    }

    private void AddInstalled(GuiComposer composer, double top, double width, double bottom)
    {
        if (inventoryFailed || installed.Length == 0)
        {
            AddEmpty(composer, inventoryFailed ? "Couldn’t read the server mods" : "No installed server mods",
                inventoryMessage,
                inventoryFailed ? "Retry" : "Browse ModDB",
                () => inventoryFailed ? Request("installed") : SwitchSection(Section.Browse), top, width, bottom);
            return;
        }

        var compact = width < 570;
        var listWidth = compact ? width : Math.Floor(width * .36);
        if (!compact) compactDetail = false;
        var rows = VisibleInventory();
        var selected = rows.FirstOrDefault(entry => entry.Id == installedId);
        var detailOnly = compact && compactDetail && selected is not null;
        if (inventoryMessage.Length > 0)
        {
            Caption(composer, inventoryMessage, Detail(Warning), 0, top, width);
            top += 22;
        }
        if (!detailOnly)
        {
            var updateCount = rows.Count(row => OperatorView.HasUpdate(row) && row.AvailableReleaseId > 0);
            var loading = installed.Any(item => item.DetailsPending);
            var batch = updatesOnly && !HasTrial && updateCount > 0 && !loading;
            inventoryReport = dependencyReport is null ? null : Compatibility.WithAdvisories(dependencyReport, installed);
            var audit = inventoryReport is not null;
            var wrap = width - listWidth < 140 + (updatesOnly ? 138 : 0) + (audit ? 129 : 0);
            var space = compact ? width - 123 : listWidth;
            var canClear = inventorySearch.Length > 0 && space >= 160;
            var searchWidth = space - (canClear ? 61 : 0);
            composer.AddTextInput(ElementBounds.Fixed(0, top, searchWidth, 31), OnInventoryText, CairoFont.TextInput(), "installed-search");
            var input = composer.GetTextInput("installed-search");
            input.SetMaxLength(96);
            input.SetPlaceHolderText(compact ? "Find a mod" : "Find by name or ID   (Ctrl+F)");
            typedSearch = inventorySearch;
            input.SetValue(inventorySearch);
            input.Enabled = !Busy;
            if (canClear)
                Button(composer, "Clear", () =>
                {
                    typedSearch = "";
                    ApplyInventoryFilter(focusList: false);
                    focusAfterCompose = "installed-search";
                    return true;
                }, space - 56, top, 56, "clear-search");
            var filterWidth = compact ? 116 : 125;
            var filterLabel = OperatorView.UpdateFilter(installed);
            var align = width - filterWidth;
            Button(composer, filterLabel, ToggleUpdates, align, top, filterWidth, "updates-filter",
                updatesOnly ? Style.SelectedTab : Style.Secondary, icon: updatesOnly ? Icon.Check : Icon.None);
            if (wrap && (updatesOnly || audit))
            {
                top += 38;
                align = width + 7;
            }
            if (batch)
            {
                align -= 138;
                Button(composer, inventorySearch.Trim().Length > 0 ? "Update shown" : $"Update all ({updateCount})",
                    SelectUpdates, align, top, 131, "update-all", Style.Primary);
            }
            if (inventoryReport is { } report)
            {
                var issues = report.ConflictCount;
                Button(composer, issues > 0 ? $"Conflicts ({issues})"
                    : report.AdvisoryCount > 0 ? $"Notices ({report.AdvisoryCount})" : "Compatibility",
                    () => OpenReport(report), wrap ? 0 : listWidth + 16, top, 122, "compatibility",
                    issues > 0 || report.AdvisoryCount > 0 ? Style.Caution : Style.Secondary);
            }
            top += 43;
        }
        if (selected is null)
        {
            var search = inventorySearch.Trim().Length > 0;
            var finding = updatesOnly && installed.Any(row => row.DetailsPending);
            AddEmpty(composer, finding ? "Looking for updates…" : search ? "No matching mods" : "No confirmed updates",
                finding ? InventorySummary() : search ? "" : OperatorView.EmptyUpdates(installed),
                "Clear filters", ResetFilters, top, width, bottom);
            return;
        }

        if (!detailOnly)
        {
            AddRows(composer, rows.Select(entry =>
            {
                var selectedVersion = draft.GetValueOrDefault(entry.Id);
                var status = updatesOnly ? $"{entry.Version} → {entry.AvailableVersion}" : OperatorView.InstalledStatus(entry);
                if (selectedVersion is not null) status = $"{entry.Version}  ·  {OperatorView.SelectedVersion(selectedVersion)}";
                var unavailable = entry.Stale || entry.Status == "Check failed";
                var icon = entry.DetailsPending ? Icon.Clock : selectedVersion is not null ? Icon.Check
                    : unavailable ? Icon.Caution : updatesOnly ? Icon.Up : Icon.Package;
                return new Row(entry.Id, OperatorView.Name(entry), status,
                    unavailable ? Warning : selectedVersion is not null ? Accent : updatesOnly ? Positive : Muted, icon);
            }).ToArray(), installedId, SelectInstalled, installedScroll, offset => installedScroll = offset,
                "installed-", 0, top, listWidth, bottom - top);
            if (compact) return;
        }

        var x = compact ? 0 : listWidth + 16;
        var panelWidth = width - x;
        if (view == View.Versions) AddVersions(composer, top, panelWidth, bottom, x);
        else if (view == View.Release) AddRelease(composer, top, panelWidth, bottom, x);
        else
        {
            if (compact)
            {
                if (focusAfterCompose == "installed-" + installedId) focusAfterCompose = "installed-back";
                Button(composer, "Back to mods", BackToInstalled, x, top, 130, "installed-back");
                top += 40;
            }
            AddModOverview(composer, selected, x, top, panelWidth, bottom);
        }
    }

    private void AddModOverview(GuiComposer composer, InstalledModEntry item, double x, double top, double width, double bottom)
    {
        var update = updatesOnly && OperatorView.HasUpdate(item);
        var actionTop = bottom - 31;
        var version = item.Version.Length > 0 ? $"Installed {item.Version}  ·  {item.Id}" : item.Id;
        top = AddModHeader(composer, OperatorView.Name(item), version, x, top, width, actionTop - top);
        var end = actionTop - 10;
        var unavailable = item.Stale || item.Status == "Check failed";
        var published = DateOnly.TryParseExact(item.Published, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) : "";
        if (end - top >= 65 && (update || published.Length > 0 || item.DetailsPending))
        {
            Caption(composer, update ? "Available" : "Released", Detail(), x, top + 2, 84);
            Caption(composer, update ? item.AvailableVersion : published.Length > 0 ? published : "…",
                Body(update ? Positive : White), x + 89, top, width - 89);
            top += 26;
        }
        if (!update && item.Stale && item.InstalledNotes.Length > 0 && end - top >= 72)
        {
            Caption(composer, "ModDB unavailable · saved release notes", Detail(Warning), x, top, width);
            top += 22;
        }

        var label = update ? $"What’s new in {item.AvailableVersion}" : $"Changelog for {item.Version}";
        var notes = update ? item.ReleasePreview.Length > 0 ? item.ReleasePreview : "No changelog for this release."
            : OperatorView.Notes(item);
        var identity = $"{item.Id}@{(update ? item.AvailableVersion : item.Version)}";
        if (identity != notesFor)
        {
            notesFor = identity;
            notesScroll = 0;
        }
        if (end - top >= 62)
        {
            Caption(composer, label, Body(Accent), x, top, width);
            top += 25;
        }
        if (end - top >= 30)
        {
            composer.AddInset(ElementBounds.Fixed(x, top, width, end - top), 2);
            AddText(composer, notes, Body(), x + 10, top + 7, width - 20, end - top - 14, rememberNotes: true);
        }
        Button(composer, "All versions", () => Request("versions"), x, actionTop, 122, "versions");
        var actionWidth = Math.Min(191, width - 130);
        if (update)
            Button(composer, OperatorView.ReviewLabel(item), () => Request("review", item.AvailableReleaseId),
                x + width - actionWidth, actionTop, actionWidth, "check", Style.Primary);
        else if (unavailable && !item.DetailsPending)
            Button(composer, "Retry ModDB", () => RetryDetails(item), x + width - actionWidth, actionTop,
                actionWidth, "check", enabled: retryId.Length == 0);
    }
}
