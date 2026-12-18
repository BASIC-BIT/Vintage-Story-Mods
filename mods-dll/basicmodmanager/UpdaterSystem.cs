using System.Reflection;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Server;

namespace BasicModManager;

[ProtoContract]
public sealed class UpdateRequest
{
    [ProtoMember(1)] public string Action { get; set; } = "";
    [ProtoMember(2)] public string ModId { get; set; } = "";
    [ProtoMember(3)] public int ReleaseId { get; set; }
    [ProtoMember(4)] public string TrialId { get; set; } = "";
    [ProtoMember(5)] public int Sequence { get; set; }
    [ProtoMember(6)] public string SearchText { get; set; } = "";
    [ProtoMember(7)] public bool AllGameVersions { get; set; }
    [ProtoMember(8)] public string Sort { get; set; } = "";
    [ProtoMember(9)] public int TagId { get; set; }
    [ProtoMember(10)] public int Page { get; set; }
    [ProtoMember(11)] public ChangeTarget[] Targets { get; set; } = [];
    [ProtoMember(12)] public string Side { get; set; } = "";
    [ProtoMember(13)] public string Category { get; set; } = "";
    [ProtoMember(14)] public string Contributor { get; set; } = "";
    [ProtoMember(15)] public bool Ascending { get; set; }
    [ProtoMember(16)] public string[] GameVersions { get; set; } = [];
    [ProtoMember(17)] public int[] TagIds { get; set; } = [];
    [ProtoMember(18)] public string Cursor { get; set; } = "";
    [ProtoMember(19)] public string[] LookupIds { get; set; } = [];
    [ProtoMember(20)] public bool HasCatalogFilters { get; set; }
    [ProtoMember(21)] public string Version { get; set; } = "";
}

[ProtoContract]
public sealed class InstalledModEntry
{
    [ProtoMember(1)] public string Id { get; set; } = "";
    [ProtoMember(2)] public string Label { get; set; } = "";
    [ProtoMember(3)] public string Status { get; set; } = "";
    [ProtoMember(4)] public string AvailableVersion { get; set; } = "";
    [ProtoMember(5)] public string CheckedAt { get; set; } = "";
    [ProtoMember(6)] public string CheckDetail { get; set; } = "";
    [ProtoMember(7)] public bool Stale { get; set; }
    [ProtoMember(8)] public string Name { get; set; } = "";
    [ProtoMember(9)] public string Version { get; set; } = "";
    [ProtoMember(10)] public int AvailableReleaseId { get; set; }
    [ProtoMember(11)] public string ReleasePreview { get; set; } = "";
    [ProtoMember(12)] public bool ReusedCheck { get; set; }
    [ProtoMember(13)] public string GameAdvisory { get; set; } = "";
    [ProtoMember(14)] public bool DetailsPending { get; set; }
    [ProtoMember(15)] public int InstalledReleaseId { get; set; }
    [ProtoMember(16)] public string Published { get; set; } = "";
    [ProtoMember(17)] public string InstalledNotes { get; set; } = "";
    // Enabled, Disabled, or Disabled/Enabled on next restart (server) or on next world load (client).
    [ProtoMember(18)] public string State { get; set; } = "";
    [ProtoMember(19)] public bool CanRemove { get; set; }
    [ProtoMember(20)] public bool CanDisable { get; set; }
    [ProtoMember(21)] public bool CanEnable { get; set; }
}

