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
    private int checkNotice;
    private string previousSelection = "";
    private float previousScroll;

    private string InventorySummary() =>
        inventorySearch.Length > 0 || updatesOnly ? $"{VisibleInventory().Length} of {installed.Length} shown"
            : OperatorView.Summary(installed);

    private void ClearInventory()
    {
        installed = [];
        inventoryReport = null;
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
        inventoryReport = packet.Presentation;
        installed = packet.InstalledMods.DistinctBy(item => item.Id).ToArray();
        if (packet.Action is "checkall" or "check")
        {
            ClearVersions();
            if (installed.Length > 0 && installed.All(item => item.Status is "Pinned" or "Blocked" && item.CheckedAt == ""))
                feedback = "No eligible ZIPs to check.";
            else if (installed.Any(item => item.ReusedCheck))
            {
                const string recent = "Showing checks from the last 30 seconds.";
                feedback = recent;
                var notice = ++checkNotice;
                capi.Event.RegisterCallback(_ =>
                {
                    if (notice != checkNotice || feedback != recent) return;
                    feedback = "";
                    Redraw();
                }, 4000);
            }
        }
        SelectFirstVisible();
        if (packet.Action == "check") focusAfterCompose = "check";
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
            var batch = !HasTrial && updateCount > 0;
            var audit = inventoryReport is not null;
            var wrap = width - listWidth < 235 + (batch ? 138 : 0) + (audit ? 129 : 0);
            var space = compact ? width - 202 : listWidth;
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
            var filterWidth = compact ? 99 : 120;
            var checkWidth = compact ? 89 : 101;
            var filterLabel = compact ? "Updates" : updatesOnly ? "Updates only" : OperatorView.UpdateFilter(rows);
            var align = width - checkWidth - filterWidth - 7;
            Button(composer, filterLabel, ToggleUpdates, align, top, filterWidth, "updates-filter",
                updatesOnly ? Style.SelectedTab : Style.Secondary);
            Button(composer, "Check all", () => Request("checkall"), width - checkWidth, top, checkWidth, "check-all",
                installed.Any(OperatorView.Unchecked) ? Style.Primary : Style.Secondary);
            if (wrap && (batch || audit))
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
                    () => OpenReport(report), wrap ? 0 : align - 129, top, 122, "compatibility",
                    issues > 0 || report.AdvisoryCount > 0 ? Style.Caution : Style.Secondary);
            }
            top += 43;
        }
        if (selected is null)
        {
            var search = inventorySearch.Trim().Length > 0;
            AddEmpty(composer, search ? "No matching mods" : "No confirmed updates",
                search ? "" : OperatorView.EmptyUpdates(installed),
                "Clear filters", ResetFilters, top, width, bottom);
            return;
        }

        if (!detailOnly)
        {
            AddRows(composer, rows.Select(entry =>
            {
                var selectedVersion = draft.GetValueOrDefault(entry.Id);
                var status = selectedVersion is null ? OperatorView.RowStatus(entry) : OperatorView.SelectedVersion(selectedVersion);
                if (selectedVersion is not null && OperatorView.NeedsAttention(entry))
                    status += "  ·  " + OperatorView.RowStatus(entry);
                return new Row(entry.Id, OperatorView.Name(entry), status,
                    OperatorView.NeedsAttention(entry) ? Warning : selectedVersion is not null ? Accent
                    : OperatorView.HasUpdate(entry) ? Positive : Muted,
                    OperatorView.NeedsAttention(entry) ? Icon.Caution : selectedVersion is not null ? Icon.Check
                    : OperatorView.HasUpdate(entry) ? Icon.Up : Icon.None);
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
        var available = OperatorView.HasUpdate(item);
        var uncheckedMod = OperatorView.Unchecked(item);
        var actionTop = bottom - 31;
        var room = actionTop - top;
        var version = item.Version.Length > 0 ? $"Installed {item.Version}  ·  {item.Id}" : item.Id;
        top = AddModHeader(composer, OperatorView.Name(item), version, x, top, width, room);
        var end = actionTop - 12;
        var canReview = item.Status != "Pinned" && (item.Status != "Blocked" || item.CheckedAt.Length > 0);
        var status = uncheckedMod ? "Not checked" : available ? $"{item.AvailableVersion} available" : OperatorView.RowStatus(item);
        if (item.Status == "Blocked" && item.AvailableVersion.Length > 0 && !item.Stale)
            status = $"{item.AvailableVersion} unavailable";
        var statusColor = available ? Positive : OperatorView.NeedsAttention(item) ? Warning : White;
        Caption(composer, "ModDB", Detail(), x, top + 2, 83);
        Caption(composer, status, Body(statusColor), x + 89, top, width - 89);
        top += 24;
        if (end - top >= 45 && DateTimeOffset.TryParseExact(item.CheckedAt, "O", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var stamp))
        {
            Caption(composer, item.Stale ? "Last result" : "Last check", Detail(), x, top + 2, 83);
            Caption(composer, $"{stamp.ToLocalTime():g}", Body(), x + 89, top, width - 89);
            top += 24;
        }
        if (end - top >= 20 && (OperatorView.NeedsAttention(item) || item.Status == "Pinned"))
            top = AddText(composer, item.CheckDetail, Body(), x, top, width, Math.Min(80, end - top));
        if (end - top >= 25 && item.GameAdvisory.Length > 0)
            top = AddText(composer, item.GameAdvisory, Detail(Warning), x, top, width, Math.Min(52, end - top));
        top += 9;
        if (end - top >= 45 && draft.TryGetValue(item.Id, out var change))
        {
            Caption(composer, "Selected version", Detail(Positive), x, top, width);
            Caption(composer, change.Label, Body(), x, top + 21, width);
        }
        else if (end - top >= 88 && available && item.ReleasePreview.Length > 0)
        {
            Caption(composer, $"What’s new in {item.AvailableVersion}", Body(Accent), x, top, width);
            top += 25;
            composer.AddInset(ElementBounds.Fixed(x, top, width, end - top), 2);
            AddText(composer, item.ReleasePreview, Body(), x + 10, top + 8, width - 20, end - top - 16);
        }
        Button(composer, "All versions", () => Request("versions"), x, actionTop, 122, "versions");
        if (canReview && (compactDetail || installed.Length > 1 || !uncheckedMod))
        {
            var actionWidth = Math.Min(191, width - 130);
            Button(composer, OperatorView.ReviewLabel(item),
                () => available ? Request("review", item.AvailableReleaseId) : Request("check"),
                x + width - actionWidth, actionTop, actionWidth, "check", available || compactDetail && uncheckedMod ? Style.Primary : Style.Secondary);
        }
    }
}
