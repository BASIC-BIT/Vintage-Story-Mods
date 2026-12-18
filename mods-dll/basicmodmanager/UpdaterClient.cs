using thebasics.Utilities.Network;
using Vintagestory.API.Client;

namespace BasicModManager;

internal sealed class UpdaterClient : IDisposable
{
    private const string Hotkey = "basicmodmanager-open";
    private const string LocalHotkey = "basicmodmanager-local";
    private const int AccessPollMs = 3_000;
    private const int DeniedAccessPollMs = 60_000;
    private readonly ICoreClientAPI api;
    private readonly SafeClientNetworkChannel? safe;
    private readonly ServerModsDialog dialog;
    private readonly PauseMenu pauseMenu;
    private readonly LocalUpdater local;
    private long accessPoll;
    private long metadataPoll;
    private long nextAccessProbeAt;
    private int sequence;
    private bool awaitingOpen;
    private bool waitingForResume;
    private bool allowed;
    private bool inWorld;

    internal UpdaterClient(ICoreClientAPI api, IClientNetworkChannel? channel)
    {
        this.api = api;
        safe = channel is null ? null : new SafeClientNetworkChannel(channel, api, new SafeClientNetworkChannel.SafeNetworkChannelConfig
        {
            EnableDebugLogging = false
        });
        dialog = new ServerModsDialog(api, Send);
        local = new LocalUpdater(api);
        pauseMenu = new PauseMenu(api, () => inWorld, () => allowed, Open, OpenLocal);
        channel?.SetMessageHandler<UpdateResponse>(Receive);
        api.Input.RegisterHotKey(Hotkey, "Server Mods", GlKeys.U, HotkeyType.HelpAndOverlays,
            ctrlPressed: true, shiftPressed: true);
        api.Input.SetHotKeyHandler(Hotkey, _ => dialog.IsOpened() ? dialog.TryClose() : Open());
        api.Input.RegisterHotKey(LocalHotkey, "My Mods", GlKeys.M, HotkeyType.HelpAndOverlays,
            ctrlPressed: true, shiftPressed: true);
        api.Input.SetHotKeyHandler(LocalHotkey, _ => local.IsOpen ? local.Close() : OpenLocal());
        api.Event.LevelFinalize += StartAccessChecks;
        api.Event.LeaveWorld += LeaveWorld;
    }

    private void StartAccessChecks()
    {
        if (inWorld) return;
        inWorld = true;
        local.Start();
        if (safe is not null)
        {
            PollAccess(0);
            accessPoll = api.Event.RegisterGameTickListener(PollAccess, AccessPollMs);
        }
        metadataPoll = api.Event.RegisterGameTickListener(_ =>
        {
            if (inWorld) local.Poll();
            if (inWorld && allowed && safe?.IsConnected == true && dialog.IsOpened())
                dialog.PollMetadata(Environment.TickCount64);
        }, 300);
    }

    private void PollAccess(float _)
    {
        if (!inWorld) return;
        if (safe?.IsConnected != true)
        {
            if (allowed || awaitingOpen) Reset();
            nextAccessProbeAt = 0;
            return;
        }
        var now = Environment.TickCount64;
        // A player waiting at Esc should see a new grant on the next three-second
        // tick. Outside the menu, keep the long backoff after a denial.
        if (awaitingOpen || now < nextAccessProbeAt && (allowed || !pauseMenu.IsOpen)) return;
        nextAccessProbeAt = now + AccessPollMs;
        safe.SendPacketSafely(new UpdateRequest { Action = "access" });
    }

    private bool OpenLocal()
    {
        if (!inWorld || awaitingOpen || waitingForResume || dialog.IsOpened()) return false;
        // Let the escape menu close before taking focus.
        api.Event.EnqueueMainThreadTask(() =>
        {
            if (inWorld && !dialog.IsOpened() && !awaitingOpen && !waitingForResume) local.Open();
        }, "basicmodmanager-open-local");
        return true;
    }

    private bool Open()
    {
        if (!inWorld || local.IsOpen || api.IsSinglePlayer || safe?.IsConnected != true || awaitingOpen || waitingForResume) return false;
        // Reopening must not supersede a download or a pending file operation. Request access
        // separately, so either response can reach the dialog first without losing the other.
        if (dialog.Busy)
        {
            if (!allowed) return false;
            waitingForResume = true;
            safe.SendPacketSafely(new UpdateRequest { Action = "access" });
            return true;
        }
        awaitingOpen = true;
        if (Send(new UpdateRequest { Action = dialog.OpenAction })) return true;
        awaitingOpen = false;
        return false;
    }

    private bool Send(UpdateRequest request)
    {
        if (safe?.IsConnected != true) return false;
        if (request.Action == "metadata")
        {
            if (!allowed || !inWorld || !dialog.IsOpened()) return false;
            safe.SendPacketSafely(request);
            return true;
        }
        request.Sequence = ++sequence;
        safe.SendPacketSafely(request);
        if (dialog.IsOpened()) dialog.SetBusy(request.Action);
        var opening = awaitingOpen || dialog.Loading;
        if (awaitingOpen && allowed)
        {
            api.Event.RegisterCallback(_ =>
            {
                if (!awaitingOpen || request.Sequence != sequence || !allowed) return;
                awaitingOpen = false;
                dialog.ShowOpening(request.Action);
            }, 400);
        }
        api.Event.RegisterCallback(_ =>
        {
            if (request.Sequence != sequence) return;
            if (awaitingOpen) awaitingOpen = false;
            if (dialog.Busy)
                dialog.TimedOut();
        }, opening ? 10_000 : request.Action switch
        {
            "download" or "install" or "plan" => 725_000,
            _ => 125_000
        });
        return true;
    }

    private void Receive(UpdateResponse packet)
    {
        if (!inWorld) return;
        if (packet.Sequence < 0)
        {
            if (allowed && dialog.ExpectsMetadata(packet.Sequence))
            {
                if (!packet.Allowed) DenyAccess();
                else dialog.ReceiveMetadata(packet);
            }
            return;
        }
        if (packet is { Action: "access", Sequence: 0 })
        {
            if (awaitingOpen) return;
            if (!packet.Allowed) DenyAccess();
            else
            {
                SetAccess(true);
                if (waitingForResume)
                {
                    waitingForResume = false;
                    dialog.TryOpen();
                    dialog.Redraw();
                }
            }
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
            if (packet.Action is not ("installed" or "status")) return;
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
        waitingForResume = awaitingOpen = false;
        sequence++;
        dialog.TryClose();
        dialog.Clear();
    }

    private void LeaveWorld()
    {
        inWorld = false;
        local.Dispose();
        if (accessPoll != 0) api.Event.UnregisterGameTickListener(accessPoll);
        accessPoll = 0;
        if (metadataPoll != 0) api.Event.UnregisterGameTickListener(metadataPoll);
        metadataPoll = 0;
        nextAccessProbeAt = 0;
        Reset();
    }

    public void Dispose()
    {
        api.Event.LevelFinalize -= StartAccessChecks;
        api.Event.LeaveWorld -= LeaveWorld;
        LeaveWorld();
        pauseMenu.Dispose();
        safe?.Dispose();
        dialog.Dispose();
    }
}
