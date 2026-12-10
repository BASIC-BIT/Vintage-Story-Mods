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
        ["download"] = "Verify download", ["arm"] = "Arm trial", ["recheck"] = "Revalidate",
        ["cancel"] = "Withdraw", ["discard"] = "Discard", ["accept"] = "Accept trial",
        ["rollback"] = "Roll back", ["resume"] = "Resume", ["close-recovery"] = "Close recovery"
    };

    private UpdateResponse result = new();
    private InstalledModEntry[] installed = [];
    private string selected = "";
    private int page;
    private GuiDialogConfirm? confirmation;

    public override string ToggleKeyCombinationCode => null!;
    internal bool Busy { get; private set; }

    internal void Clear()
    {
        result = new();
        installed = [];
        selected = "";
        page = 0;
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
            installed = packet.InstalledMods ?? [];
            if (!installed.Any(item => item.Id == selected))
                selected = installed.FirstOrDefault()?.Id ?? "";
        }
        Busy = false;
        page = 0;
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
        var background = ElementStdBounds.DialogBackground().WithFixedPadding(GuiStyle.ElementToDialogPadding);
        SingleComposer = capi.Gui.CreateCompo("moddbupdater-dialog", ElementStdBounds.AutosizedMainDialog)
            .AddShadedDialogBG(background).AddDialogTitleBar("Server Mods", () => TryClose())
            .BeginChildElements(background)
            .AddSmallButton("Installed", () => Send("installed"), ElementBounds.Fixed(0, 18, 110, 30))
            .AddSmallButton("Pending trial", () => Send("status"), ElementBounds.Fixed(120, 18, 120, 30));

        if (installed.Length > 0)
        {
            var ids = installed.Select(item => item.Id).ToArray();
            SingleComposer.AddDropDown(ids, installed.Select(item => item.Label).ToArray(), Array.IndexOf(ids, selected),
                    (id, _) => selected = id,
                    ElementBounds.Fixed(0, 52, 455, 34))
                .AddSmallButton("Review release", () => Send("review"), ElementBounds.Fixed(470, 52, 166, 34));
        }
        var pages = Paginate(Busy ? "Checking server…" : result.Action == "installed" && installed.Length > 0
            ? "Choose an installed mod to review its latest eligible ModDB release."
            : string.IsNullOrEmpty(result.Text) ? "No entries." : result.Text);
        page = Math.Clamp(page, 0, pages.Length - 1);
        SingleComposer.AddStaticText(pages[page], CairoFont.WhiteDetailText(), ElementBounds.Fixed(0, 110, 636, 282));
        if (pages.Length > 1)
            SingleComposer
                .AddSmallButton("Previous", () => ChangePage(-1), ElementBounds.Fixed(354, 397, 92, 32))
                .AddStaticText($"{page + 1} / {pages.Length}", CairoFont.WhiteDetailText(),
                    ElementBounds.Fixed(456, 403, 69, 24))
                .AddSmallButton("Next", () => ChangePage(1), ElementBounds.Fixed(534, 397, 102, 32));

        if (!Busy)
        {
            var x = 0;
            foreach (var action in result.Actions ?? [])
            {
                if (!Labels.TryGetValue(action, out var label)) continue;
                SingleComposer.AddSmallButton(label, () => Confirm(action), ElementBounds.Fixed(x, 443, 147, 32));
                x += 157;
            }
        }
        SingleComposer.AddStaticText("", CairoFont.WhiteDetailText(), ElementBounds.Fixed(0, 475, 636, 1))
            .EndChildElements().Compose();
    }

    private bool Send(string action)
    {
        if (Busy || action is "review" or "download" && string.IsNullOrEmpty(selected)) return false;
        return send(action, selected, action == "download" ? result.ReleaseId : 0, result.TrialId);
    }

    private bool Confirm(string action)
    {
        var prompt = action switch
        {
            "arm" => "Arm this verified release? Any restart can load it. Keep a restorable world backup and know how to access host files.",
            "accept" => "Accept this trial and archive the original ZIP? You can still roll back its files.",
            "rollback" => "Restore the prior ZIPs? Restart the server to finish the rollback.",
            "close-recovery" => "Close this recovery after verifying the restored files? The original mod still needs a separate startup check.",
            _ => null
        };
        if (prompt is null) return Send(action);

        confirmation?.Dispose();
        var trial = result.TrialId;
        confirmation = new GuiDialogConfirm(capi, prompt, accepted =>
        {
            if (accepted && IsOpened() && !Busy && trial == result.TrialId) Send(action);
        });
        return confirmation.TryOpen();
    }

    private bool ChangePage(int step)
    {
        page += step;
        capi.Event.EnqueueMainThreadTask(Compose, "moddbupdater-page");
        return true;
    }

    private static string[] Paginate(string text)
    {
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            while (line.Length > 76)
            {
                var boundary = line.LastIndexOf(' ', 76, 45);
                if (boundary <= 0) boundary = 76;
                lines.Add(line[..boundary]);
                line = line[boundary..].TrimStart();
            }
            lines.Add(line);
        }
        return lines.Chunk(11).Select(group => string.Join('\n', group)).ToArray();
    }
}
