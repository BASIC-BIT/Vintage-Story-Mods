using System.Globalization;
using Vintagestory.API.Client;

namespace BasicModManager;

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
    private sealed record InventoryPlace(string Search = "", string Id = "", float Offset = 0,
        string UnfilteredId = "", float UnfilteredOffset = 0);
    private InventoryPlace otherList = new();
    private string switching = "";
    private string switchFor = "";
    private UpdatePresentation? switchResult;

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
        if (Busy || Loading || ShowingComments || section != Section.Installed || guide || report is not null || decision is not null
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
        string[] controls = ["updates-filter", "compatibility", "update-all", "versions", "comments", "check", "guide",
            "mod-disable", "mod-enable", "mod-remove",
            "section-Installed", "section-Browse", "section-Plan", "section-Trial", "clear-search", "installed-back", "notes-scroll"];
        focusAfterCompose = controls.Concat(rowKeys).FirstOrDefault(key => SingleComposer.GetElement(key) == current);
    }

    private void ClearInventory()
    {
        installed = [];
        inventoryReport = dependencyReport = null;
        lookup.Reset();
        metadataChanged = false;
        retryId = notesFor = switching = switchFor = "";
        switchResult = null;
        notesScroll = 0;
        previousSelection = installedId = typedSearch = inventorySearch = inventoryMessage = "";
        updatesOnly = inventoryFailed = false;
        installedScroll = previousScroll = 0;
        otherList = new();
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
        if (typedSearch.Length == 0) (previousSelection, previousScroll) = (installedId, installedScroll);
        typedSearch = value;
        var revision = ++filterRevision;
        capi.Event.RegisterCallback(_ =>
        {
            if (revision != filterRevision || Busy || !IsOpened() || guide || ShowingComments || report is not null || section != Section.Installed
                || decision is not null || compactDetail) return;
            ApplyInventoryFilter(focusList: false);
        }, 160);
    }

    private void ApplyInventoryFilter(bool focusList)
    {
        filterRevision++;
        inventorySearch = typedSearch;
        installedScroll = 0;
        if (inventorySearch.Length == 0 && previousSelection.Length > 0)
        {
            installedId = previousSelection;
            installedScroll = previousScroll;
            previousSelection = "";
        }
        compactDetail = false;
        ClearVersions();
        SelectFirstVisible();
        var box = SingleComposer?.GetTextInput("installed-search");
        if (focusList && installedId.Length > 0) focusAfterCompose = "installed:" + installedId;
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
        ApplyInventoryFilter(focusList: true);
        return true;
    }

    // Both tabs use the same inventory and review flow, but keep separate searches and positions.
    private void SwitchInventory(bool updates)
    {
        var restore = otherList;
        otherList = new(typedSearch, installedId, installedScroll, previousSelection, previousScroll);
        updatesOnly = updates;
        inventorySearch = typedSearch = restore.Search;
        installedId = restore.Id;
        installedScroll = restore.Offset;
        previousSelection = restore.UnfilteredId;
        previousScroll = restore.UnfilteredOffset;
        compactDetail = false;
        ClearVersions();
        SelectFirstVisible();
        focusAfterCompose = updates ? "updates-filter" : "section-Installed";
    }

    private bool SelectInstalled(string id)
    {
        filterRevision++;
        installedId = id;
        compactDetail = true;
        message = feedback = "";
        switchResult = null;
        ClearVersions();
        focusAfterCompose = "installed:" + id;
        Redraw();
        return true;
    }

    private bool BackToInstalled()
    {
        compactDetail = false;
        focusAfterCompose = "installed:" + installedId;
        Redraw();
        return true;
    }

    private void AddInstalled(GuiComposer composer, double top, double width, double bottom)
    {
        if (inventoryFailed || installed.Length == 0)
        {
            var title = local ? inventoryFailed ? "Couldn’t read your Mods folder" : "No other mods in this profile"
                : inventoryFailed ? "Couldn’t read the server mods" : "No installed server mods";
            AddEmpty(composer, title,
                local && !inventoryFailed && inventoryMessage.Length == 0
                    ? "Mods you install here belong to this profile. Server downloads stay separate." : inventoryMessage,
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
            var updateCount = rows.Count(OperatorView.HasUpdate);
            var loading = installed.Any(item => item.DetailsPending);
            var batch = updatesOnly && !HasTrial && updateCount > 0 && !loading;
            inventoryReport = dependencyReport is null ? null : Compatibility.WithAdvisories(dependencyReport, installed);
            var audit = inventoryReport is not null;
            var actions = (updatesOnly ? 138 : 0) + (audit ? 129 : 0);
            var wrap = compact && width - actions < 190;
            var space = compact && !wrap ? width - actions : listWidth;
            var canClear = inventorySearch.Length > 0 && space >= 160;
            var searchWidth = space - (canClear ? 61 : 0);
            composer.AddTextInput(ElementBounds.Fixed(0, top, searchWidth, 31), OnInventoryText, CairoFont.TextInput(), "installed-search");
            var input = composer.GetTextInput("installed-search");
            input.SetMaxLength(96);
            input.SetPlaceHolderText(updatesOnly ? "Find an update" : compact ? "Find a mod" : "Find by name or ID   (Ctrl+F)");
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
            if (wrap) top += 38;
            if (batch)
            {
                var align = width - 131;
                Button(composer, inventorySearch.Trim().Length > 0 ? "Update shown" : $"Update all ({updateCount})",
                    SelectUpdates, align, top, 131, "update-all", Style.Primary);
            }
            if (inventoryReport is { } report)
            {
                var issues = report.ConflictCount;
                Button(composer, issues > 0 ? $"Conflicts ({issues})"
                    : report.AdvisoryCount > 0 ? $"Notices ({report.AdvisoryCount})" : "Compatibility",
                    () => OpenReport(report), wrap ? 0 : updatesOnly ? width - 260 : width - 122, top, 122, "compatibility",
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
                search ? "Clear search" : "Installed", search ? ResetFilters : () => SwitchSection(Section.Installed), top, width, bottom);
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
                var available = OperatorView.HasUpdate(entry);
                var switched = OperatorView.Switched(entry);
                var icon = selectedVersion?.Kind == "remove" ? Icon.Minus : switched ? entry.State == "Disabled" ? Icon.Off : Icon.Restart
                    : entry.DetailsPending ? Icon.Clock : selectedVersion is not null ? Icon.Check
                    : unavailable ? Icon.Caution : available ? Icon.Up : Icon.Package;
                return new Row(entry.Id, OperatorView.Name(entry), status,
                    unavailable && !switched ? Warning : selectedVersion is not null || switched ? Accent : available ? Positive : Muted, icon);
            }).ToArray(), installedId, SelectInstalled, installedScroll, offset => installedScroll = offset,
                "installed:", 0, top, listWidth, bottom - top);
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
                if (focusAfterCompose == "installed:" + installedId) focusAfterCompose = "installed-back";
                Button(composer, updatesOnly ? "Back to updates" : "Back to mods", BackToInstalled, x, top, 145, "installed-back");
                top += 40;
            }
            AddModOverview(composer, selected, x, top, panelWidth, bottom);
        }
    }

    private void AddModOverview(GuiComposer composer, InstalledModEntry item, double x, double top, double width, double bottom)
    {
        var available = OperatorView.HasUpdate(item);
        var update = updatesOnly && available;
        var actionTop = bottom - 31;
        var manage = OperatorView.RowActions(item);
        var manageTop = manage.Length > 0 ? actionTop - 37 : actionTop;
        var state = OperatorView.Switched(item) ? $"  ·  {item.State}" : "";
        var version = item.Version.Length > 0 ? $"Installed {item.Version}{state}  ·  {item.Id}" : item.Id;
        top = AddModHeader(composer, OperatorView.Name(item), version, x, top, width, manageTop - top);
        var end = manageTop - 10;
        var unavailable = item.Stale || item.Status == "Check failed";
        var result = switchFor == item.Id ? switchResult : null;
        if (result is { } outcome)
        {
            // A disable or enable result replaces the notes until another mod or tab is chosen. Nothing else fits below it.
            var refused = OperatorView.Refused(outcome);
            AddPresentation(composer, outcome, x, top, width, end, refused ? Warning : Positive, refused ? Icon.Caution : Icon.Check);
            top = end;
        }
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
        var versionsWidth = width < 375 ? 101 : 115;
        var commentsWidth = width < 375 ? 96 : 114;
        for (var i = 0; i < manage.Length; i++)
        {
            var action = manage[i];
            var removing = action == "remove" && draft.GetValueOrDefault(item.Id)?.Kind == "remove";
            var (title, symbol, style) = action switch
            {
                "remove" when removing => ("Deselect", Icon.Undo, Style.Secondary),
                "remove" => ("Remove", Icon.Minus, Style.Caution),
                "disable" => ("Disable", Icon.Off, Style.Secondary),
                _ => (OperatorView.EnableLabel(item), Icon.Check, Style.Secondary)
            };
            Button(composer, title, () => action switch
            {
                "remove" when removing => DeselectRemoval(item.Id),
                "remove" => AddRemoval(item),
                _ => ConfirmSwitch(item, action == "enable")
            }, x + i * (versionsWidth + 6), manageTop, versionsWidth, "mod-" + action, style, icon: symbol);
        }
        Button(composer, "All versions", () => Request("versions"), x, actionTop, versionsWidth, "versions");
        Button(composer, "Comments", () => OpenComments(item.Id, OperatorView.Name(item)),
            x + versionsWidth + 6, actionTop, commentsWidth, "comments", icon: Icon.Comments);
        var actionWidth = Math.Min(175, width - versionsWidth - commentsWidth - 12);
        if (available)
        {
            var reviewLabel = OperatorView.ReviewLabel(item);
            if (Body().WithWeight(Cairo.FontWeight.Bold).GetTextExtents(reviewLabel).XAdvance > GuiElement.scaled(actionWidth - 12))
                reviewLabel = "Review";
            Button(composer, reviewLabel, () => Request("review", item.AvailableReleaseId),
                x + width - actionWidth, actionTop, actionWidth, "check", update ? Style.Primary : Style.Secondary, icon: Icon.Up);
        }
        else if (unavailable && !item.DetailsPending)
            Button(composer, "Retry ModDB", () => RetryDetails(item), x + width - actionWidth, actionTop,
                actionWidth, "check", enabled: retryId.Length == 0);
    }

    private bool DeselectRemoval(string id)
    {
        if (!Deselect(id)) return false;
        feedback = "Removal deselected.";
        focusAfterCompose = "mod-remove";
        return true;
    }

    // Disable and enable change the game's own list right away, so ask first. The reply names the new state.
    private bool ConfirmSwitch(InstalledModEntry item, bool enable)
    {
        var (title, body, confirm) = OperatorView.SwitchPrompt(item, enable, local);
        var action = enable ? "enable" : "disable";
        var (id, version) = (item.Id, item.Version);
        return Ask(new Decision(title, body, $"{OperatorView.Name(item)} {version}".TrimEnd(), confirm, () =>
        {
            switching = id;
            switchResult = null;
            return Dispatch(new UpdateRequest { Action = action, ModId = id, Version = enable ? "" : version });
        }, !enable, "mod-" + action));
    }

    private void ReceiveSwitch(UpdateResponse packet)
    {
        if (packet.InstalledMods.Length > 0)
        {
            // The rows carry the new state. Keep the dependency audit from the last full read.
            var audit = dependencyReport;
            ReceiveInventory(packet);
            dependencyReport = audit;
        }
        if (packet.Presentation is { } outcome)
        {
            (switchFor, switchResult) = (switching, outcome);
            (feedback, focusAfterCompose) = OperatorView.AfterSwitch(switching,
                VisibleInventory().Select(row => row.Id).ToArray(), packet.Text, compactDetail);
        }
        else message = packet.Text;
    }
}
