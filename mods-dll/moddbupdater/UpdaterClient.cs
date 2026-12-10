using thebasics.Utilities.Network;
using Vintagestory.API.Client;

namespace ModDbUpdater;

internal sealed class UpdaterClient : IDisposable
{
    private const string Hotkey = "moddbupdater-open";
    private readonly ICoreClientAPI api;
    private readonly SafeClientNetworkChannel safe;
    private readonly ServerModsDialog dialog;
    private int sequence;
    private bool awaitingOpen;

    internal UpdaterClient(ICoreClientAPI api, IClientNetworkChannel channel)
    {
        this.api = api;
        safe = new SafeClientNetworkChannel(channel, api);
        dialog = new ServerModsDialog(api, Send);
        channel.SetMessageHandler<UpdateResponse>(Receive);
        api.Input.RegisterHotKey(Hotkey, "Server Mods", GlKeys.U, HotkeyType.HelpAndOverlays,
            ctrlPressed: true, shiftPressed: true);
        api.Input.SetHotKeyHandler(Hotkey, _ =>
        {
            if (dialog.IsOpened()) return dialog.TryClose();
            if (!safe.IsConnected) return false;
            awaitingOpen = true;
            Send("installed", "", 0, "");
            return true;
        });
        api.Event.LeaveWorld += Reset;
    }

    private bool Send(string action, string id, int release, string trial)
    {
        if (!safe.IsConnected) return false;
        var request = ++sequence;
        safe.SendPacketSafely(new UpdateRequest
        {
            Action = action, ModId = id, ReleaseId = release, TrialId = trial, Sequence = request
        });
        if (dialog.IsOpened()) dialog.SetBusy(true);
        api.Event.RegisterCallback(_ =>
        {
            if (request == sequence && dialog.Busy)
                dialog.Receive(new UpdateResponse { Text = "No reply yet. Refresh pending status before trying again." });
        }, action == "download" ? 725_000 : 125_000);
        return true;
    }

    private void Receive(UpdateResponse packet)
    {
        if (packet.Sequence != sequence || packet.Action == "access" && packet.Allowed) return;
        if (!packet.Allowed)
        {
            Reset();
            return;
        }
        if (awaitingOpen)
        {
            awaitingOpen = false;
            if (packet.Action != "installed") return;
            dialog.TryOpen();
        }
        if (dialog.IsOpened()) dialog.Receive(packet);
    }

    private void Reset()
    {
        awaitingOpen = false;
        sequence++;
        dialog.TryClose();
        dialog.Clear();
    }

    public void Dispose()
    {
        api.Event.LeaveWorld -= Reset;
        Reset();
        safe.Dispose();
        dialog.Dispose();
    }
}

