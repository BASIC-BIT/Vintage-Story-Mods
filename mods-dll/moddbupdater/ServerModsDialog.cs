using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog(ICoreClientAPI clientApi, System.Func<UpdateRequest, bool> send) : GuiDialog(clientApi)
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
            trialSummary = "Check the trial before making another change.";
            recoveryOpen = false;
            message = "The server didn’t reply. Refresh Trial to see which files are in place.";
        }
        else message = "The server didn’t reply. Try again.";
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
            case "plan" when packet.TrialId.Length == 0:
                draftFailure = packet.Presentation ?? new UpdatePresentation { Heading = "Plan unavailable", Summary = packet.Text };
                section = Section.Plan;
                focusAfterCompose = "plan-" + draftSelection;
                break;
            default:
                if (packet.Action == "plan" && packet.TrialId.Length > 0) ClearPlan();
                if (packet.Action == "status" || packet.TrialId.Length > 0 || section == Section.Trial)
                {
                    if (packet.TrialId.Length == 0 && packet.Text != "No pending update.")
                    {
                        trialState = "Unknown";
                        trialSummary = "Refresh Trial before making another change.";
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
        decision = null;
        filterRevision++;
        guide = false;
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
        }, "moddbupdater-compose");
    }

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
        var scale = GuiElement.scaled(1d);
        var width = Math.Clamp(capi.Render.FrameWidth / scale - 62, 320, 790);
        var height = Math.Clamp(capi.Render.FrameHeight / scale - 64, 332, 540);
        var body = ElementBounds.Fixed(0, 0, width, height).WithFixedPadding(GuiStyle.ElementToDialogPadding);
        var composer = capi.Gui.CreateCompo("moddbupdater-dialog", ElementStdBounds.AutosizedMainDialog)
            .AddShadedDialogBG(body, alpha: .93f).AddDialogTitleBar("Server Mods", () => TryClose())
            .BeginChildElements(body);

        var bottom = height - 30;
        if (Loading)
        {
            if (Busy)
                Caption(composer, "Reading server mods…", Title(), 0, bottom / 2, width, EnumTextOrientation.Center);
            else
                AddEmpty(composer, "The server didn’t reply", message.Length > 0 ? message : "Try again or reconnect to the server.",
                    "Try again", () => Request(OpenAction), 69, width, bottom);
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
            else
            {
                if (HasTrial && section != Section.Trial && height >= 410)
                {
                    composer.AddInset(ElementBounds.Fixed(0, top, width, 37), 2);
                    Caption(composer, trialSummary, Detail(Accent), 10, top + 10, width - 134);
                    Button(composer, "Open trial", OpenTrial, width - 113, top + 3, 109, "open-trial");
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
        var narrow = width < 510;
        var gap = narrow ? 3 : 6;
        var mini = width < 405;
        var guideWidth = mini ? 47 : narrow ? 56 : 116;
        var tabs = Math.Min(507, width - guideWidth - 4 * gap);
        void Tab(Section target, string title, double position, double size, int index)
        {
            Button(composer, title, () => SwitchSection(target), position * tabs + index * gap, 26, size * tabs,
                "section-" + target, section == target && !guide ? Style.SelectedTab : Style.Tab);
        }
        var installedEnd = mini ? .286 : .28;
        var browseEnd = mini ? .543 : .60;
        var planEnd = mini ? .792 : .82;
        var plan = draft.Count == 0 ? "Plan" : mini ? $"Plan {draft.Count}" : $"Plan ({draft.Count})";
        Tab(Section.Installed, "Installed", 0, installedEnd, 0);
        Tab(Section.Browse, narrow ? "Browse" : "Browse ModDB", installedEnd, browseEnd - installedEnd, 1);
        Tab(Section.Plan, plan, browseEnd, planEnd - browseEnd, 2);
        Tab(Section.Trial, HasTrial ? "Trial •" : "Trial", planEnd, 1 - planEnd, 3);
        Button(composer, narrow ? "Help" : "How it works",
            ToggleGuide, width - guideWidth, 26, guideWidth, "guide", guide ? Style.SelectedTab : Style.Secondary);
    }

    private void AddFooter(GuiComposer composer, double width, double height)
    {
        var status = pending switch
        {
            "checkall" => "Checking eligible mods on ModDB…",
            "check" => "Checking this mod on ModDB…",
            "versions" => "Finding public releases…",
            "review" => "Checking this release against your server…",
            "browse" or "details" => "Loading from ModDB…",
            "status" => "Reading trial status…",
            "arm" => "Checking the files for the next restart…",
            "rollback" => "Restoring the previous files…",
            _ when Busy => "Waiting for the server…",
            _ when feedback.Length > 0 => feedback,
            _ when decision is not null || guide || recoveryOpen && section == Section.Trial => "Esc to go back",
            _ when section == Section.Installed && view == View.List && !compactDetail => InventorySummary(),
            _ when section == Section.Plan && view == View.List => "Your draft stays here until you leave the server.",
            _ when section == Section.Browse && view == View.List => "Select a mod for details and versions.",
            _ when section == Section.Trial => trial is null ? "" : OperatorView.TrialHint(trialState, trial.Actions),
            _ => "Esc to go back"
        };
        var showGame = gameVersion.Length > 0 && width >= 555;
        Caption(composer, status, Detail(Busy ? Accent : feedback.Length > 0 ? Positive : Muted),
            0, height - 18, width - (showGame ? 162 : 0));
        if (showGame)
            Caption(composer, $"Vintage Story {gameVersion}", Detail(), width - 157, height - 18, 157, EnumTextOrientation.Right);
    }

    private bool SwitchSection(Section tab)
    {
        if (Busy) return false;
        filterRevision++;
        guide = recoveryOpen = false;
        message = feedback = "";
        if (tab == Section.Trial) return OpenTrial();
        if (tab != section || view != View.List || compactDetail)
        {
            section = tab;
            view = View.List;
            compactDetail = false;
            ClearVersions();
        }
        if (section == Section.Plan && draft.Count > 0) focusAfterCompose = "plan-" + draftSelection;
        if (section == Section.Browse && !catalogLoaded && SearchCatalog(1)) return true;
        Redraw();
        return true;
    }

    private bool OpenTrial()
    {
        section = Section.Trial;
        view = View.List;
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
            Action = action, ModId = Selected, ReleaseId = releaseId, TrialId = trial?.TrialId ?? ""
        });
    }

    private bool Dispatch(UpdateRequest request)
    {
        if (Busy) return false;
        if (send(request)) return true;
        message = "Couldn’t reach the server. Reconnect and try again.";
        Redraw();
        return false;
    }

    public override bool OnEscapePressed()
    {
        if (Busy || Loading) return TryClose();
        if (decision is not null) CancelDecision();
        else if (guide) ToggleGuide();
        else if (section == Section.Trial && recoveryOpen) ToggleRecovery();
        else if (view == View.Release && versions is not null) BackToVersions();
        else if (view is View.Versions or View.Release) BackToSource();
        else if (section == Section.Browse && view == View.Detail) BackToBrowse();
        else if (section == Section.Installed && compactDetail) BackToInstalled();
        else if (section == Section.Installed && (inventorySearch.Length > 0 || updatesOnly)) ResetFilters();
        else return base.OnEscapePressed();
        // GuiManager retries this index if true, assuming the dialog was removed.
        return false;
    }

    public override void OnKeyDown(KeyEvent args)
    {
        if (!Busy && !guide && !Loading && decision is null && args.CtrlPressed && args.KeyCode == (int)GlKeys.F
            && section is Section.Installed or Section.Browse
            && SingleComposer?.GetElement(section == Section.Installed ? "installed-search" : "catalog-search") is GuiElementTextInput box)
        {
            args.Handled = SingleComposer.FocusElement(box.TabIndex);
            return;
        }
        if (!Busy && !guide && !Loading && decision is null && SingleComposer?.CurrentTabIndexElement is { } current)
        {
            if (args.KeyCode == (int)GlKeys.Enter && current is GuiElementTextInput)
            {
                if (section == Section.Browse) SearchCatalog(1);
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
        var selectedKey = section == Section.Plan ? "plan-" + draftSelection
            : section == Section.Installed ? "installed-" + installedId : "catalog-" + catalogId;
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
