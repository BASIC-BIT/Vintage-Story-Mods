using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace BasicModManager;

// This dialog has no network channel. Its only input is the player's own UI, even on a server
// that supplies a copy of this mod. Never dispatch an incoming packet to this instance.
internal sealed class LocalUpdater : IDisposable
{
    private readonly ICoreClientAPI api;
    private readonly UpdaterService service = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly ServerModsDialog dialog;
    // This system starts with the world, after the loader read the list.
    private readonly string[] loadDisabled = ClientSettings.DisabledMods.ToArray();
    private Task<Inventory>? inventory;
    private int sequence;
    private volatile bool closed;

    internal LocalUpdater(ICoreClientAPI api)
    {
        this.api = api;
        dialog = new ServerModsDialog(api, Send, local: true);
    }

    internal bool IsOpen => dialog.IsOpened();
    internal bool Close() => dialog.TryClose();

    internal void Start()
    {
        // Reconcile interrupted moves only after this world has loaded. A normal world join
        // performs no network request, and needs no inventory scan without a saved change.
        var state = Path.Combine(GamePaths.DataPath, "ModConfig", "basicmodmanager-client");
        if (File.Exists(Path.Combine(state, "pending.json")) || File.Exists(Path.Combine(state, "pending-set.json")))
            _ = ObserveStartup();
    }

    private async Task ObserveStartup()
    {
        try { await InventoryTask(); }
        catch (Exception ex)
        {
            if (!closed) api.Logger.Warning("[My Mods] Startup status unavailable. {0}", ex.Message);
        }
    }

    private Task<Inventory> InventoryTask()
    {
        if (inventory is { IsFaulted: false, IsCanceled: false }) return inventory;
        try
        {
            if (api.ModLoader is not ModLoader loader)
                throw new InvalidOperationException("This game version does not expose the active mod paths.");
            var (mods, skipped, version) = UpdaterSystem.ReadLoaded(api, loader);
            var options = api.LoadModConfig<ClientOptions>("basicmodmanager-client.json");
            var current = ClientInventory.FromLoader(mods, loader.ModSearchPaths, ClientSettings.DisabledMods.ToArray(),
                options?.PinnedMods ?? [], GamePaths.DataPath, version, skipped) with { LoadDisabled = loadDisabled };
            var token = lifetime.Token;
            return inventory = Task.Run(async () =>
            {
                var profile = ClientInventory.IncludeInactive(current, token);
                if (File.Exists(Path.Combine(profile.StatePath, "pending.json"))
                    || File.Exists(Path.Combine(profile.StatePath, "pending-set.json")))
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var result = await service.Execute(profile, new() { Action = "observe" }, Guid.Empty, MayChange);
                        api.Logger.Notification("[My Mods] {0}", result.Text);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        api.Logger.Warning("[My Mods] Check update status. {0}", ex.Message);
                    }
                }
                return profile;
            }, token);
        }
        catch (Exception error)
        {
            return Task.FromException<Inventory>(error);
        }
    }

    internal bool Open()
    {
        if (closed) return false;
        if (IsOpen) return true;
        if (dialog.Busy)
        {
            dialog.TryOpen();
            dialog.Redraw();
            return true;
        }
        dialog.ShowOpening(dialog.OpenAction);
        return Send(new UpdateRequest { Action = dialog.OpenAction });
    }

    internal void Poll()
    {
        if (!closed && IsOpen) dialog.PollMetadata(Environment.TickCount64);
    }

    private bool Send(UpdateRequest request)
    {
        if (closed || !UpdaterSystem.ValidRequest(request)) return false;
        if (request.Action != "metadata")
        {
            request.Sequence = ++sequence;
            if (!dialog.Loading) dialog.SetBusy(request.Action);
        }
        var snapshot = InventoryTask();
        _ = Task.Run(async () =>
        {
            UpdaterResult result;
            try
            {
                var current = await snapshot;
                if (closed) return;
                Guid.TryParseExact(request.TrialId, "N", out var trial);
                result = await service.Execute(current, request, trial, MayChange, EditDisabledList);
            }
            catch (Exception ex)
            {
                if (closed) return;
                // The updater reports expected refusals as InvalidOperationException. Keep stack traces for the rest.
                if (ex is InvalidOperationException or OperationCanceledException)
                    api.Logger.Notification("[My Mods] {0}: {1}", request.Action, ex.Message);
                else api.Logger.Warning("[My Mods] {0}: {1}", request.Action, ex);
                var reason = ex is OperationCanceledException ? "ModDB request expired." : ex.Message;
                result = new UpdaterResult(OperatorView.FailureMessage(request.Action, reason));
            }
            if (closed) return;
            api.Event.EnqueueMainThreadTask(() =>
            {
                if (closed) return;
                if (OperatorView.RefreshesInventory(request.Action)) inventory = null;
                var response = UpdaterSystem.Response(request, result);
                if (request.Action == "metadata")
                {
                    if (dialog.ExpectsMetadata(response.Sequence)) dialog.ReceiveMetadata(response);
                }
                else if (response.Sequence == sequence) dialog.Receive(response);
            }, "basicmodmanager-my-mods");
        });
        return true;
    }

    private Task<bool> MayChange() => Task.FromResult(!closed);

    // Like the game's Mods screen: edit the live list, then force the save. Assigning the same
    // list back doesn't mark settings dirty, so a plain save would skip it. In single-player the
    // built-in server holds this same list instance, and Server Mods doesn't run there.
    private Task<bool?> EditDisabledList(Func<List<string>, bool> edit)
    {
        var completion = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        api.Event.EnqueueMainThreadTask(() =>
        {
            try
            {
                completion.TrySetResult(DisabledList.Apply(() => !closed, () => ClientSettings.DisabledMods, list =>
                {
                    ClientSettings.DisabledMods = list;
                    ClientSettings.Inst.Save(force: true);
                }, edit));
            }
            catch (Exception error) { completion.TrySetException(error); }
        }, "basicmodmanager-my-mods-list");
        return completion.Task.WaitAsync(lifetime.Token);
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        lifetime.Cancel();
        service.Dispose();
        dialog.TryClose();
        dialog.Clear();
        dialog.Dispose();
        lifetime.Dispose();
    }

    private sealed class ClientOptions
    {
        public string[]? PinnedMods { get; set; }
    }
}
