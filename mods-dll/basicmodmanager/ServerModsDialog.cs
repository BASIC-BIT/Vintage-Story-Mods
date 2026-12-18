using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace BasicModManager;

internal sealed partial class ServerModsDialog(ICoreClientAPI clientApi, System.Func<UpdateRequest, bool> send,
    System.Func<string, CancellationToken, Task<Discussion>>? readDiscussion = null, bool local = false,
    HttpClient? artworkClient = null) : GuiDialog(clientApi)
{
    private enum Section { Installed, Browse, Plan, Trial }
    private enum View { List, Detail, Versions, Release }
    private sealed record Decision(string Title, string Body, string Details, string Confirm, ActionConsumable Apply,
        bool Caution = false, string? ReturnFocus = null);

    private Section section;
    private View view;
    private UpdateResponse? trial;
    private string trialSummary = "";
    private string trialState = "";
    private string gameVersion = "";
    private string pending = "";
    private string message = "";
    private string feedback = "";
    private bool openedInventory;
    private bool guide;
    private bool recoveryOpen;
    private bool compactDetail;
    private Decision? decision;
    private readonly List<Action> afterCompose = [];
    private ElementBounds? listRows;
    private string[] rowKeys = [];
    private string[] releaseKeys = [];
    private string deferredIssue = "";
    private string? focusAfterCompose;
    private bool redrawPending;

    public override string ToggleKeyCombinationCode => null!;
    internal bool Loading { get; private set; }
    internal bool Busy => pending.Length > 0;
    internal string OpenAction => section == Section.Trial ? "status" : "installed";
    private bool HasTrial => OperatorView.NeedsTrial(trialState, trialSummary);
    private string Selected => section switch
    {
        Section.Browse => catalogId,
        Section.Plan => draftSelection,
        _ => installedId
    };

    internal void Clear()
    {
        report = null;
        CloseComments();
        discussions.Clear();
        ClearInventory();
        ClearVersions();
        ClearCatalog();
        ClearPlan();
        trial = null;
        trialSummary = trialState = gameVersion = pending = message = feedback = deferredIssue = "";
        Loading = openedInventory = guide = recoveryOpen = compactDetail = false;
        section = Section.Installed;
        view = View.List;
        focusAfterCompose = null;
        decision = null;
    }

    internal void ShowOpening(string action)
    {
        Loading = true;
        pending = action;
        message = feedback = "";
        TryOpen();
        Compose();
    }

    internal void SetBusy(string action)
    {
        filterRevision++;
        pending = action;
        message = feedback = "";
        Redraw();
    }

    internal void TimedOut()
    {
        if (Loading)
        {
            pending = "";
            Redraw();
            return;
        }
        if (OperatorView.ChangesFiles(pending) || pending is "status" or "recheck")
        {
            // The server may have changed files. Never reuse an action or recovery map for an uncertain result.
            section = Section.Trial;
            trial = null;
            trialState = "Unknown";
            trialSummary = "Check update status before making another change.";
            recoveryOpen = false;
            message = "The server didn’t reply. Refresh update status to see which files are in place.";
        }
        else
        {
            message = OperatorView.TimeoutMessage(pending);
            switchResult = null;
        }
        if (!IsOpened()) deferredIssue = message;
        pending = "";
        Redraw();
    }

    internal void Receive(UpdateResponse packet)
    {
        Loading = false;
        pending = message = feedback = "";
        if (packet.GameVersion.Length > 0) gameVersion = packet.GameVersion;
        if (packet.TrialState.Length > 0 || packet.TrialSummary.Length > 0 ||
            packet.Action is "installed" or "checkall" or "check" && (packet.InstalledMods.Length > 0 || packet.Text.Length == 0)
            || packet.Action == "status" && packet.Text == "No pending update.")
        {
            trialSummary = packet.TrialSummary;
            trialState = packet.TrialState;
        }

        if (packet.Action is "plan" or "download" or "install" or "arm" or "recheck"
            && packet.Presentation is { ConflictCount: > 0 } conflict)
        {
            report = conflict;
            focusAfterCompose = "report-back";
            if (packet.Action == "plan" && draft.Count > 0)
            {
                section = Section.Plan;
                view = View.List;
                draftFailure = null;
            }
            Compose();
            return;
        }

        switch (packet.Action)
        {
            case "installed":
            case "check":
            case "checkall":
                ReceiveInventory(packet);
                var resume = !openedInventory && HasTrial;
                openedInventory = true;
                if (resume && IsOpened() && OpenTrial()) return;
                break;
            case "browse":
            case "details":
                ReceiveCatalog(packet);
                break;
            case "disable":
            case "enable":
                ReceiveSwitch(packet);
                break;
            case "versions":
                if (packet.Presentation is not null)
                {
                    versions = packet;
                    view = View.Versions;
                    focusAfterCompose = "compatible";
                }
                else message = packet.Text;
                break;
            case "review":
                review = packet;
                if (packet.ReleaseId > 0) selectedRelease = packet.ReleaseId;
                view = View.Release;
                focusAfterCompose = "back-to-versions";
                break;
            case "plan" when packet.TrialId.Length == 0 && draft.Count > 0:
                draftFailure = packet.Presentation ?? new UpdatePresentation { Heading = "Couldn’t verify changes", Summary = packet.Text };
                section = Section.Plan;
                focusAfterCompose = "plan:" + draftSelection;
                break;
            default:
                if (packet.Action == "plan" && packet.TrialId.Length > 0) ClearPlan();
                if (packet.Action == "status" || packet.TrialId.Length > 0 || section == Section.Trial)
                {
                    if (packet.TrialId.Length == 0 && packet.Text != "No pending update.")
                    {
                        trialState = "Unknown";
                        trialSummary = "Refresh update status before making another change.";
                    }
                    trial = packet;
                    recoveryOpen = false;
                    section = Section.Trial;
                    view = View.List;
                    if (packet.Action == "recheck" && packet.Actions.Contains("arm")) feedback = "Files checked again.";
                }
                else message = packet.Text;
                break;
        }
        if (!IsOpened() && message.Length > 0) deferredIssue = message;
        Compose();
    }

    public override void OnGuiClosed()
    {
        CloseComments();
        lookup.Reset();
        decision = null;
        filterRevision++;
        guide = galleryOpen = false;
        editing = null;
        ClearPageImages();
        ClearCatalogPreview();
        focusAfterCompose = null;
        base.OnGuiClosed();
    }

    internal void Redraw()
    {
        if (redrawPending) return;
        redrawPending = true;
        capi.Event.EnqueueMainThreadTask(() =>
        {
            if (redrawPending) Compose();
        }, "basicmodmanager-compose");
    }

    private (int Width, int Height, double Scale) Viewport =>
        (capi.Render.FrameWidth, capi.Render.FrameHeight, GuiElement.scaled(1d));

    private void Compose()
    {
        redrawPending = false;
        if (!IsOpened()) return;
        if (deferredIssue.Length > 0 && !Busy)
        {
            if (message.Length == 0) message = deferredIssue;
            deferredIssue = "";
        }
        afterCompose.Clear();
        SingleComposer?.Dispose();
        listRows = null;
        rowKeys = releaseKeys = [];
        var viewport = Viewport;
        var width = Math.Clamp(viewport.Width / viewport.Scale - 62, 320, 790);
        var height = Math.Clamp(viewport.Height / viewport.Scale - 64, 332, 540);
        var body = ElementBounds.Fixed(0, 0, width, height).WithFixedPadding(GuiStyle.ElementToDialogPadding);
        var composer = capi.Gui.CreateCompo(local ? "basicmodmanager-profile" : "basicmodmanager-dialog", ElementStdBounds.AutosizedMainDialog)
            .AddShadedDialogBG(body, alpha: .93f).AddDialogTitleBar(local ? "My Mods" : "Server Mods", () => TryClose())
            .BeginChildElements(body);

        var bottom = height - 30;
        if (Loading)
        {
            if (Busy)
                Caption(composer, local ? "Reading your Mods folder…" : "Reading server mods…", Title(), 0, bottom / 2, width, EnumTextOrientation.Center);
            else
                AddEmpty(composer, "The server didn’t reply", message.Length > 0 ? message : "Refresh the list or reconnect to the server.",
                    "Refresh", () => Request(OpenAction), 69, width, bottom);
        }
        else if (pending is "install" or "download" or "plan")
        {
            AddDownload(composer, width, bottom);
        }
        else if (decision is { } prompt)
        {
            AddDecision(composer, prompt, width, bottom);
        }
        else
        {
            AddNavigation(composer, width);
            var top = 69d;
            if (guide)
                AddGuide(composer, top, width, bottom);
            else if (ShowingComments)
                AddComments(composer, top, width, bottom);
            else if (report is { } problem)
                AddReport(composer, problem, top, width, bottom);
            else
            {
                if (HasTrial && section != Section.Trial && height >= 410)
                {
                    RaisedPanel(composer, 0, top, width, 37);
                    Caption(composer, trialSummary, Detail(Accent), 10, top + 10, width - 134);
                    Button(composer, "View status", OpenTrial, width - 113, top + 3, 109, "open-trial");
                    top += 45;
                }
                if (message.Length > 0)
                    top = AddText(composer, message, Detail(Warning), 0, top, width, height < 410 ? 32 : 55) + 6;

                if (section == Section.Trial) AddTrial(composer, top, width, bottom);
                else if (section == Section.Plan && view == View.List) AddPlan(composer, top, width, bottom);
                else if (section == Section.Installed) AddInstalled(composer, top, width, bottom);
                else if (view == View.Versions) AddVersions(composer, top, width, bottom);
                else if (view == View.Release) AddRelease(composer, top, width, bottom);
                else AddBrowse(composer, top, width, bottom);
            }
        }

        if (!Loading && pending is not ("install" or "download" or "plan")) AddFooter(composer, width, height);
        SingleComposer = composer.EndChildElements().Compose(focusFirstElement: false);
        // The game scales the existing controls on resize. Reflow the panels and the cached help hint too.
        composer.OnComposed += () =>
        {
            if (Viewport == viewport) return;
            if (composer.GetElement("guide")?.HasFocus == true) focusAfterCompose ??= "guide";
            Redraw();
        };
        foreach (var restore in afterCompose) restore();
        if (!Busy && focusAfterCompose is { } key && composer.GetElement(key) is { Focusable: true } target)
        {
            SingleComposer.FocusElement(target.TabIndex);
            if (target is GuiElementTextInput input && searchCaret is { } caret) input.SetCaretPos(caret);
            ScrollFocusedRow();
        }
        focusAfterCompose = null;
        searchCaret = null;
    }

    private void AddNavigation(GuiComposer composer, double width)
    {
        var gap = width < 600 ? 3 : 6;
        const int guideWidth = 31;
        var tiny = width < 385;
        var shortLabels = width < 500;
        var showCounts = width >= 425;
        var tabs = Math.Min(685, width - guideWidth - 5 * gap);
        var installedWidth = shortLabels ? 53 : 82;
        var updatesWidth = showCounts ? shortLabels ? 108 : 120 : 76;
        var browseWidth = width < 355 ? 31 : width < 600 ? 67 : 123;
        var changesWidth = shortLabels ? 79 : 109;
        var statusWidth = tiny ? 31 : shortLabels ? 59 : 76;
        var extra = (tabs - installedWidth - updatesWidth - browseWidth - changesWidth - statusWidth) / 5;
        var x = 0d;

        void Tab(Section target, string title, int size, Icon icon, bool updates = false)
        {
            var active = section == target && (target != Section.Installed || updates == updatesOnly) && !guide;
            var key = updates ? "updates-filter" : "section-" + target;
            var iconOnly = size == 31;
            var tab = Button(composer, iconOnly ? "" : title, () => SwitchSection(target, updates), x, 26,
                size + extra, key, active ? Style.SelectedTab : Style.Tab,
                icon: width >= 665 || iconOnly ? icon : Icon.None);
            if (iconOnly) Hint(tab, title, key + "-hint");
            x += size + extra + gap;
        }

        void Hint(Choice button, string text, string key)
        {
            var hint = new GuiElementHoverText(capi, text, Detail(White), 130,
                ElementBounds.Fixed(width - 177, width - x >= 177 && key == "guide-hint" ? 27 : -8, 130, 26));
            hint.SetAutoDisplay(false);
            hint.SetFollowMouse(false);
            button.Hint = hint;
            composer.AddInteractiveElement(hint, key);
        }

        Tab(Section.Installed, shortLabels ? "Mods" : "Installed", installedWidth, Icon.Package);
        Tab(Section.Installed, OperatorView.UpdatesTab(installed, showCounts), updatesWidth, Icon.Up, updates: true);
        Tab(Section.Browse, width < 600 ? "Browse" : "Browse ModDB", browseWidth, Icon.Search);
        Tab(Section.Plan, shortLabels || draft.Count == 0 ? "Changes" : $"Changes ({draft.Count})", changesWidth, Icon.Changes);
        Tab(Section.Trial, HasTrial && !shortLabels ? "Status •" : "Status", statusWidth, Icon.Clock);
        var help = Button(composer, "?", ToggleGuide, width - guideWidth, 26, guideWidth, "guide",
            guide ? Style.SelectedTab : Style.Tab, icon: Icon.Help);
        Hint(help, "How updates work", "guide-hint");
    }

    private void AddFooter(GuiComposer composer, double width, double height)
    {
        var status = pending switch
        {
            "checkall" or "check" => "Loading releases from ModDB…",
            "versions" => "Finding public releases…",
            "review" => local ? "Checking this release against your mods…" : "Checking this release against your server…",
            "browse" when catalog.Length == 0 => "",
            "browse" when requestedQuery is { } query && query.Page != catalogPage => $"Loading page {query.Page}…",
            "browse" => "Searching ModDB…",
            "details" => "Loading mod details…",
            "status" => "Reading update status…",
            "arm" => "Checking the files for the next restart…",
            "rollback" => "Restoring the previous files…",
            "disable" or "enable" => "Saving the disabled mods list…",
            _ when Busy => local ? "Reading mod details…" : "Waiting for the server…",
            _ when feedback.Length > 0 => feedback,
            _ when decision is not null || guide || report is not null || recoveryOpen && section == Section.Trial => "",
            _ when ShowingComments => "",
            _ when section == Section.Installed && view == View.List && !compactDetail => InventorySummary(),
            _ when section == Section.Plan && view == View.List && draft.Count > 0 => "Selections expire on disconnect.",
            _ => ""
        };
        var showGame = gameVersion.Length > 0 && width >= 555;
        Caption(composer, status, Detail(Busy ? Accent : feedback.Length > 0 ? Positive : Muted),
            0, height - 18, width - (showGame ? 162 : 0));
        if (showGame)
            Caption(composer, $"Vintage Story {gameVersion}", Detail(), width - 157, height - 18, 157, EnumTextOrientation.Right);
    }

    private bool SwitchSection(Section tab, bool updates = false)
    {
        if (Busy) return false;
        CloseComments();
        filterRevision++;
        report = null;
        editing = null;
        galleryOpen = false;
        guide = recoveryOpen = false;
        message = feedback = "";
        switchResult = null;
        if (tab == Section.Trial) return OpenTrial();
        if (tab == Section.Installed && updatesOnly != updates) SwitchInventory(updates);
        if (tab != section || view != View.List || compactDetail)
        {
            section = tab;
            view = View.List;
            compactDetail = false;
            ClearVersions();
        }
        if (section == Section.Plan && draft.Count > 0) focusAfterCompose = "plan:" + draftSelection;
        if (section == Section.Browse && !catalogLoaded && SearchCatalog(1)) return true;
        Redraw();
        return true;
    }

    private bool OpenTrial()
    {
        section = Section.Trial;
        view = View.List;
        report = null;
        editing = null;
        galleryOpen = false;
        guide = recoveryOpen = false;
        trial = null;
        return Request("status");
    }

    private bool Request(string action, int releaseId = 0)
    {
        if (Busy || (action is "check" or "details" or "versions" or "review" or "download" or "install") && Selected.Length == 0)
            return false;
        if (action is "download" or "install")
        {
            releaseId = review?.ReleaseId ?? 0;
            if (releaseId <= 0 || review?.ReviewedTarget?.ModId != Selected) return false;
        }
        if (action == "review") selectedRelease = releaseId;
        return Dispatch(new UpdateRequest
        {
            Action = action,
            ModId = Selected,
            ReleaseId = releaseId,
            TrialId = trial?.TrialId ?? ""
        });
    }

    private bool Dispatch(UpdateRequest request)
    {
        if (Busy) return false;
        if (send(request)) return true;
        message = local ? "Couldn’t open your mods. Rejoin a world to continue." : "Couldn’t reach the server. Reconnect to continue.";
        Redraw();
        return false;
    }

    public override bool OnEscapePressed()
    {
        if (Busy || Loading) return TryClose();
        if (decision is not null) CancelDecision();
        else if (guide) ToggleGuide();
        else if (ShowingComments) BackFromComments();
        else if (report is not null) BackFromReport();
        else if (galleryOpen) ToggleGallery();
        else if (editing is not null) BackFromFilters();
        else if (section == Section.Trial && recoveryOpen) ToggleRecovery();
        else if (view == View.Release && versions is not null) BackToVersions();
        else if (view is View.Versions or View.Release) BackToSource();
        else if (section == Section.Browse && view == View.Detail) BackToBrowse();
        else if (section == Section.Installed && compactDetail) BackToInstalled();
        else if (section == Section.Installed && inventorySearch.Length > 0) ResetFilters();
        else if (section == Section.Installed && updatesOnly) SwitchSection(Section.Installed);
        else return base.OnEscapePressed();
        // GuiManager retries this index if true, assuming the dialog was removed.
        return false;
    }

    public override void OnKeyDown(KeyEvent args)
    {
        if (!Busy && !guide && report is null && !Loading && decision is null && args.CtrlPressed && args.KeyCode == (int)GlKeys.F
            && section is Section.Installed or Section.Browse
            && SingleComposer?.GetElement(section == Section.Installed ? "installed-search" : "catalog-search") is GuiElementTextInput box)
        {
            args.Handled = SingleComposer.FocusElement(box.TabIndex);
            return;
        }
        if (!Busy && !guide && report is null && !Loading && decision is null && SingleComposer?.CurrentTabIndexElement is { } current)
        {
            if (args.KeyCode == (int)GlKeys.Enter && current is GuiElementTextInput)
            {
                if (editing is not null)
                {
                    if (choosing is null) ApplyFilters();
                    else ApplyPickerSearch(true);
                }
                else if (section == Section.Browse) SearchCatalog(1);
                else if (section == Section.Installed) ApplyInventoryFilter(focusList: true);
                args.Handled = true;
                return;
            }
            if (MoveFocus(current, args))
            {
                args.Handled = true;
                ScrollFocusedRow();
                return;
            }
        }
        base.OnKeyDown(args);
        ScrollFocusedRow();
    }

    private bool MoveFocus(GuiElement current, KeyEvent args)
    {
        var key = (GlKeys)args.KeyCode;
        bool Focus(string id) => SingleComposer.GetElement(id) is { Focusable: true } target
            && SingleComposer.FocusElement(target.TabIndex);
        if (current is GuiElementTextInput)
        {
            if (key != GlKeys.Down) return false;
            if (editing is not null && choosing is not null)
            {
                ApplyPickerSearch(true);
                return true;
            }
            if (section == Section.Installed)
            {
                ApplyInventoryFilter(focusList: true);
                return true;
            }
            return rowKeys.Length > 0 && Focus(rowKeys[0]);
        }

        var inRows = listRows is not null && current.Bounds.ParentBounds == listRows;
        if (inRows && key == GlKeys.Tab)
        {
            // A long list is one Tab stop. Let the composer move from its edge to the next control.
            Focus(args.ShiftPressed ? rowKeys[0] : rowKeys[^1]);
            return false;
        }
        var selectedKey = section == Section.Plan ? "plan:" + draftSelection
            : section == Section.Installed ? "installed:" + installedId : "catalog:" + catalogId;
        if (inRows && key == GlKeys.Right)
        {
            var listOnly = section == Section.Browse && !splitCatalog
                || section == Section.Installed && view == View.List && SingleComposer.GetElement("versions") is null;
            if (current is Choice row && (listOnly || SingleComposer.GetElement(selectedKey) != current))
                return row.Activate();
            if (section == Section.Installed) return Focus("check") || Focus("versions") || Focus("back-to-versions") || Focus("compatible");
            if (section == Section.Browse) return Focus("catalog-versions");
            if (section == Section.Plan) return Focus("prepare-plan");
        }
        if (key == GlKeys.Left && rowKeys.Length > 0 && current is Choice)
        {
            return Focus(selectedKey);
        }
        if (key is not (GlKeys.Up or GlKeys.Down or GlKeys.Home or GlKeys.End)) return false;
        var group = inRows ? rowKeys : releaseKeys;
        var index = Array.FindIndex(group, name => SingleComposer.GetElement(name) == current);
        if (index < 0) return false;
        return Focus(group[key switch
        {
            GlKeys.Home => 0,
            GlKeys.End => group.Length - 1,
            GlKeys.Down => Math.Min(group.Length - 1, index + 1),
            _ => Math.Max(0, index - 1)
        }]);
    }
}