[ProtoContract]
public sealed class UpdateResponse
{
    [ProtoMember(1)] public bool Allowed { get; set; }
    [ProtoMember(2)] public string Text { get; set; } = "";
    [ProtoMember(3)] public string[] Actions { get; set; } = [];
    [ProtoMember(4)] public int ReleaseId { get; set; }
    [ProtoMember(5)] public string TrialId { get; set; } = "";
    [ProtoMember(6)] public string Action { get; set; } = "";
    [ProtoMember(7)] public int Sequence { get; set; }
    [ProtoMember(8)] public InstalledModEntry[] InstalledMods { get; set; } = [];
    [ProtoMember(9)] public UpdatePresentation? Presentation { get; set; }
    [ProtoMember(10)] public ModVersionEntry[] Releases { get; set; } = [];
    [ProtoMember(11)] public string TrialSummary { get; set; } = "";
    [ProtoMember(12)] public string RecoveryInstructions { get; set; } = "";
    [ProtoMember(13)] public CatalogEntry[] Catalog { get; set; } = [];
    [ProtoMember(14)] public CatalogTag[] CatalogTags { get; set; } = [];
    [ProtoMember(15)] public CatalogEntry? CatalogDetail { get; set; }
    [ProtoMember(16)] public int CatalogPage { get; set; }
    [ProtoMember(17)] public int CatalogTotal { get; set; }
    [ProtoMember(18)] public bool CatalogHasMore { get; set; }
    [ProtoMember(19)] public bool CatalogTruncated { get; set; }
    [ProtoMember(20)] public ChangeTarget? ReviewedTarget { get; set; }
    [ProtoMember(21)] public string TrialState { get; set; } = "";
    [ProtoMember(22)] public string GameVersion { get; set; } = "";
    [ProtoMember(23)] public string InventoryWarning { get; set; } = "";
    [ProtoMember(24)] public bool IsPlan { get; set; }
    [ProtoMember(25)] public string[] GameVersions { get; set; } = [];
    [ProtoMember(26)] public string NextCursor { get; set; } = "";
}

[ProtoContract]
public sealed class CatalogEntry
{
    [ProtoMember(1)] public string Id { get; set; } = "";
    [ProtoMember(2)] public string Name { get; set; } = "";
    [ProtoMember(3)] public string Summary { get; set; } = "";
    [ProtoMember(4)] public string Thumbnail { get; set; } = "";
    [ProtoMember(5)] public string Url { get; set; } = "";
    [ProtoMember(6)] public string Author { get; set; } = "";
    [ProtoMember(7)] public string Side { get; set; } = "";
    [ProtoMember(8)] public string[] Tags { get; set; } = [];
    [ProtoMember(9)] public string[] Images { get; set; } = [];
    [ProtoMember(10)] public int Downloads { get; set; }
    [ProtoMember(11)] public int Follows { get; set; }
    [ProtoMember(12)] public int Comments { get; set; }
    [ProtoMember(13)] public string Category { get; set; } = "";
}

[ProtoContract]
public sealed class CatalogTag
{
    [ProtoMember(1)] public int Id { get; set; }
    [ProtoMember(2)] public string Name { get; set; } = "";
}

[ProtoContract]
public sealed class ChangeTarget
{
    [ProtoMember(1)] public string ModId { get; set; } = "";
    [ProtoMember(2)] public int ReleaseId { get; set; }
    [ProtoMember(3)] public string Kind { get; set; } = "";
    [ProtoMember(4)] public string Label { get; set; } = "";
    [ProtoMember(5)] public string Version { get; set; } = "";
}

[ProtoContract]
public sealed class ModVersionEntry
{
    [ProtoMember(1)] public int Id { get; set; }
    [ProtoMember(2)] public string Version { get; set; } = "";
    [ProtoMember(3)] public string Status { get; set; } = "";
}

[ProtoContract]
public sealed class UpdatePresentation
{
    [ProtoMember(1)] public string Heading { get; set; } = "";
    [ProtoMember(2)] public string Context { get; set; } = "";
    [ProtoMember(3)] public string Summary { get; set; } = "";
    [ProtoMember(4)] public string DetailsLabel { get; set; } = "";
    [ProtoMember(5)] public string Details { get; set; } = "";
    [ProtoMember(6)] public string RollbackChanges { get; set; } = "";
    [ProtoMember(7)] public int ConflictCount { get; set; }
    [ProtoMember(8)] public string LookupId { get; set; } = "";
    [ProtoMember(9)] public int AdvisoryCount { get; set; }
}

