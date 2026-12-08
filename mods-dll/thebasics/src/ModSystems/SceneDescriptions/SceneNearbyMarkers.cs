using System;
using System.Collections.Generic;
using System.Linq;
using ProtoBuf;
using thebasics.Utilities.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace thebasics.ModSystems.SceneDescriptions;

public sealed partial class SceneDescriptionSystem
{
    private const string NearbyChannel = "thebasics-scene-nearby";
    private const int NearbyLimit = 128;
    private const int NearbyRequestCooldownMs = 250;
    private sealed record NearbySnapshot(int Id, bool ShowAll, SceneDescriptionBlockEntity[] Markers);
    private readonly Dictionary<string, NearbySnapshot> _nearbySnapshots = new();
    private readonly SceneObservationGate _nearbyRequestGate = new();
    private int _nextNearbySnapshot;
    private ICoreServerAPI _nearbyServer;
    private IServerNetworkChannel _nearbyChannel;
    private SafeClientNetworkChannel _nearbyClient;
    private SceneNearbyDialog _nearbyDialog;

    private void StartNearbyServer(ICoreServerAPI api)
    {
        _nearbyServer = api;
        _nearbyChannel = api.Network.RegisterChannel(NearbyChannel)
            .RegisterMessageType<SceneNearbyRequest>()
            .RegisterMessageType<SceneNearbyResult>()
            .SetMessageHandler<SceneNearbyRequest>(HandleNearby);
        api.Event.PlayerDisconnect += ForgetNearby;
        api.ChatCommands.GetOrCreate("thebasics").BeginSubCommand("markers")
            .WithDescription("Open the nearby scene markers panel.")
            .RequiresPrivilege(Privilege.chat).RequiresPlayer()
            .HandleWith(args =>
            {
                if (!SceneMarkersEnabled(api)) return TextCommandResult.Error(Lang.Get("thebasics:scene-markers-disabled"));
                OpenNearbyIfAllowed((IServerPlayer)args.Caller.Player);
                return TextCommandResult.Success();
            }).EndSubCommand();
    }

    private void StartNearbyClient(ICoreClientAPI api)
    {
        var channel = api.Network.RegisterChannel(NearbyChannel)
            .RegisterMessageType<SceneNearbyRequest>()
            .RegisterMessageType<SceneNearbyResult>();
        channel.SetMessageHandler<SceneNearbyResult>(DisplayNearby);
        _nearbyClient = new SafeClientNetworkChannel(channel, api, new() { EnableDebugLogging = false, MaxRetries = 0 });
    }

    internal void RequestNearbyMarkers() => _nearbyClient?.SendPacketSafely(new SceneNearbyRequest());

    internal static int ChunkCoordinate(double position) => (int)Math.Floor(position / GlobalConstants.ChunkSize);

    private void ShowNearby(IServerPlayer player, bool open, bool showAll = false)
    {
        var canShowAll = player.HasPrivilege(Privilege.controlserver);
        showAll &= canShowAll;
        var candidates = FindNearby(_nearbyServer.World.BlockAccessor, player, showAll);
        var markers = candidates.Take(NearbyLimit).ToArray();
        var snapshot = new NearbySnapshot(++_nextNearbySnapshot, showAll, markers);
        _nearbySnapshots[player.PlayerUID] = snapshot;
        _nearbyChannel.SendPacket(new SceneNearbyResult
        {
            Open = open,
            CanShowAll = canShowAll,
            ShowAll = showAll,
            Snapshot = snapshot.Id,
            Truncated = candidates.Length > markers.Length,
            Rows = markers.Select(marker => new SceneNearbyRow
            {
                Title = marker.Data.Title,
                X = marker.Pos.X, Y = marker.Pos.Y, Z = marker.Pos.Z,
                Distance = (float)Distance(marker, player),
                Locked = marker.Data.IsLocked,
                OwnerName = showAll ? marker.Data.AuthorName : null
            }).ToList()
        }, player);
    }

    internal static SceneDescriptionBlockEntity[] FindNearby(IBlockAccessor blocks, IServerPlayer player, bool showAll = false)
    {
        if (player?.Entity?.Pos is not { } position) return [];
        const int range = SceneDescriptionBlockEntity.MaxEditDistance;
        const int size = GlobalConstants.ChunkSize;
        var candidates = new List<SceneDescriptionBlockEntity>();
        for (var x = ChunkCoordinate(position.X - range); x <= ChunkCoordinate(position.X + range); x++)
        for (var y = Math.Max(0, ChunkCoordinate(position.Y - range)); y <= ChunkCoordinate(position.Y + range); y++)
        for (var z = ChunkCoordinate(position.Z - range); z <= ChunkCoordinate(position.Z + range); z++)
        {
            var chunk = blocks.GetChunkAtBlockPos(new BlockPos(x * size, y * size, z * size, position.Dimension));
            if (chunk?.BlockEntities == null) continue;
            candidates.AddRange(chunk.BlockEntities.Values.OfType<SceneDescriptionBlockEntity>().Where(marker => marker.CanManageNearby(player, showAll)));
        }
        return candidates.OrderBy(marker => Distance(marker, player)).ToArray();
    }

    private static double Distance(SceneDescriptionBlockEntity marker, IPlayer player) =>
        player.Entity.Pos.XYZ.DistanceTo(marker.Pos.ToVec3d().Add(0.5, 0.5, 0.5));

