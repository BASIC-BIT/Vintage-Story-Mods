using thebasics.Utilities.Network;
using Vintagestory.API.Client;

namespace ModDbUpdater;

internal sealed class UpdaterClient : IDisposable
{
    private const string Hotkey = "moddbupdater-open";
    private const int AccessPollMs = 3_000;
    private const int DeniedAccessPollMs = 60_000;
    private readonly ICoreClientAPI api;
    private readonly SafeClientNetworkChannel safe;
    private readonly ServerModsDialog dialog;
    private readonly PauseMenu pauseMenu;
    private long accessPoll;
    private long nextAccessProbeAt;
    private int sequence;
    private bool awaitingOpen;
    private bool allowed;
    private bool inWorld;

    internal UpdaterClient(ICoreClientAPI api, IClientNetworkChannel channel)
    {
        this.api = api;
        safe = new SafeClientNetworkChannel(channel, api, new SafeClientNetworkChannel.SafeNetworkChannelConfig
        {
            EnableDebugLogging = false
        });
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
        accessPoll = api.Event.RegisterGameTickListener(PollAccess, AccessPollMs);
    }

    private void PollAccess(float _)
    {
        if (!inWorld) return;
        if (!safe.IsConnected)
        {
            if (allowed || awaitingOpen) Reset();
            nextAccessProbeAt = 0;
            return;
        }
        var now = Environment.TickCount64;
        if (awaitingOpen || now < nextAccessProbeAt) return;
        nextAccessProbeAt = now + AccessPollMs;
        safe.SendPacketSafely(new UpdateRequest { Action = "access" });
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
            if (awaitingOpen) return;
            if (packet.Allowed) SetAccess(true);
            else DenyAccess();
            return;
        }
        if (packet.Sequence != sequence) return;
        if (!packet.Allowed)
        {
            DenyAccess();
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
        if (value) nextAccessProbeAt = Environment.TickCount64 + AccessPollMs;
        if (inWorld) pauseMenu.AccessChanged();
    }

    private void DenyAccess()
    {
        if (allowed) Reset();
        else awaitingOpen = false;
        nextAccessProbeAt = Environment.TickCount64 + DeniedAccessPollMs;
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
        nextAccessProbeAt = 0;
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
