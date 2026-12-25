using System;
using thebasics.Extensions;
using thebasics.ModSystems.HomeSpawn;
using Vintagestory.API.Server;

namespace thebasics.ModSystems.Teleportation;

public static class TeleportBackUtil
{
    private const string BackLocationModDataKey = "BASIC_BACK_LOCATION";

    /// <summary>
    /// Moves shorter than this (in blocks) are not treated as teleports for /back. The game uses TeleportToDouble
    /// for small repositioning too, such as standing a player up next to a bed or loom when they dismount.
    /// </summary>
    internal const double MinRecordDistance = 8;

    internal static bool ShouldRecord(double fromX, double fromY, double fromZ, double toX, double toY, double toZ)
    {
        var dx = toX - fromX;
        var dy = toY - fromY;
        var dz = toZ - fromZ;
        return dx * dx + dy * dy + dz * dz >= MinRecordDistance * MinRecordDistance;
    }

    public static void RecordPreviousLocation(IServerPlayer player)
    {
        if (player?.Entity == null)
        {
            return;
        }

        player.SetModData(BackLocationModDataKey, new TeleportBackEntry
        {
            Location = HomeSpawnLocation.From(player.Entity.Pos),
            RecordedUtcTicks = DateTime.UtcNow.Ticks
        });
    }

    public static bool TryGetPreviousLocation(IServerPlayer player, int expiresAfterSeconds, out HomeSpawnLocation location, out bool expired)
    {
        location = null;
        expired = false;

        var entry = player?.GetModData<TeleportBackEntry>(BackLocationModDataKey);
        if (entry?.Location == null || entry.RecordedUtcTicks <= 0)
        {
            return false;
        }

        expired = IsExpired(entry.RecordedUtcTicks, expiresAfterSeconds, DateTime.UtcNow);
        if (expired)
        {
            return false;
        }

        location = entry.Location;
        return true;
    }

    internal static bool IsExpired(long recordedUtcTicks, int expiresAfterSeconds, DateTime nowUtc)
    {
        return expiresAfterSeconds > 0 && nowUtc - new DateTime(recordedUtcTicks, DateTimeKind.Utc) > TimeSpan.FromSeconds(expiresAfterSeconds);
    }
}