    private bool AcceptNearbyRequest(IServerPlayer player, SceneNearbyAction action) =>
        _nearbyRequestGate.Accept(player.PlayerUID + ":" + action, _nearbyServer.World.ElapsedMilliseconds, NearbyRequestCooldownMs);

    private void OpenNearbyIfAllowed(IServerPlayer player)
    {
        if (player?.Entity?.Pos != null && AcceptNearbyRequest(player, SceneNearbyAction.Open))
            ShowNearby(player, open: true);
    }

    private void HandleNearby(IServerPlayer player, SceneNearbyRequest request)
    {
        if (request == null || player?.Entity?.Pos == null || !SceneMarkersEnabled(_nearbyServer) || !player.HasPrivilege(Privilege.chat)) return;
        if (request.Action == SceneNearbyAction.Open) { OpenNearbyIfAllowed(player); return; }
        if (!_nearbySnapshots.TryGetValue(player.PlayerUID, out var snapshot) || snapshot.Id != request.Snapshot) return;
        if (request.Action is not (SceneNearbyAction.SetFilter or SceneNearbyAction.Edit or SceneNearbyAction.PickUp) ||
            !AcceptNearbyRequest(player, request.Action)) return;
        if (request.Action == SceneNearbyAction.SetFilter)
        {
            if (player.HasPrivilege(Privilege.controlserver) && request.ShowAll != snapshot.ShowAll)
                ShowNearby(player, open: false, showAll: request.ShowAll);
            return;
        }
        if (request.Row < 0 || request.Row >= snapshot.Markers.Length) return;
        var marker = snapshot.Markers[request.Row];
        var world = _nearbyServer.World;
        if (!ReferenceEquals(world.BlockAccessor.GetBlockEntity(marker.Pos), marker) || !marker.CanManageNearby(player, snapshot.ShowAll))
        {
            player.SendIngameError("scene-nearby-unavailable", Lang.Get("thebasics:scene-nearby-unavailable"));
            ShowNearby(player, open: false, showAll: snapshot.ShowAll);
            return;
        }
        if (request.Action == SceneNearbyAction.Edit) { marker.OpenEditor(player); return; }
        if (request.Action == SceneNearbyAction.PickUp && TryPickUp(world, marker, player))
            ShowNearby(player, open: false, showAll: snapshot.ShowAll);
    }

    internal static bool TryPickUp(IWorldAccessor world, SceneDescriptionBlockEntity marker, IServerPlayer player)
    {
        if (SceneDescriptionBlock.BreakRefused(marker, player) || marker.Block is not SceneDescriptionBlock block)
        {
            player.SendIngameError("scene-nearby-unavailable", Lang.Get("thebasics:scene-nearby-unavailable"));
            return false;
        }

        var item = block.CreateStackFromPlacedBlock(world, marker.Pos);
        if (!player.InventoryManager.TryGiveItemstack(item, slotNotifyEffect: true))
        {
            player.SendIngameError("scene-nearby-inventory", Lang.Get("thebasics:scene-nearby-inventory"));
            return false;
        }
        world.BlockAccessor.SetBlock(0, marker.Pos);
        world.Logger.Audit("{0} picked up a scene marker at {1}.", player.PlayerName, marker.Pos);
        SceneAnalytics.Track(marker.Data, "removed");
        return true;
    }

    private void DisplayNearby(SceneNearbyResult result)
    {
        if (!result.Open && _nearbyDialog?.IsOpened() != true) return;
        _nearbyDialog?.TryClose();
        _nearbyDialog = new SceneNearbyDialog(_clientApi, result, request => _nearbyClient?.SendPacketSafely(request));
        _nearbyDialog.TryOpen();
    }

    private void ForgetNearby(IServerPlayer player) => _nearbySnapshots.Remove(player.PlayerUID);

    private void DisposeNearby()
    {
        if (_nearbyServer != null) _nearbyServer.Event.PlayerDisconnect -= ForgetNearby;
        _nearbyDialog?.TryClose();
        _nearbyDialog = null;
        _nearbyClient?.Dispose();
        _nearbySnapshots.Clear();
        _nearbyRequestGate.Clear();
    }
}

internal enum SceneNearbyAction { Open, Edit, PickUp, SetFilter }

[ProtoContract]
internal sealed class SceneNearbyRequest
{
    [ProtoMember(1)] public SceneNearbyAction Action { get; set; }
    [ProtoMember(2)] public int Snapshot { get; set; }
    [ProtoMember(3)] public int Row { get; set; }
    [ProtoMember(4)] public bool ShowAll { get; set; }
}

[ProtoContract]
internal sealed class SceneNearbyResult
{
    [ProtoMember(1)] public bool Open { get; set; }
    [ProtoMember(2)] public int Snapshot { get; set; }
    [ProtoMember(3)] public List<SceneNearbyRow> Rows { get; set; } = new();
    [ProtoMember(4)] public bool Truncated { get; set; }
    [ProtoMember(5)] public bool CanShowAll { get; set; }
    [ProtoMember(6)] public bool ShowAll { get; set; }
}

[ProtoContract]
internal sealed class SceneNearbyRow
{
    [ProtoMember(1)] public string Title { get; set; }
    [ProtoMember(2)] public int X { get; set; }
    [ProtoMember(3)] public int Y { get; set; }
    [ProtoMember(4)] public int Z { get; set; }
    [ProtoMember(5)] public float Distance { get; set; }
    [ProtoMember(6)] public bool Locked { get; set; }
    [ProtoMember(7)] public string OwnerName { get; set; }
}