public sealed class UpdaterSystem : ModSystem
{
    private const string Channel = "basicmodmanager";
    private const string Permission = "controlserver";
    private static readonly string[] Actions = [
        "installed", "metadata", "checkall", "check", "browse", "details", "versions", "review", "download", "install",
        "plan", "status", "arm", "recheck", "disable", "enable",
        "cancel", "discard", "accept", "rollback", "resume", "close-recovery"
    ];

    private ICoreServerAPI? server;
    private string[] bootDisabled = [];
    private IServerNetworkChannel? serverChannel;
    private UpdaterService? service;
    // Written by the worker that answers Installed, read by later metadata requests.
    private readonly InventoryCache installedSnapshot = new();
    private UpdaterClient? client;
    private bool worldTicked;
    private bool disposed;

    public override void Start(ICoreAPI api)
    {
        if (api.ModLoader.IsModEnabled(UpdaterService.LegacyModId))
            api.Logger.Warning("[BASIC Mod Manager] The old ModDB Updater preview ({0}) is also loaded. BASIC Mod Manager replaces it "
                + "and won’t change or remove it. Remove the ModDB Updater ZIP from the Mods folder by hand, then restart.", UpdaterService.LegacyModId);
        // Only the side that owns a folder warns about it. The integrated server keeps no records.
        var legacy = api.Side == EnumAppSide.Client ? "moddbupdater-client"
            : api.World is ServerMain { IsDedicatedServer: true } ? UpdaterService.LegacyModId : null;
        var folder = legacy is null ? "" : Path.Combine(GamePaths.DataPath, "ModConfig", legacy);
        if (legacy is not null && HasOldRecords(folder))
            api.Logger.Warning("[BASIC Mod Manager] Records from the old ModDB Updater preview are in {0}, "
                + "which BASIC Mod Manager can’t read. If a change there is still open, finish or undo it with the old preview "
                + "before changing mods here.", folder);
    }

    // The old preview used the same record names and kept them after a change finished, so this proves only that it was used.
    internal static bool HasOldRecords(string directory) =>
        File.Exists(Path.Combine(directory, "pending.json")) || File.Exists(Path.Combine(directory, "pending-set.json"));

    public override void StartServerSide(ICoreServerAPI api)
    {
        if (api.World is not ServerMain dedicated || dedicated.IsDedicatedServer == false) return;
        server = api;
        service = new UpdaterService();
        // The loader read this list before mods started. A ZIP disabled at boot is not running even if enabled since.
        bootDisabled = ServerList.Entries?.GetValue(dedicated.Config.WorldConfig) is IEnumerable<string> entries ? entries.ToArray() : [];
        serverChannel = api.Network.RegisterChannel(Channel)
            .RegisterMessageType<UpdateRequest>()
            .RegisterMessageType<UpdateResponse>()
            .SetMessageHandler<UpdateRequest>(HandleClient);
        api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () => api.Event.RegisterCallback(_ =>
        {
            worldTicked = true;
            Run(new UpdateRequest { Action = "observe" }, () => true, result =>
            {
                if (result.TrialId != default) api.Logger.Notification("[BASIC Mod Manager] {0}", result.Text);
                else if (result.Text != "No pending update.") api.Logger.Warning("[BASIC Mod Manager] {0}", result.Text);
            });
        }, 0));

