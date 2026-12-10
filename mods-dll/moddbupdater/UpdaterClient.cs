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
    private GuiDialogConfirm? confirmation;

    public override string ToggleKeyCombinationCode => null!;
    internal bool Busy { get; private set; }

    internal void Clear()
    {
        result = new();
        installed = [];
        selected = "";
        trialView = false;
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
            installed = packet.InstalledMods ?? [];
            if (!installed.Any(item => item.Id == selected))
                selected = installed.FirstOrDefault()?.Id ?? "";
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
        var width = Math.Clamp(capi.Render.FrameWidth / GuiElement.scaled(1d) - 56, 460, 620);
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

        var top = 70d;
        if (!trialView && installed.Length > 0)
        {
            var ids = installed.Select(item => item.Id).ToArray();
            composer.AddDropDown(ids, installed.Select(item => item.Label).ToArray(), Array.IndexOf(ids, selected),
                    SelectMod, ElementBounds.Fixed(0, top, width - 156, 34), "mod-picker")
                .AddSmallButton("Check for update", () => Send("review"),
                    ElementBounds.Fixed(width - 144, top, 144, 34), key: "check");
            composer.GetDropDown("mod-picker").Enabled = !Busy;
            composer.GetButton("check").Enabled = !Busy;
            top += 48;
        }

        var presentation = result.Presentation ?? Summary();
        var mainFont = CairoFont.WhiteSmallText();
        var headingFont = CairoFont.WhiteMediumText().WithFontSize(21).WithColor(Accent);
        var textWidth = width - 32;
        var headingHeight = Measure(headingFont, presentation.Heading, textWidth);
        var contextHeight = string.IsNullOrEmpty(presentation.Context) ? 0
            : Measure(mainFont, presentation.Context, textWidth) + 4;
        var summaryHeight = Measure(mainFont, presentation.Summary, textWidth);
        var cardHeight = 26 + headingHeight + contextHeight + summaryHeight;
        composer.AddInset(ElementBounds.Fixed(0, top, width, cardHeight), 2)
            .AddStaticText(presentation.Heading, headingFont, ElementBounds.Fixed(16, top + 12, textWidth, headingHeight));
        var textTop = top + 14 + headingHeight;
        if (contextHeight > 0)
            composer.AddStaticText(presentation.Context, CairoFont.WhiteSmallText().WithColor(Muted),
                ElementBounds.Fixed(16, textTop, textWidth, contextHeight));
        composer.AddStaticText(presentation.Summary, mainFont,
            ElementBounds.Fixed(16, textTop + contextHeight, textWidth, summaryHeight));

        top += cardHeight + 14;
        var details = presentation.Details;
        GuiElementRichtext? detailsText = null;
        var detailsHeight = 0d;
        if (!string.IsNullOrWhiteSpace(details))
        {
            composer.AddStaticText(presentation.DetailsLabel, CairoFont.WhiteSmallText().WithColor(Accent),
                ElementBounds.Fixed(2, top, textWidth, 24));
            top += 26;
            var detailsFont = CairoFont.WhiteSmallText().WithLineHeightMultiplier(1.16);
            var detailsWidth = width - 54;
            var textDraw = new TextDrawUtil();
            details = string.Join('\n', details.Split('\n').SelectMany(line =>
                line.StartsWith('/') || line.Contains(":\\", StringComparison.Ordinal)
                    ? textDraw.Lineize(detailsFont, line, GuiElement.scaled(detailsWidth - 8), EnumLinebreakBehavior.AfterCharacter)
                        .Select(wrapped => wrapped.Text)
                    : [line]));
            var measuredHeight = Measure(detailsFont, details, detailsWidth);
            var available = capi.Render.FrameHeight / GuiElement.scaled(1d) - top - 90;
            detailsHeight = Math.Min(measuredHeight, Math.Clamp(available, 74, 185));
            composer.AddInset(ElementBounds.Fixed(0, top, width, detailsHeight + 20), 2);

            var clip = ElementBounds.Fixed(12, top + 10, width - 42, detailsHeight);
            detailsText = new GuiElementRichtext(capi, [new RichTextComponent(capi, details, detailsFont)],
                ElementBounds.Fixed(0, 0, width - 54, measuredHeight));
            var scrolledBounds = detailsText.Bounds;
            composer.BeginClip(clip).AddInteractiveElement(detailsText, "details").EndClip();
            if (measuredHeight > detailsHeight)
            {
                composer.AddVerticalScrollbar(offset =>
                {
                    scrolledBounds.fixedY = -offset;
                    scrolledBounds.MarkDirtyRecursive();
                    scrolledBounds.CalcWorldBounds();
                }, ElementBounds.Fixed(width - 25, top + 10, 13, detailsHeight), "details-scroll");
            }
            top += detailsHeight + 34;
        }

        var actions = (result.Actions ?? []).Where(Labels.ContainsKey).ToArray();
        if (actions.Length > 0)
        {
            for (var index = 1; index < actions.Length; index++)
            {
                var secondary = actions[index];
                composer.AddSmallButton(Labels[secondary], () => Confirm(secondary),
                    ElementBounds.Fixed((index - 1) * 137, top, 129, 34), key: secondary);
                composer.GetButton(secondary).Enabled = !Busy;
            }
            var primary = actions[0];
            composer.AddButton(Labels[primary], () => Confirm(primary), ElementBounds.Fixed(width - 179, top, 179, 34),
                CairoFont.WhiteSmallText().WithColor(Accent).WithOrientation(EnumTextOrientation.Center), key: primary);
            composer.GetButton(primary).Enabled = !Busy;
        }

        SingleComposer = composer.EndChildElements().Compose(focusFirstElement: false);
        SingleComposer.GetHorizontalTabs("sections").SetValue(trialView ? 1 : 0, false);
        if (detailsText is not null && SingleComposer.GetScrollbar("details-scroll") is { } scrollbar)
            scrollbar.SetHeights((float)detailsHeight, (float)detailsText.Bounds.fixedHeight);
    }

    private UpdatePresentation Summary()
    {
        if (result.Action == "installed")
            return installed.Length == 0
                ? new() { Heading = "No installed mods to review", Summary = result.Text.Trim() }
                : new() { Heading = "Check an installed mod", Summary = "Choose a mod to look for a stable release that supports this server’s game version." };
        if (trialView && result.Text == "No pending update.")
            return new() { Heading = "No update trial", Summary = "A verified download will appear here." };
        return new() { Heading = trialView ? "Update trial" : "Release check", Summary = result.Text };
    }

    private static double Measure(CairoFont font, string text, double width) =>
        string.IsNullOrEmpty(text) ? 0 : Math.Ceiling(new TextDrawUtil().GetMultilineTextHeight(
            font, text, GuiElement.scaled(width), EnumLinebreakBehavior.AfterWord) / GuiElement.scaled(1d)) + 3;

    private void SelectMod(string id, bool selectedNow)
    {
        if (!selectedNow || Busy || id == selected) return;
        selected = id;
        result = new() { Action = "installed" };
        capi.Event.EnqueueMainThreadTask(Compose, "moddbupdater-selection");
    }

    private bool Send(string action)
    {
        if (Busy || action is "review" or "download" && string.IsNullOrEmpty(selected)) return false;
        if (action == "download" && result.ReleaseId <= 0) return false;
        return send(action, selected, action == "download" ? result.ReleaseId : 0, result.TrialId);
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