internal sealed class ServerModsDialog(ICoreClientAPI clientApi, Func<string, string, int, string, bool> send) : GuiDialog(clientApi)
{
    private static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["download"] = "Download and verify", ["arm"] = "Load on next restart", ["recheck"] = "Revalidate",
        ["cancel"] = "Withdraw trial", ["discard"] = "Discard ZIP", ["accept"] = "Keep update",
        ["rollback"] = "Roll back", ["resume"] = "Resume recovery", ["close-recovery"] = "Close recovery"
    };

    private static readonly double[] Accent = [.96, .80, .53, 1d];
    private static readonly double[] Muted = [.88, .83, .74, 1d];
    private UpdateResponse result = new();
    private InstalledModEntry[] installed = [];
    private string selected = "";
    private bool trialView;
    private float installedScroll;
    private ElementBounds? installedRows;
    private int versionsPage;
    private GuiDialogConfirm? confirmation;

    public override string ToggleKeyCombinationCode => null!;
    internal bool Busy { get; private set; }

    internal void Clear()
    {
        result = new();
        installed = [];
        selected = "";
        trialView = false;
        installedScroll = 0;
        installedRows = null;
        versionsPage = 0;
        Busy = false;
    }

    internal void SetBusy(bool busy)
    {
        Busy = busy;
        capi.Event.EnqueueMainThreadTask(Compose, "moddbupdater-busy");
    }

    internal void Receive(UpdateResponse packet)
    {
        result = packet;
        if (packet.Action == "installed")
        {
            trialView = false;
            installed = (packet.InstalledMods ?? []).DistinctBy(item => item.Id).ToArray();
            if (!installed.Any(item => item.Id == selected))
            {
                selected = installed.FirstOrDefault()?.Id ?? "";
                installedScroll = 0;
                versionsPage = 0;
            }
        }
        else if (packet.Action == "status" || !string.IsNullOrEmpty(packet.TrialId))
        {
            trialView = true;
        }
        Busy = false;
        Compose();
    }

    public override void OnGuiClosed()
    {
        confirmation?.TryClose();
        confirmation?.Dispose();
        confirmation = null;
        base.OnGuiClosed();
    }

    private void Compose()
    {
        if (!IsOpened()) return;

        SingleComposer?.Dispose();
        var showInstalled = !trialView && installed.Length > 0;
        var viewHeight = capi.Render.FrameHeight / GuiElement.scaled(1d);
        var width = Math.Clamp(capi.Render.FrameWidth / GuiElement.scaled(1d) - 56, 460, showInstalled ? 780 : 620);
        installedRows = null;
        var body = ElementStdBounds.DialogBackground().WithFixedPadding(GuiStyle.ElementToDialogPadding);
        var composer = capi.Gui.CreateCompo("moddbupdater-dialog", ElementStdBounds.AutosizedMainDialog)
            .AddShadedDialogBG(body).AddDialogTitleBar("Server Mods", () => TryClose())
            .BeginChildElements(body);
        GuiTab[] tabs = [new() { Name = "Installed", DataInt = 0 }, new() { Name = "Update trial", DataInt = 1 }];
        composer.AddHorizontalTabs(tabs, ElementBounds.Fixed(0, 27, 275, 32), tab =>
        {
            if (!Busy) Send(tab == 0 ? "installed" : "status");
        }, CairoFont.WhiteSmallText(), CairoFont.WhiteSmallText().WithColor(Accent), "sections");

        composer.GetHorizontalTabs("sections").Enabled = !Busy;

        if (Busy)
        {
            composer.AddStaticText("Waiting for server…", CairoFont.WhiteDetailText().WithColor(Muted),
                EnumTextOrientation.Right, ElementBounds.Fixed(width - 165, 35, 165, 22));
        }
        else if (trialView)
        {
            composer.AddSmallButton("Refresh", () => Send("status"),
                ElementBounds.Fixed(width - 98, 26, 98, 32));
        }
        else if (showInstalled)
        {
            composer.AddSmallButton(result.Action == "versions" ? "Refresh versions" : "All versions",
                () => Send("versions"), ElementBounds.Fixed(width - 144, 26, 144, 32));
        }

        const double topOfPanel = 70;
        var top = topOfPanel;
        var x = 0d;
        var panelWidth = width;
        var listHeight = 0d;
        Action? restoreInstalledScroll = null;
        if (showInstalled)
        {
            var listWidth = Math.Clamp(width * .32, 146, 248);
            var maximumHeight = Math.Clamp(viewHeight - 185, 184, 310);
            listHeight = Math.Clamp(installed.Length * 36d + 16, 184, maximumHeight);
            restoreInstalledScroll = AddInstalledList(composer, listWidth, topOfPanel, listHeight);
            x = listWidth + 16;
            panelWidth = width - x;
        }

        var presentation = result.Presentation ?? Summary();
        var mainFont = CairoFont.WhiteSmallText();
        var headingFont = CairoFont.WhiteMediumText().WithFontSize(21).WithColor(Accent);
        var textWidth = panelWidth - 32;
        var headingHeight = Measure(headingFont, presentation.Heading, textWidth);
        var contextHeight = string.IsNullOrEmpty(presentation.Context) ? 0
            : Measure(mainFont, presentation.Context, textWidth) + 4;
        var summaryHeight = Measure(mainFont, presentation.Summary, textWidth);
        var cardHeight = 26 + headingHeight + contextHeight + summaryHeight;
        composer.AddInset(ElementBounds.Fixed(x, top, panelWidth, cardHeight), 2)
            .AddStaticText(presentation.Heading, headingFont, ElementBounds.Fixed(x + 16, top + 12, textWidth, headingHeight));
        var textTop = top + 14 + headingHeight;
        if (contextHeight > 0)
            composer.AddStaticText(presentation.Context, CairoFont.WhiteSmallText().WithColor(Muted),
                ElementBounds.Fixed(x + 16, textTop, textWidth, contextHeight));
        composer.AddStaticText(presentation.Summary, mainFont,
            ElementBounds.Fixed(x + 16, textTop + contextHeight, textWidth, summaryHeight));

        top += cardHeight + 14;
        var details = presentation.Details;
        GuiElementRichtext? detailsText = null;
        var detailsHeight = 0d;
        if (!string.IsNullOrWhiteSpace(details))
        {
            composer.AddStaticText(presentation.DetailsLabel, CairoFont.WhiteSmallText().WithColor(Accent),
                ElementBounds.Fixed(x + 2, top, textWidth, 24));
            top += 26;
            var detailsFont = CairoFont.WhiteSmallText().WithLineHeightMultiplier(1.16);
            var detailsWidth = panelWidth - 54;
            var textDraw = new TextDrawUtil();
            details = string.Join('\n', details.Split('\n').SelectMany(line =>
                line.StartsWith('/') || line.Contains(":\\", StringComparison.Ordinal)
                    ? textDraw.Lineize(detailsFont, line, GuiElement.scaled(detailsWidth - 8), EnumLinebreakBehavior.AfterCharacter)
                        .Select(wrapped => wrapped.Text)
                    : [line]));
            var measuredHeight = Measure(detailsFont, details, detailsWidth);
            var available = viewHeight - top - 90;
            detailsHeight = Math.Min(measuredHeight, Math.Clamp(available, 74, 185));
            composer.AddInset(ElementBounds.Fixed(x, top, panelWidth, detailsHeight + 20), 2);

            var clip = ElementBounds.Fixed(x + 12, top + 10, panelWidth - 42, detailsHeight);
            detailsText = new GuiElementRichtext(capi, [new RichTextComponent(capi, details, detailsFont)],
                ElementBounds.Fixed(0, 0, detailsWidth, measuredHeight));
            var scrolledBounds = detailsText.Bounds;
            composer.BeginClip(clip).AddInteractiveElement(detailsText, "details").EndClip();
            if (measuredHeight > detailsHeight)
            {
                composer.AddInteractiveElement(new PanelScrollbar(capi, offset => Scroll(scrolledBounds, offset),
                    ElementBounds.Fixed(width - 25, top + 10, 13, detailsHeight), clip), "details-scroll");
            }
            top += detailsHeight + 34;
        }

        if (showInstalled && result.Action == "versions" && result.Releases is { Length: > 0 })
            AddVersions(composer, x, top, panelWidth, viewHeight);

        var actions = (result.Actions ?? []).Where(Labels.ContainsKey).ToArray();
        if (actions.Length > 0)
        {
            for (var index = 1; index < actions.Length; index++)
            {
                var secondary = actions[index];
                composer.AddSmallButton(Labels[secondary], () => Confirm(secondary),
                    ElementBounds.Fixed(x + (index - 1) * 137, top, 129, 34), key: secondary);
                composer.GetButton(secondary).Enabled = !Busy;
            }
            var primary = actions[0];
            composer.AddButton(Labels[primary], () => Confirm(primary), ElementBounds.Fixed(width - 179, top, 179, 34),
                CairoFont.WhiteSmallText().WithColor(Accent).WithOrientation(EnumTextOrientation.Center), key: primary);
            composer.GetButton(primary).Enabled = !Busy;
        }

        if (showInstalled && result.Action != "versions")
        {
            var hasReview = actions.Contains("download");
            var checkBounds = hasReview
                ? ElementBounds.Fixed(x, top, 106, 34)
                : ElementBounds.Fixed(width - 149, Math.Max(top, topOfPanel + listHeight - 34), 149, 34);
            composer.AddSmallButton(hasReview ? "Check again" : "Check for update",
                () => Send("review", hasReview ? result.ReleaseId : 0), checkBounds, key: "check");
            composer.GetButton("check").Enabled = !Busy;
        }

        SingleComposer = composer.EndChildElements().Compose(focusFirstElement: false);
        restoreInstalledScroll?.Invoke();
        SingleComposer.GetHorizontalTabs("sections").SetValue(trialView ? 1 : 0, false);
        if (detailsText is not null && SingleComposer.GetScrollbar("details-scroll") is { } scrollbar)
            scrollbar.SetHeights((float)detailsHeight, (float)detailsText.Bounds.fixedHeight);
    }

    private Action? AddInstalledList(GuiComposer composer, double width, double top, double height)
    {
        const int rowHeight = 36;
        var contentHeight = installed.Length * (double)rowHeight;
        var viewportHeight = height - 16;
        var canScroll = contentHeight > viewportHeight;
        var rowWidth = width - (canScroll ? 35 : 16);
        var clip = ElementBounds.Fixed(8, top + 8, rowWidth, viewportHeight);
        var rows = ElementBounds.Fixed(0, 0, rowWidth, contentHeight);
        installedRows = rows;
        composer.AddInset(ElementBounds.Fixed(0, top, width, height), 2)
            .BeginClip(clip).BeginChildElements(rows);

        var y = 0d;
        var textDraw = new TextDrawUtil();
        foreach (var entry in installed)
        {
            var isSelected = entry.Id == selected;
            var font = CairoFont.WhiteSmallText().WithFontSize(14).WithOrientation(EnumTextOrientation.Left);
            if (isSelected) font.WithColor(Accent);
            var label = FitLabel(textDraw, font, entry.Label, rowWidth - 18);
            var button = new GuiElementTextButton(capi, " " + label, font,
                font.Clone().WithColor(GuiStyle.ActiveButtonTextColor), () => SelectMod(entry.Id),
                ElementBounds.Fixed(0, y, rowWidth, rowHeight - 4), EnumButtonStyle.Small);
            button.SetOrientation(EnumTextOrientation.Left);
            button.SetActive(isSelected);
            button.Enabled = !Busy;
            composer.AddInteractiveElement(button, "mod-" + entry.Id);
            y += rowHeight;
        }
        composer.EndChildElements().EndClip();

        if (!canScroll)
        {
            installedScroll = 0;
            return null;
        }

        var scrollbar = new PanelScrollbar(capi, offset =>
        {
            installedScroll = offset;
            Scroll(rows, offset);
        }, ElementBounds.Fixed(width - 21, top + 8, 13, viewportHeight), clip);
        composer.AddInteractiveElement(scrollbar, "installed-scroll");
        var previous = Math.Clamp(installedScroll, 0, (float)(contentHeight - viewportHeight));
        return () =>
        {
            scrollbar.SetHeights((float)viewportHeight, (float)contentHeight);
            scrollbar.CurrentYPosition = previous;
            scrollbar.TriggerChanged();
        };
    }

    private void AddVersions(GuiComposer composer, double x, double top, double width, double viewHeight)
    {
        const int rowHeight = 32;
        var rowsPerPage = (int)Math.Clamp((viewHeight - top - 105) / rowHeight, 3, 8);
        var entries = result.Releases;
        var pages = (entries.Length - 1) / rowsPerPage + 1;
        versionsPage = Math.Clamp(versionsPage, 0, pages - 1);

        var font = CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Left);
        var textDraw = new TextDrawUtil();
        foreach (var entry in entries.Skip(versionsPage * rowsPerPage).Take(rowsPerPage))
        {
            var label = FitLabel(textDraw, font, $"{entry.Version}  ·  {entry.Status}", width - 24);
            var key = $"release-{entry.Id}";
            var bounds = ElementBounds.Fixed(x, top, width, rowHeight - 3);
            composer.AddButton("  " + label, () => Send("review", entry.Id), bounds, font, EnumButtonStyle.Small, key);
            composer.GetButton(key).Enabled = !Busy;
            top += rowHeight;
        }

        if (pages <= 1) return;
        top += 5;
        composer.AddStaticText($"{versionsPage + 1} / {pages}", CairoFont.WhiteDetailText(), EnumTextOrientation.Center,
            ElementBounds.Fixed(x + 94, top + 5, width - 188, 24));
        if (versionsPage > 0)
            composer.AddSmallButton("Previous", () => MoveVersionsPage(-1), ElementBounds.Fixed(x, top, 88, 30));
        if (versionsPage + 1 < pages)
            composer.AddSmallButton("Next", () => MoveVersionsPage(1), ElementBounds.Fixed(x + width - 88, top, 88, 30));
    }

    private bool MoveVersionsPage(int change)
    {
        if (Busy) return false;
        versionsPage += change;
        capi.Event.EnqueueMainThreadTask(Compose, "moddbupdater-versions-page");
        return true;
    }

    private static string FitLabel(TextDrawUtil textDraw, CairoFont font, string label, double width)
    {
        label = label.ReplaceLineEndings(" ");
        var lines = textDraw.Lineize(font, label, GuiElement.scaled(width), EnumLinebreakBehavior.AfterCharacter);
        return lines.Length > 1 ? lines[0].Text.TrimEnd() + "…" : label;
    }

    public override void OnKeyDown(KeyEvent args)
    {
        base.OnKeyDown(args);
        if (installedRows is null || SingleComposer?.CurrentTabIndexElement?.Bounds is not { } focused
            || focused.ParentBounds != installedRows || SingleComposer.GetScrollbar("installed-scroll") is not { } scrollbar)
            return;

        var windowHeight = scrollbar.Bounds.fixedHeight;
        var top = focused.fixedY;
        var bottom = top + focused.fixedHeight;
        if (top >= installedScroll && bottom <= installedScroll + windowHeight) return;
        scrollbar.CurrentYPosition = (float)(top < installedScroll ? top : bottom - windowHeight);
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

    private UpdatePresentation Summary()
    {
        var mod = installed.FirstOrDefault(entry => entry.Id == selected);
        if (result.Action == "installed")
            return mod is null
                ? new() { Heading = "No installed mods to review", Summary = result.Text.Trim() }
                : new() { Heading = "Installed mod", Context = mod.Label, Summary = "Check ModDB for a stable release for this game version." };
        if (trialView && result.Text == "No pending update.")
            return new() { Heading = "No update trial", Summary = "A verified download will appear here." };
        return new()
        {
            Heading = trialView ? "Update trial" : "Release check",
            Context = trialView ? "" : mod?.Label ?? "",
            Summary = result.Text
        };
    }

    private static double Measure(CairoFont font, string text, double width) =>
        string.IsNullOrEmpty(text) ? 0 : Math.Ceiling(new TextDrawUtil().GetMultilineTextHeight(
            font, text, GuiElement.scaled(width), EnumLinebreakBehavior.AfterWord) / GuiElement.scaled(1d)) + 3;

    private bool SelectMod(string id)
    {
        if (Busy) return false;
        if (id == selected) return true;
        selected = id;
        versionsPage = 0;
        result = new() { Action = "installed" };
        capi.Event.EnqueueMainThreadTask(() =>
        {
            Compose();
            if (SingleComposer?.GetButton("mod-" + selected) is { } row)
                SingleComposer.FocusElement(row.TabIndex);
        }, "moddbupdater-selection");
        return true;
    }

    private bool Send(string action, int releaseId = 0)
    {
        if (Busy || action is "versions" or "review" or "download" && string.IsNullOrEmpty(selected)) return false;
        if (action == "download")
        {
            releaseId = result.ReleaseId;
            if (releaseId <= 0) return false;
        }
        return send(action, selected, releaseId, result.TrialId);
    }

    private bool Confirm(string action)
    {
        var prompt = action switch
        {
            "arm" => "Load this update on the next restart? Any restart can activate it. Keep a restorable world backup and know how to access the host files.",
            "accept" => "Keep this update? The updater will archive the original ZIP so you can still roll back the files.",
            "rollback" => "Restore the original version? Restart the server to finish the rollback. Restore the world backup if the trial changed persistent data.",
            "close-recovery" => "Close recovery after verifying the restored files? Check the original mod’s startup separately.",
            _ => null
        };
        if (prompt is null) return Send(action);
        if (result.Presentation is { Context.Length: > 0 } presentation)
            prompt = presentation.Context + "\n\n" + prompt;
        confirmation?.Dispose();
        var trial = result.TrialId;
        confirmation = new GuiDialogConfirm(capi, prompt, accepted =>
        {
            if (accepted && IsOpened() && !Busy && trial == result.TrialId) Send(action);
        });
        return confirmation.TryOpen();
    }
}
