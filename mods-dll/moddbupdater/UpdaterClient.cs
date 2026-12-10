using thebasics.Utilities.Network;
using Vintagestory.API.Client;

namespace ModDbUpdater;

internal sealed class UpdaterClient : IDisposable
{
    private const string Hotkey = "moddbupdater-open";
    private readonly ICoreClientAPI api;
    private readonly SafeClientNetworkChannel safe;
    private readonly ServerModsDialog dialog;
    private readonly PauseMenu pauseMenu;
    private long accessPoll;
    private int sequence;
    private bool awaitingOpen;
    private bool allowed;
    private bool inWorld;

    internal UpdaterClient(ICoreClientAPI api, IClientNetworkChannel channel)
    {
        this.api = api;
        safe = new SafeClientNetworkChannel(channel, api);
        dialog = new ServerModsDialog(api, Send);
        pauseMenu = new PauseMenu(api, () => allowed, Open);
        channel.SetMessageHandler<UpdateResponse>(Receive);
        api.Input.RegisterHotKey(Hotkey, "Server Mods", GlKeys.U, HotkeyType.HelpAndOverlays,
            ctrlPressed: true, shiftPressed: true);
        api.Input.SetHotKeyHandler(Hotkey, _ => dialog.IsOpened() ? dialog.TryClose() : Open());
        api.Event.LevelFinalize += StartAccessChecks;
        api.Event.LeaveWorld += LeaveWorld;
    }

    private void StartAccessChecks()
    {
        if (inWorld || api.IsSinglePlayer) return;
        inWorld = true;
        PollAccess(0);
        accessPoll = api.Event.RegisterGameTickListener(PollAccess, 3000);
    }

    private void PollAccess(float _)
    {
        if (inWorld && safe.IsConnected)
            safe.SendPacketSafely(new UpdateRequest { Action = "access" });
        else
            Reset();
    }

    private bool Open()
    {
        if (!inWorld || !safe.IsConnected || awaitingOpen) return false;
        awaitingOpen = true;
        return Send(new UpdateRequest { Action = "installed" });
    }

    private bool Send(UpdateRequest request)
    {
        if (!safe.IsConnected) return false;
        request.Sequence = ++sequence;
        safe.SendPacketSafely(request);
        if (dialog.IsOpened()) dialog.SetBusy(request.Action);
        api.Event.RegisterCallback(_ =>
        {
            if (request.Sequence != sequence) return;
            if (awaitingOpen) awaitingOpen = false;
            if (dialog.Busy)
                dialog.TimedOut();
        }, request.Action switch
        {
            "download" or "install" or "plan" => 725_000,
            _ => 125_000
        });
        return true;
    }

    private void Receive(UpdateResponse packet)
    {
        if (!inWorld) return;
        if (packet is { Action: "access", Sequence: 0 })
        {
            if (packet.Allowed) SetAccess(true);
            else if (!awaitingOpen) Reset();
            return;
        }
        if (packet.Sequence != sequence) return;
        if (!packet.Allowed)
        {
            Reset();
            return;
        }
        SetAccess(true);
        if (awaitingOpen)
        {
            awaitingOpen = false;
            if (packet.Action != "installed") return;
            dialog.TryOpen();
        }
        dialog.Receive(packet);
    }

    private void SetAccess(bool value)
    {
        if (allowed == value) return;
        allowed = value;
        pauseMenu.AccessChanged();
    }

    private void Reset()
    {
        SetAccess(false);
        awaitingOpen = false;
        sequence++;
        dialog.TryClose();
        dialog.Clear();
    }

    private void LeaveWorld()
    {
        inWorld = false;
        if (accessPoll != 0) api.Event.UnregisterGameTickListener(accessPoll);
        accessPoll = 0;
        Reset();
    }

    public void Dispose()
    {
        api.Event.LevelFinalize -= StartAccessChecks;
        api.Event.LeaveWorld -= LeaveWorld;
        LeaveWorld();
        pauseMenu.Dispose();
        safe.Dispose();
        dialog.Dispose();
    }
}
