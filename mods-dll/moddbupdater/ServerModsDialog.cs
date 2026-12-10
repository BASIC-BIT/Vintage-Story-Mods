using System.Globalization;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog(ICoreClientAPI clientApi, System.Func<UpdateRequest, bool> send) : GuiDialog(clientApi)
{
    private enum Section { Installed, Browse, Trial, Plan }
    private enum View { List, Detail, Versions, Release }

    private static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["download"] = "Download and verify", ["install"] = "Download for install", ["arm"] = "Load on next restart",
        ["recheck"] = "Revalidate", ["cancel"] = "Withdraw trial", ["discard"] = "Discard ZIP",
        ["accept"] = "Keep changes", ["rollback"] = "Roll back", ["resume"] = "Resume recovery",
        ["close-recovery"] = "Close recovery"
    };

    private static readonly double[] Accent = [.96, .80, .53, 1d];
    private static readonly double[] Muted = [.88, .83, .74, 1d];

    private Section section;
    private View view;
    private InstalledModEntry[] installed = [];
    private string installedId = "";
    private string inventoryMessage = "";
    private bool updatesOnly;
    private float installedScroll;
    private UpdateResponse? versions;
    private int versionsPage;
    private int selectedRelease;
    private bool compatibleOnly;
    private UpdateResponse? review;
    private UpdateResponse? trial;
    private string trialSummary = "";
    private string message = "";
    private string pending = "";
    private GuiDialogConfirm? confirmation;
    private readonly List<Action> afterCompose = [];
    private ElementBounds? listRows;
    private string? focusAfterCompose;

    public override string ToggleKeyCombinationCode => null!;
    internal bool Busy => pending.Length > 0;

    private string Selected => section == Section.Browse ? catalogId : installedId;

    internal void Clear()
    {
        installed = [];
        installedId = inventoryMessage = "";
        updatesOnly = false;
        installedScroll = 0;
        trial = null;
        trialSummary = "";
        pending = message = "";
        section = Section.Installed;
        view = View.List;
        focusAfterCompose = null;
        ClearVersions();
        ClearCatalog();
        ClearPlan();
    }

    internal void SetBusy(string action)
    {
        pending = action;
        message = "";
        Redraw();
    }

    internal void TimedOut()
    {
        message = pending is "install" or "download" or "plan" or "arm" or "rollback"
            ? "No server reply. Refresh the trial before trying again."
            : "No server reply. Try again.";
        pending = "";
        Redraw();
    }

    internal void Receive(UpdateResponse packet)
    {
        pending = "";
        message = "";
        if (packet.Action is "installed" or "checkall" or "status" || packet.TrialSummary.Length > 0)
            trialSummary = packet.TrialSummary;
        switch (packet.Action)
        {
            case "installed":
            case "checkall":
                ReceiveInventory(packet);
                break;
            case "browse":
            case "details":
                ReceiveCatalog(packet);
                break;
            case "versions":
                if (packet.Presentation is not null)
                {
                    versions = packet;
                    view = View.Versions;
                }
                else message = packet.Text;
                break;
            case "review":
                review = packet;
                if (packet.ReleaseId > 0) selectedRelease = packet.ReleaseId;
                view = View.Release;
                break;
            case "plan" when packet.TrialId.Length == 0:
                draftFailure = packet.Presentation ?? new UpdatePresentation { Heading = "Plan unavailable", Summary = packet.Text };
                section = Section.Plan;
                break;
            default:
                if (packet.Action == "plan" && packet.TrialId.Length > 0) ClearPlan();
                if (packet.Action == "status" || packet.TrialId.Length > 0 || section == Section.Trial)
                {
                    trial = packet;
                    section = Section.Trial;
                    view = View.List;
                    if (trialSummary.Length == 0 && packet is { TrialId.Length: > 0, Presentation: { } presentation })
                        trialSummary = presentation.Heading + " · " + presentation.Context;
                }
                else message = packet.Text;
                break;
        }
        Compose();
    }

    private void ReceiveInventory(UpdateResponse packet)
    {
        // Successful inventories supply rows or an empty text response. Server errors leave cached rows usable.
        if (packet.InstalledMods.Length == 0 && packet.Text.Trim().Length > 0)
        {
            inventoryMessage = packet.Text.Trim();
            return;
        }
        inventoryMessage = "";
        installed = packet.InstalledMods.DistinctBy(item => item.Id).ToArray();
        SelectFirstVisible();
    }

    public override void OnGuiClosed()
    {
        confirmation?.TryClose();
        confirmation?.Dispose();
        confirmation = null;
        base.OnGuiClosed();
    }

    private void Redraw() => capi.Event.EnqueueMainThreadTask(Compose, "moddbupdater-compose");

    private void Compose()
    {
        if (!IsOpened()) return;

        var focusKey = focusAfterCompose;
        afterCompose.Clear();
        SingleComposer?.Dispose();
        listRows = null;
        var scale = GuiElement.scaled(1d);
        var width = Math.Clamp(capi.Render.FrameWidth / scale - 64, 320, 720);
        var height = Math.Max(330, capi.Render.FrameHeight / scale - 85);
        var body = ElementStdBounds.DialogBackground().WithFixedPadding(GuiStyle.ElementToDialogPadding);
        var tabs = new GuiTab[]
        {
            new() { Name = "Installed", DataInt = (int)Section.Installed },
            new() { Name = "Browse ModDB", DataInt = (int)Section.Browse },
            new() { Name = "Trial", DataInt = (int)Section.Trial },
            new() { Name = draft.Count == 0 ? "Plan" : $"Plan ({draft.Count})", DataInt = (int)Section.Plan }
        };
        var composer = capi.Gui.CreateCompo("moddbupdater-dialog", ElementStdBounds.AutosizedMainDialog)
            .AddShadedDialogBG(body).AddDialogTitleBar("Server Mods", () => TryClose())
            .BeginChildElements(body)
            .AddHorizontalTabs(tabs, ElementBounds.Fixed(0, 27, width, 30), SwitchSection,
                CairoFont.WhiteSmallText(), CairoFont.WhiteSmallText().WithColor(Accent), "sections");
        composer.GetHorizontalTabs("sections").Enabled = !Busy;

        var top = 67d;
        if (trialSummary.Length > 0 && section != Section.Trial)
        {
            var font = CairoFont.WhiteDetailText().WithColor(Accent);
            composer.AddInset(ElementBounds.Fixed(0, top, width, 34), 2)
                .AddStaticText(FitLabel(font, trialSummary, width - 126), font, ElementBounds.Fixed(9, top + 9, width - 126, 22));
            Button(composer, "Open trial", () => Request("status"), width - 109, top + 2, 103, "open-trial");
            top += 42;
        }

        if (Busy || message.Length > 0)
        {
            var status = pending switch
            {
                "checkall" => "Checking installed mods…",
                "browse" or "details" => "Loading from ModDB…",
                "download" or "install" => "Downloading and verifying the ZIP…",
                "plan" => "Downloading ZIPs and checking the dependency plan…",
                _ => Busy ? "Waiting for server…" : message
            };
            top = AddText(composer, status, CairoFont.WhiteDetailText().WithColor(Muted), 0, top, width, 58) + 7;
        }

        Action? restoreScroll = null;
        if (section == Section.Trial) AddTrial(composer, top, width, height);
        else if (section == Section.Plan) restoreScroll = AddPlan(composer, top, width, height);
        else if (section == Section.Installed) restoreScroll = AddInstalled(composer, top, width, height);
        else if (view == View.Versions) AddVersions(composer, top, width, height);
        else if (view == View.Release) AddRelease(composer, top, width, height);
        else restoreScroll = AddBrowse(composer, top, width, height);

        SingleComposer = composer.EndChildElements().Compose(focusFirstElement: false);
        SingleComposer.GetHorizontalTabs("sections").SetValue((int)section, false);
        restoreScroll?.Invoke();
        foreach (var restore in afterCompose) restore();
        focusAfterCompose = null;
        if (focusKey is not null && composer.GetElement(focusKey) is { } target)
        {
            SingleComposer.FocusElement(target.TabIndex);
            ScrollFocusedRow();
        }
    }

    private void SwitchSection(int tab)
    {
        if (Busy || (int)section == tab) return;
        if (tab == (int)Section.Trial)
        {
            Request("status");
            return;
        }
        section = (Section)tab;
        view = View.List;
        ClearVersions();
        message = "";
        if (section == Section.Browse && !catalogLoaded && SearchCatalog(1)) return;
        Redraw();
    }

    private Action? AddInstalled(GuiComposer composer, double top, double width, double height)
    {
        Button(composer, "Check all", () => Request("checkall"), 0, top, 102, "check-all");
        Button(composer, updatesOnly ? "Show all mods" : "Updates available", ToggleUpdates,
            108, top, 156, "updates-filter");
        top += 40;

        var rows = VisibleInventory();
        if (rows.Length == 0)
        {
            var empty = inventoryMessage.Length > 0 ? inventoryMessage : updatesOnly
                ? "No available updates in the last check."
                : "No installed mods to review.";
            AddText(composer, empty, CairoFont.WhiteSmallText(), 0, top, width, 62);
            return null;
        }

        var listWidth = Math.Clamp(width * .35, 111, 253);
        var x = listWidth + 13;
        var panelWidth = width - x;
        var listHeight = Math.Clamp(height - top - 14, 107, 375);
        var restore = AddRows(composer, rows.Select(entry => new Row(entry.Id, entry.Label, Status(entry))).ToArray(),
            installedId, SelectInstalled, installedScroll, offset => installedScroll = offset, "installed-",
            top, listWidth, listHeight);
        if (view == View.Versions)
        {
            AddVersions(composer, top, panelWidth, height, x);
            return restore;
        }
        if (view == View.Release)
        {
            AddRelease(composer, top, panelWidth, height, x);
            return restore;
        }

        var selected = rows.FirstOrDefault(mod => mod.Id == installedId);
        if (selected is null) return restore;

        top = AddText(composer, selected.Label, CairoFont.WhiteSmallText().WithColor(Accent), x, top, panelWidth, 57);
        var lastCheck = DateTimeOffset.TryParseExact(selected.CheckedAt, "O", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var timestamp) ? $" · Checked {timestamp.ToLocalTime():g}" : "";
        top = AddText(composer, Status(selected) + lastCheck, CairoFont.WhiteDetailText(), x, top, panelWidth, 43);
        if (selected.CheckDetail.Length > 0)
            top = AddText(composer, selected.CheckDetail, CairoFont.WhiteDetailText().WithColor(Muted), x, top, panelWidth, 47);
        Button(composer, "Check for update", () => Request("review"), x, top + 6, 141, "check");
        Button(composer, "All versions", () => Request("versions"),
            panelWidth >= 263 ? x + 148 : x, panelWidth >= 263 ? top + 6 : top + 42, 115, "versions");
        return restore;
    }

    private static string Status(InstalledModEntry entry)
    {
        var status = entry.Status.Length > 0 ? entry.Status : "Unchecked";
        if (entry.AvailableVersion.Length > 0) status += $" ({entry.AvailableVersion})";
        return entry.Stale ? status + " · Stale" : status;
    }


    private InstalledModEntry[] VisibleInventory() => updatesOnly
        ? installed.Where(item => item.Status == "Update available").ToArray() : installed;

    private bool ToggleUpdates()
    {
        updatesOnly = !updatesOnly;
        view = View.List;
        installedScroll = 0;
        SelectFirstVisible();
        focusAfterCompose = "updates-filter";
        Redraw();
        return true;
    }

    private void SelectFirstVisible()
    {
        var shown = VisibleInventory();
        if (!shown.Any(entry => entry.Id == installedId))
        {
            installedId = shown.FirstOrDefault()?.Id ?? "";
            if (section == Section.Installed) ClearVersions();
        }
    }

    private bool SelectInstalled(string id)
    {
        if (id == installedId) return true;
        installedId = id;
        view = View.List;
        message = "";
        ClearVersions();
        focusAfterCompose = "installed-" + id;
        Redraw();
        return true;
    }

    private void ClearVersions()
    {
        versions = review = null;
        selectedRelease = versionsPage = 0;
        compatibleOnly = false;
    }

    private void AddVersions(GuiComposer composer, double top, double width, double height, double x = 0)
    {
        Button(composer, "Back", BackToSource, x, top, 66, "back-to-source");
        Button(composer, "Refresh", () => Request("versions"), x + width - 84, top, 84, "refresh-versions");
        top += 40;
        var label = section == Section.Browse ? "Compatible releases" : "Compatible updates";
        Button(composer, compatibleOnly ? "Show all versions" : label, ToggleCompatible, x, top, 171, "compatible");
        top += 40;
        if (versions is null) return;
        if (versions.Presentation is { } context)
            top = AddText(composer, context.Context, CairoFont.WhiteSmallText().WithColor(Accent), x, top, width, 43) + 5;

        var entries = compatibleOnly
            ? versions.Releases.Where(entry => entry.Status is "Compatible update" or "Compatible install").ToArray()
            : versions.Releases;
        if (entries.Length == 0)
        {
            AddText(composer, compatibleOnly ? "No compatible releases." : versions.Presentation?.Summary ?? versions.Text,
                CairoFont.WhiteSmallText(), x, top, width, 66);
            return;
        }

        const int rowHeight = 34;
        var perPage = Math.Clamp((int)((height - top - 42) / rowHeight), 2, 10);
        var pages = (entries.Length - 1) / perPage + 1;
        var revealed = Array.FindIndex(entries, entry => focusAfterCompose == $"release-{entry.Id}");
        if (revealed >= 0) versionsPage = revealed / perPage;
        versionsPage = Math.Clamp(versionsPage, 0, pages - 1);
        foreach (var entry in entries.Skip(versionsPage * perPage).Take(perPage))
        {
            var font = CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Left);
            if (entry.Id == selectedRelease) font.WithColor(Accent);
            var release = entry.Id;
            var text = FitLabel(font, $"{entry.Version}  ·  {entry.Status}", width - 21);
            Button(composer, "  " + text, () => Request("review", release), x, top, width,
                $"release-{release}", font);
            top += rowHeight;
        }
        if (pages > 1)
            AddPager(composer, top, width, $"{versionsPage + 1} / {pages}", versionsPage > 0,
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
        Redraw();
        return true;
    }

    private bool BackToSource()
    {
        view = section == Section.Browse && catalogDetail is not null ? View.Detail : View.List;
        message = "";
        focusAfterCompose = view == View.Detail ? "catalog-versions" : "installed-" + installedId;
        Redraw();
        return true;
    }

    private void AddRelease(GuiComposer composer, double top, double width, double height, double x = 0)
    {
        if (review is null) return;
        var compact = width < 274;
        Button(composer, versions is null ? "All versions" : "Back to versions", BackToVersions,
            x, top, 152, "back-to-versions");
        Button(composer, "Check again", () => Request("review", selectedRelease),
            compact ? x : x + width - 114, compact ? top + 35 : top, 114, "check-again");
        top += compact ? 73 : 40;
        var p = review.Presentation ?? new UpdatePresentation { Heading = "Release check", Summary = review.Text };
        top = AddPresentation(composer, p, top, width, height - 48, x);
        foreach (var action in review.Actions.Where(Labels.ContainsKey))
        {
            Button(composer, Labels[action], () => Confirm(action), x, top, Math.Min(width, 181), action);
            top += 37;
        }
        if (review.ReviewedTarget is { } target)
            Button(composer, target.Kind == "downgrade" ? "Trial older version" : "Add to plan",
                () => AddToPlan(target), x, top, 181, "add-to-plan");
    }

    private bool BackToVersions()
    {
        if (versions is null) return Request("versions");
        view = View.Versions;
        message = "";
        focusAfterCompose = selectedRelease > 0 ? $"release-{selectedRelease}" : "compatible";
        Redraw();
        return true;
    }

    private void AddTrial(GuiComposer composer, double top, double width, double height)
    {
        Button(composer, "Refresh", () => Request("status"), 0, top, 87, "refresh-trial");
        if (trial is null) return;
        var recovery = trial.RecoveryInstructions;
        if (recovery.Length == 0 && trial.Presentation?.DetailsLabel == "Host recovery")
            recovery = trial.Presentation.Details;
        if (recovery.Length > 0)
            Button(composer, "Copy recovery instructions", () => CopyRecovery(recovery), 94, top, 214, "copy-recovery");
        top += 42;

        var presentation = trial.Presentation ?? new UpdatePresentation
        {
            Heading = trial.TrialId.Length == 0 && trial.Text is "No pending update." ? "No update trial" : "Update trial",
            Summary = trial.Text == "No pending update." ? "Verified downloads appear here." : trial.Text
        };
        var actions = trial.Actions.Where(Labels.ContainsKey).ToArray();
        var buttonsPerRow = width >= 565 ? 3 : width >= 373 ? 2 : 1;
        var buttonRows = (actions.Length + buttonsPerRow - 1) / buttonsPerRow;
        top = AddPresentation(composer, presentation, top, width, height - 38 * buttonRows - 10);
        for (var i = 0; i < actions.Length; i++)
        {
            var action = actions[i];
            Button(composer, Labels[action], () => Confirm(action),
                i % buttonsPerRow * 187, top + i / buttonsPerRow * 37, 181, action);
        }
    }

    private bool CopyRecovery(string recovery)
    {
        capi.Forms.SetClipboardText(recovery);
        message = "Recovery instructions copied.";
        focusAfterCompose = "copy-recovery";
        Redraw();
        return true;
    }

    private double AddPresentation(GuiComposer composer, UpdatePresentation content, double top, double width, double height, double x = 0)
    {
        var heading = CairoFont.WhiteMediumText().WithFontSize(19).WithColor(Accent);
        top = AddText(composer, content.Heading, heading, x, top, width, 49);
        top = AddText(composer, content.Context, CairoFont.WhiteSmallText().WithColor(Muted), x, top, width, 40);
        var text = content.Details.Length == 0 ? content.Summary
            : $"{content.Summary}\n\n{content.DetailsLabel}\n{content.Details}";
        if (text.Length > 0)
            top = AddText(composer, text, CairoFont.WhiteSmallText(), x, top + 2, width, Math.Clamp(height - top - 11, 50, 280));
        return top + 9;
    }

    private double AddText(GuiComposer composer, string text, CairoFont font, double x, double top, double width, double maxHeight)
    {
        if (string.IsNullOrWhiteSpace(text)) return top;
        var draw = new TextDrawUtil();
        var textWidth = width - 25;
        var lines = text.Split('\n').SelectMany(line =>
            draw.Lineize(font, line, GuiElement.scaled(textWidth - 3), EnumLinebreakBehavior.AfterCharacter)
                .Select(wrapped => wrapped.Text).DefaultIfEmpty(""));
        var wrappedText = string.Join('\n', lines);
        var measured = Math.Ceiling(draw.GetMultilineTextHeight(font, wrappedText,
            GuiElement.scaled(textWidth), EnumLinebreakBehavior.AfterWord) / GuiElement.scaled(1d)) + 4;
        var viewport = Math.Min(maxHeight, measured);
        if (measured <= viewport)
        {
            composer.AddStaticText(wrappedText, font, ElementBounds.Fixed(x, top, textWidth, measured));
            return top + measured;
        }

        var clip = ElementBounds.Fixed(x, top, textWidth + 3, viewport);
        var bounds = ElementBounds.Fixed(0, 0, textWidth, measured);
        var content = new GuiElementRichtext(capi, [new RichTextComponent(capi, wrappedText, font)], bounds);
        var scrollbar = new PanelScrollbar(capi, offset => Scroll(bounds, offset),
            ElementBounds.Fixed(x + width - 15, top, 13, viewport), clip);
        composer.BeginClip(clip).AddInteractiveElement(content).EndClip()
            .AddInteractiveElement(scrollbar);
        afterCompose.Add(() => scrollbar.SetHeights((float)viewport, (float)measured));
        return top + viewport;
    }

    private readonly record struct Row(string Id, string Label, string Status = "");

    private Action? AddRows(GuiComposer composer, Row[] entries, string selected, System.Func<string, bool> select, float scroll,
        Action<float> setScroll, string keyPrefix, double top, double width, double height)
    {
        var rowHeight = entries.Any(entry => entry.Status.Length > 0) ? 46 : 35;
        var contentHeight = entries.Length * (double)rowHeight;
        var viewportHeight = height - 12;
        var canScroll = contentHeight > viewportHeight;
        var rowWidth = width - (canScroll ? 32 : 16);
        var clip = ElementBounds.Fixed(8, top + 6, rowWidth, viewportHeight);
        var rows = ElementBounds.Fixed(0, 0, rowWidth, contentHeight);
        listRows = rows;
        composer.AddInset(ElementBounds.Fixed(0, top, width, height), 2)
            .BeginClip(clip).BeginChildElements(rows);

        var y = 0d;
        foreach (var entry in entries)
        {
            var isSelected = entry.Id == selected;
            var font = CairoFont.WhiteSmallText().WithFontSize(14).WithOrientation(EnumTextOrientation.Left);
            if (isSelected) font.WithColor(Accent);
            var label = " " + FitLabel(font, entry.Label, rowWidth - 15);
            if (entry.Status.Length > 0)
                label += "\n " + FitLabel(font, entry.Status, rowWidth - 15);
            var button = new GuiElementTextButton(capi, label, font,
                font.Clone().WithColor(GuiStyle.ActiveButtonTextColor), () => !Busy && select(entry.Id),
                ElementBounds.Fixed(0, y, rowWidth, rowHeight - 4), EnumButtonStyle.Small);
            button.SetOrientation(EnumTextOrientation.Left);
            button.SetActive(isSelected);
            button.Enabled = !Busy;
            composer.AddInteractiveElement(button, keyPrefix + entry.Id);
            y += rowHeight;
        }
        composer.EndChildElements().EndClip();

        if (!canScroll)
        {
            setScroll(0);
            return null;
        }

        var scrollbar = new PanelScrollbar(capi, offset =>
        {
            setScroll(offset);
            Scroll(rows, offset);
        }, ElementBounds.Fixed(width - 21, top + 6, 13, viewportHeight), clip);
        composer.AddInteractiveElement(scrollbar, "list-scroll");
        return () =>
        {
            scrollbar.SetHeights((float)viewportHeight, (float)contentHeight);
            scrollbar.CurrentYPosition = Math.Clamp(scroll, 0, (float)(contentHeight - viewportHeight));
            scrollbar.TriggerChanged();
        };
    }

    private void AddPager(GuiComposer composer, double top, double width, string label, bool previous, bool next,
        System.Func<int, bool> move, double x = 0)
    {
        var buttonWidth = width >= 240 ? 86 : 51;
        var margin = buttonWidth + 4;
        composer.AddStaticText(label, CairoFont.WhiteDetailText(), EnumTextOrientation.Center,
            ElementBounds.Fixed(x + margin, top + 5, width - 2 * margin, 25));
        if (previous) Button(composer, width >= 240 ? "Previous" : "Prev", () => move(-1), x, top, buttonWidth, "page-prev");
        if (next) Button(composer, "Next", () => move(1), x + width - buttonWidth, top, buttonWidth, "page-next");
    }

    private void Button(GuiComposer composer, string text, ActionConsumable onClick,
        double x, double y, double width, string key, CairoFont? font = null)
    {
        var bounds = ElementBounds.Fixed(x, y, width, 29);
        composer.AddButton(text, () => !Busy && onClick(), bounds,
            font ?? CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center), EnumButtonStyle.Small, key);
        composer.GetButton(key).Enabled = !Busy;
    }

    private static string FitLabel(CairoFont font, string label, double width)
    {
        label = label.ReplaceLineEndings(" ");
        var lines = new TextDrawUtil().Lineize(font, label, GuiElement.scaled(width - 10), EnumLinebreakBehavior.AfterCharacter);
        return lines.Length > 1 ? lines[0].Text.TrimEnd() + "…" : label;
    }

    public override void OnKeyDown(KeyEvent args)
    {
        if (!Busy && section == Section.Browse && view == View.List && args.KeyCode == (int)GlKeys.Enter
            && SingleComposer?.GetTextInput("catalog-search") is { HasFocus: true })
        {
            args.Handled = SearchCatalog(1);
            return;
        }
        base.OnKeyDown(args);
        ScrollFocusedRow();
    }

    private void ScrollFocusedRow()
    {
        if (listRows is null || SingleComposer?.CurrentTabIndexElement?.Bounds is not { } focused
            || focused.ParentBounds != listRows || SingleComposer.GetScrollbar("list-scroll") is not { } scrollbar)
            return;

        var scroll = scrollbar.CurrentYPosition;
        var window = scrollbar.Bounds.fixedHeight;
        var top = focused.fixedY;
        var bottom = top + focused.fixedHeight;
        if (top >= scroll && bottom <= scroll + window) return;
        scrollbar.CurrentYPosition = (float)(top < scroll ? top : bottom - window);
        scrollbar.TriggerChanged();
    }

    private static void Scroll(ElementBounds bounds, float offset)
    {
        bounds.fixedY = -offset;
        bounds.MarkDirtyRecursive();
        bounds.CalcWorldBounds();
    }

    private sealed class PanelScrollbar(ICoreClientAPI api, Action<float> scroll, ElementBounds track, ElementBounds viewport)
        : GuiElementScrollbar(api, scroll, track)
    {
        public override void OnMouseWheel(ICoreClientAPI api, MouseWheelEventArgs args)
        {
            if (viewport.PointInside(api.Input.MouseX, api.Input.MouseY) || IsPositionInside(api.Input.MouseX, api.Input.MouseY))
                base.OnMouseWheel(api, args);
        }
    }

    private bool Request(string action, int releaseId = 0)
    {
        if (Busy || (action is "details" or "versions" or "review" or "download" or "install") && Selected.Length == 0)
            return false;
        if (action is "download" or "install")
        {
            releaseId = review?.ReleaseId ?? 0;
            if (releaseId <= 0) return false;
        }
        if (action == "review" && releaseId > 0) selectedRelease = releaseId;
        return send(new UpdateRequest
        {
            Action = action, ModId = Selected, ReleaseId = releaseId, TrialId = trial?.TrialId ?? ""
        });
    }

    private bool Confirm(string action)
    {
        var prompt = action switch
        {
            "arm" => "Load these changes on the next restart? Any restart can activate them. Have a restorable world backup and access to the host files.",
            "accept" => "Keep these changes? The updater retains the files needed to roll back.",
            "rollback" => "Restore the prior files? Restart the server to finish rollback. For a set plan, the entire active Mods directory moves aside, including later additions. Restore the world backup if the trial changed persistent data.",
            "close-recovery" => "Close recovery after verifying the restored files? Check the restored mod’s startup separately.",
            _ => null
        };
        if (prompt is null) return Request(action);
        if (trial?.Presentation is { Context.Length: > 0 } presentation)
            prompt = presentation.Context + "\n\n" + prompt;
        confirmation?.Dispose();
        var trialId = trial?.TrialId;
        confirmation = new GuiDialogConfirm(capi, prompt, accepted =>
        {
            if (accepted && IsOpened() && !Busy && trialId == trial?.TrialId) Request(action);
        });
        return confirmation.TryOpen();
    }
}