        var parsers = api.ChatCommands.Parsers;
        api.ChatCommands.Create("servermods")
            .WithDescription("Install, update, remove, disable, enable and roll back server mods.")
            .RequiresPrivilege(Permission)
            .WithArgs(parsers.OptionalWord("action"), parsers.OptionalWord("id"), parsers.OptionalWord("release"))
            .HandleWith(OnCommand);
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        var channel = ServerOffersUpdater(api) ? api.Network.RegisterChannel(Channel)
            .RegisterMessageType<UpdateRequest>().RegisterMessageType<UpdateResponse>() : null;
        client = new UpdaterClient(api, channel);
    }

    // The handshake lists universal mods, including those optional on the client. Avoid a
    // spurious unknown-channel warning on servers without this mod. If a later game changes
    // that internal list, the normal channel negotiation and privilege check still apply.
    private static bool ServerOffersUpdater(ICoreClientAPI api)
    {
        if (api.IsSinglePlayer) return false;
        if (api.World is not Vintagestory.Client.NoObf.ClientMain game) return true;
        var mods = typeof(Vintagestory.Client.NoObf.ClientMain)
            .GetField("ServerMods", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(game);
        return mods is not IEnumerable<Vintagestory.Client.NoObf.ModId> announced
            || announced.Any(mod => mod.Id == UpdaterService.ModId);
    }

    private void HandleClient(IServerPlayer player, UpdateRequest request)
    {
        bool Allowed() => player.ConnectionState == EnumClientState.Playing && player.HasPrivilege(Permission);
        if (request.Action == "access" || !Allowed())
        {
            serverChannel?.SendPacket(new UpdateResponse { Action = "access", Allowed = Allowed(), Sequence = request.Sequence }, player);
            return;
        }
        if (!ValidRequest(request))
        {
            serverChannel?.SendPacket(new UpdateResponse
            {
                Allowed = true,
                Action = request.Action,
                Sequence = request.Sequence,
                Text = "Invalid Server Mods request."
            }, player);
            return;
        }
        Run(request, Allowed, result =>
        {
            if (!Allowed()) return;
            serverChannel?.SendPacket(Response(request, result), player);
        });
    }

    internal static UpdateResponse Response(UpdateRequest request, UpdaterResult result) => new()
    {
        Allowed = true,
        Text = result.Text,
        Actions = result.Actions ?? [],
        ReleaseId = result.ReleaseId,
        TrialId = result.TrialId == default ? "" : result.TrialId.ToString("N"),
        Action = request.Action,
        Sequence = request.Sequence,
        InstalledMods = result.InstalledMods ?? [],
        Presentation = result.Presentation,
        Releases = result.Releases ?? [],
        TrialSummary = result.TrialSummary,
        RecoveryInstructions = result.RecoveryInstructions,
        Catalog = result.Catalog ?? [],
        CatalogTags = result.CatalogTags ?? [],
        CatalogDetail = result.CatalogDetail,
        CatalogPage = result.CatalogPage,
        CatalogTotal = result.CatalogTotal,
        CatalogHasMore = result.CatalogHasMore,
        CatalogTruncated = result.CatalogTruncated,
        ReviewedTarget = result.ReviewedTarget,
        TrialState = result.TrialState,
        GameVersion = result.GameVersion,
        InventoryWarning = result.InventoryWarning,
        IsPlan = result.IsPlan,
        GameVersions = result.GameVersions ?? [],
        NextCursor = result.NextCursor
    };

    private TextCommandResult OnCommand(TextCommandCallingArgs args)
    {
        var action = args[0] as string;
        if (string.IsNullOrEmpty(action))
            return TextCommandResult.Success("/servermods installed | checkall | check <modid> | browse [query] | details <modid> | status | versions <modid> | review <modid> [release] | download/install <modid> <release> | download <modid@release,...> (prefix downgrade IDs with -) | remove <modid,...> | disable <modid> <version> | enable <modid> | load-on-restart/recheck/undo/discard/keep/rollback/resume/close-recovery <change ID>");

        var request = ConsoleRequest(action, args[1] as string ?? "", args[2] as string ?? "");
        if (request is null)
            return TextCommandResult.Error("Invalid action or ID. Use /servermods for syntax.");
        var player = args.Caller.Player as IServerPlayer;
        bool Allowed() => args.Caller.Type == EnumCallerType.Console
            || player is not null && player.ConnectionState == EnumClientState.Playing && player.HasPrivilege(Permission);
        if (!Allowed()) return TextCommandResult.Error("Server control permission is required.");
        Run(request, Allowed, result =>
        {
            if (!Allowed()) return;
            var message = result.Text
                + (result.TrialId == default ? "" : $"\nChange ID: {result.TrialId:N}")
                + (result.Actions is { Length: > 0 } ? $"\nAvailable actions: {string.Join(", ", result.Actions.Select(ConsoleAction))}" : "");
            if (player is null) server?.Logger.Notification("[BASIC Mod Manager] {0}", message);
            else player.SendMessage(GlobalConstants.GeneralChatGroup, System.Net.WebUtility.HtmlEncode(message), EnumChatType.CommandSuccess);
        }, action == "remove" ? inventory => PinRemovals(inventory, request) : null);
        return TextCommandResult.Success("BASIC Mod Manager is checking the request.");
    }

    private static readonly Dictionary<string, string> ConsoleNames = new(StringComparer.Ordinal)
    {
        ["arm"] = "load-on-restart",
        ["accept"] = "keep",
        ["cancel"] = "undo"
    };

    internal static string ConsoleAction(string action) => ConsoleNames.GetValueOrDefault(action, action);

    internal static UpdateRequest? ConsoleRequest(string action, string id, string releaseText)
    {
        // Keep accepting the original console command and packet action for existing scripts and clients.
        action = ConsoleNames.FirstOrDefault(entry => entry.Value == action).Key ?? action;
        // A removal is a selection like any other: verify it, then load it on restart.
        var removal = action == "remove";
        if (removal && releaseText.Length > 0) return null;
        if (removal || action == "download" && id.Contains('@') && releaseText.Length == 0) action = "plan";
        var switching = action is "disable" or "enable";
        _ = int.TryParse(releaseText, out var release);
        var usesModId = switching || action is "check" or "versions" or "details" or "review" or "download" or "install";
        var request = new UpdateRequest
        {
            Action = action,
            ModId = usesModId ? id : "",
            TrialId = usesModId ? "" : id,
            ReleaseId = switching ? 0 : release,
            Version = switching ? releaseText : "",
            SearchText = action == "browse" ? id : "",
            Targets = removal ? id.Split(',').Select(mod => new ChangeTarget { ModId = mod, Kind = "remove" }).ToArray()
                : action == "plan" ? ParseTargets(id) : []
        };
        // The worker pins each removal to the installed version before it runs. See PinRemovals.
        return ValidRequest(request, unpinned: removal) ? request : null;
    }

    // The console names only IDs. Pin each removal to the inventory row, as the dialog does, so the stale check applies.
    internal static UpdateRequest PinRemovals(Inventory inventory, UpdateRequest request)
    {
        foreach (var target in request.Targets.Where(target => target.Kind == "remove"))
            target.Version = inventory.Find(target.ModId)?.Version
                ?? throw new InvalidOperationException($"{target.ModId} is not installed on this {inventory.Machine}. Check /servermods installed.");
        return ValidRequest(request) ? request
            : throw new InvalidOperationException("A selected mod has a version that cannot be removed from the console.");
    }

    internal static bool ValidRequest(UpdateRequest request, bool unpinned = false)
    {
        if (!Actions.Contains(request.Action) || request.ModId is null || request.TrialId is null) return false;
        return request.Action switch
        {
            "metadata" => InventoryLookup.ValidBatch(request.LookupIds)
                && (request.ModId.Length == 0 || request.LookupIds.Length == 1 && request.ModId == request.LookupIds[0]),
            "versions" or "details" or "check" => ModDb.ValidId(request.ModId) && request.ReleaseId == 0,
            "browse" => ModDb.ValidSearch(request),
            "plan" => request.Targets is { Length: > 0 and <= OperatorView.PlanLimit }
                && request.Targets.All(target => target?.ModId is not null && ModDb.ValidId(target.ModId)
                    && target.Version is { Length: <= 80 } && (target.Kind == "remove" ? target.ReleaseId == 0
                            && (unpinned ? target.Version.Length == 0 : ModSetJournal.RemovableVersion(target.Version))
                        : target.ReleaseId > 0 && target.Kind is "" or "update" or "install" or "downgrade"))
                && request.Targets.Select(target => target.ModId).Distinct().Count() == request.Targets.Length,
            "review" => ModDb.ValidId(request.ModId) && request.ReleaseId >= 0,
            "download" or "install" => ModDb.ValidId(request.ModId) && request.ReleaseId > 0,
            "disable" => ModDb.ValidId(request.ModId) && request.ReleaseId == 0 && DisabledList.Nameable(request.Version),
            "enable" => ModDb.ValidId(request.ModId) && request.ReleaseId == 0 && request.Version?.Length == 0,
            "installed" or "checkall" or "status" => true,
            _ => Guid.TryParseExact(request.TrialId, "N", out _)
        };
    }

    private static ChangeTarget[] ParseTargets(string specification)
    {
        var targets = new List<ChangeTarget>();
        foreach (var input in specification.Split(','))
        {
            var parts = input.Split('@');
            if (parts.Length != 2 || !int.TryParse(parts[1], out var release)) return [];
            var downgrade = parts[0].StartsWith('-');
            targets.Add(new ChangeTarget
            {
                ModId = downgrade ? parts[0][1..] : parts[0],
                ReleaseId = release,
                Kind = downgrade ? "downgrade" : ""
            });
        }
        return targets.ToArray();
    }

    private void Run(UpdateRequest request, Func<bool> allowed, Action<UpdaterResult> reply,
        System.Func<Inventory, UpdateRequest>? prepare = null)
    {
        if (server is not { } api || service is not { } updater || api.World is not ServerMain world) return;
        Inventory inventory;
        // The active mods are fixed for this server boot. Reuse the last authorized inventory, inactive
        // ZIPs included, for read-only release metadata, never for a version choice or a filesystem operation.
        // Read the generation before the server, so a change that lands while this request runs drops its store.
        var (cached, generation) = installedSnapshot.Read();
        var reused = request.Action == "metadata" ? cached : null;
        var scan = reused is null && OperatorView.ReadsInactive(request.Action);
        try
        {
            inventory = reused ?? Snapshot(api);
        }
        catch (Exception ex)
        {
            api.Logger.Warning("[BASIC Mod Manager] {0}", ex);
            reply(new UpdaterResult("Could not read the effective server mod inventory. Check the server log."));
            return;
        }
        var trialId = Guid.TryParseExact(request.TrialId, "N", out var id) ? id : Guid.Empty;
        _ = Task.Run(async () =>
        {
            UpdaterResult result;
            try
            {
                // The loader lists only enabled mods. Read the config-disabled ZIPs off the game thread.
                var current = scan ? ClientInventory.IncludeInactive(inventory, CancellationToken.None) : inventory;
                // Each metadata poll after a change would rescan otherwise.
                if (scan && request.Action is "installed" or "metadata") installedSnapshot.Store(generation, current);
                result = await updater.Execute(current, prepare?.Invoke(current) ?? request, trialId, () => CheckOnServerThread(api, allowed),
                    ServerList.Editable ? edit => OnServerThread(api, () => DisabledList.Apply(() => !disposed && allowed(),
                        () => (List<string>?)ServerList.Entries!.GetValue(world.Config.WorldConfig), list =>
                        {
                            // The game's own save path writes serverconfig.json on its next tick.
                            ServerList.Entries!.SetValue(world.Config.WorldConfig, list);
                            ServerList.SaveFlag!.SetValue(world, true);
                        }, edit), DisabledList.EditBusy) : null);
            }
            catch (Exception ex)
            {
                // The updater reports expected refusals as InvalidOperationException. Keep stack traces for the rest.
                if (ex is InvalidOperationException or OperationCanceledException or TimeoutException)
                    api.Logger.Notification("[BASIC Mod Manager] {0}: {1}", request.Action, ex.Message);
                else api.Logger.Warning("[BASIC Mod Manager] {0}: {1}", request.Action, ex);
                var reason = ex is OperationCanceledException ? "ModDB request expired." : ex.Message;
                result = new UpdaterResult(OperatorView.FailureMessage(request.Action, reason));
            }
            // A failed change may still have moved files. The next metadata request reads the server again.
            if (OperatorView.InvalidatesSnapshot(request.Action)) installedSnapshot.Invalidate();
            api.Event.EnqueueMainThreadTask(() =>
            {
                if (!disposed) reply(result);
            }, "basicmodmanager-result");
        });
    }

    private Task<bool> CheckOnServerThread(ICoreServerAPI api, Func<bool> allowed) =>
        OnServerThread(api, () => !disposed && allowed(), DisabledList.PermissionBusy);

    // A wait that gives up also withdraws the queued work, so a late list edit can't apply.
    private static Task<T> OnServerThread<T>(ICoreServerAPI api, Func<T> work, string busy) => DisabledList.OnGameThread(
        task => api.Event.EnqueueMainThreadTask(task, "basicmodmanager-authorize"), work, TimeSpan.FromSeconds(5), busy);

    private Inventory Snapshot(ICoreServerAPI api)
    {
        if (api.ModLoader is not ModLoader loader || api.World is not ServerMain world)
            throw new InvalidOperationException("The server mod loader does not expose its active search paths.");
        var (enabled, skipped, version) = ReadLoaded(api, loader);
        var options = api.LoadModConfig<UpdaterOptions>("basicmodmanager.json") ?? new();
        var disabledField = ServerList.Entries
            ?? throw new InvalidOperationException("The server does not expose its effective disabled mod list.");
        var disabled = disabledField.GetValue(world.Config.WorldConfig) switch
        {
            null => Array.Empty<string>(),
            IEnumerable<string> entries => entries.ToArray(),
            _ => throw new InvalidOperationException("The server's disabled mod list has an unsupported format.")
        };
        var roots = loader.ModSearchPaths.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        return new Inventory(enabled, roots,
            disabled, options.PinnedMods ?? [],
            Path.GetFullPath(GamePaths.DataPath), version, worldTicked, skipped) { LoadDisabled = bootDisabled };
    }

    // Capture game state only on the game thread. I/O and HTTP run on a worker.
    internal static (Installed[] Enabled, int Skipped, string Version) ReadLoaded(ICoreAPI api, ModLoader loader)
    {
        var loaded = loader.Mods.ToArray();
        var enabled = loaded.Where(mod => mod?.Info is { ModID.Length: > 0, Version.Length: > 0 })
            .Select(mod => new Installed(mod.Info.ModID, mod.Info.Name ?? mod.Info.ModID,
            mod.Info.Version, mod.Info.Side.ToString().ToLowerInvariant(),
            string.IsNullOrWhiteSpace(mod.SourcePath) ? "" : Path.GetFullPath(mod.SourcePath),
            mod.Info.Dependencies?.Where(dependency => dependency is { ModID.Length: > 0 })
                .Select(dependency => new KeyValuePair<string, string>(dependency.ModID, dependency.Version ?? "")).ToArray() ?? [],
            mod is ModContainer { Error: null }
                && mod.Systems.All(system => !system.ShouldLoad(api) || loader.Systems.Contains(system))))
            .ToArray();
        var version = (string?)typeof(GameVersion).GetField(nameof(GameVersion.ShortGameVersion))?.GetRawConstantValue()
            ?? throw new InvalidOperationException("Unable to read the running game patch.");
        return (enabled, loaded.Length - enabled.Length, version);
    }

    public override void Dispose()
    {
        disposed = true;
        service?.Dispose();
        client?.Dispose();
    }

    // The server's disabled list and its save flag are internal to the game. Resolve them once, on the server only.
    private static class ServerList
    {
        internal static readonly FieldInfo? Entries = typeof(StartServerArgs).GetField("DisabledMods",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        internal static readonly FieldInfo? SaveFlag = typeof(ServerMain).GetField("ConfigNeedsSaving",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        internal static readonly bool Editable = Entries?.FieldType == typeof(List<string>) && SaveFlag?.FieldType == typeof(bool);
    }

    private sealed class UpdaterOptions
    {
        public string[]? PinnedMods { get; set; }
    }
}
