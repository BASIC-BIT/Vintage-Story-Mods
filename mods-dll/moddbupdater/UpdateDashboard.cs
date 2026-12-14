using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using ProperVersion;

namespace ModDbUpdater;

internal sealed class UpdateDashboard(ModDb modDb, TimeProvider? clock = null)
{
    private const int MaxConcurrentChecks = 4;
    private static readonly TimeSpan CheckCooldown = TimeSpan.FromSeconds(30);
    private readonly TimeProvider timeProvider = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim refresh = new(1);
    private readonly ConcurrentDictionary<CheckKey, CheckResult> cache = new();
    private long completedRefresh;

    internal InstalledModEntry[] Snapshot(Inventory inventory) =>
        Rows(inventory).Select(row => Entry(inventory, row)).ToArray();

    internal async Task<InstalledModEntry[]> Refresh(Inventory inventory, CancellationToken cancel, string? onlyId = null)
    {
        var rows = Rows(inventory);
        var requestedAfter = Volatile.Read(ref completedRefresh);
        try
        {
            await refresh.WaitAsync(cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return rows.Select(row => Entry(inventory, row)).ToArray();
        }

        var revision = completedRefresh + 1;
        try
        {
            var activeKeys = rows.Select(row => row.Key).ToHashSet();
            foreach (var key in cache.Keys)
                if (!activeKeys.Contains(key)) cache.TryRemove(key, out _);

            var now = timeProvider.GetUtcNow();
            // A manual retry of one failed check can bypass the batch cooldown. Concurrent requests
            // for the same row still share a completed attempt.
            var uncheckedRows = rows.Where(row => row.Status is null && (onlyId is null || row.Key.Id == onlyId)
                && (!cache.TryGetValue(row.Key, out var cached) || (cached.Revision <= requestedAfter
                    && (now - cached.LastAttempt >= CheckCooldown
                        || onlyId is not null && (cached.Stale || cached.Status == "Check failed")))));
            await Parallel.ForEachAsync(uncheckedRows, new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxConcurrentChecks,
                CancellationToken = cancel
            }, (row, token) => Check(row.Key, revision, token));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Return any checks that completed within the batch deadline.
        }
        finally
        {
            Volatile.Write(ref completedRefresh, revision);
            refresh.Release();
        }

        return rows.Select(row => Entry(inventory, row,
            !cancel.IsCancellationRequested && (onlyId is null || row.Key.Id == onlyId) ? revision : 0)).ToArray();
    }

    private async ValueTask Check(CheckKey key, long revision, CancellationToken cancel)
    {
        var time = timeProvider.GetUtcNow();
        try
        {
            var releases = await modDb.Releases(key.Id, key.Version, key.Game, cancel);
            var advisory = GameAdvisory(releases.Catalog, key.Version, key.Game);
            if (releases.Exact.FirstOrDefault() is { } selected)
            {
                try
                {
                    await modDb.Resolve(key.Id, selected, cancel);
                    cache[key] = new("Update available", selected.Version, "", time, time, false, revision,
                        selected.Id, Preview(selected.Changelog), advisory);
                }
                catch (InvalidOperationException error)
                {
                    cache[key] = new("Blocked", selected.Version, error.Message, time, time, false, revision, Advisory: advisory);
                }

                return;
            }

            if (releases.Catalog.Length == 0)
            {
                cache[key] = new("Blocked", "", "No public releases found on ModDB.", time, time, false, revision);
                return;
            }

            ModDb.Stable(key.Version, out var installed);
            var blocked = releases.Catalog.FirstOrDefault(entry =>
                SemVer.TryParse(entry.Release.Version.TrimStart('v'), out var version)
                && version.CompareTo(installed) > 0);
            cache[key] = blocked is null
                ? new("Current", "", "No newer release listed on ModDB.", time, time, false, revision, Advisory: advisory)
                : new("Blocked", blocked.Release.Version, blocked.BlockReason ?? "No eligible ZIP.", time, time, false, revision, Advisory: advisory);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or JsonException
            || error is OperationCanceledException)
        {
            const string detail = "The ModDB check failed.";
            cache[key] = cache.TryGetValue(key, out var previous) && previous.Status != "Check failed"
                ? previous with { Stale = true, Revision = revision, LastAttempt = time }
                : new("Check failed", "", detail, time, time, false, revision);
        }
    }

    internal static string GameAdvisory(ListedRelease[] catalog, string version, string game)
    {
        if (!ModDb.Stable(game, out var running) || !ModDb.Stable(version, out var local)) return "";
        var installed = catalog.Where(item => ModDb.Stable(item.Release.Version, out var listed)
            && listed.CompareTo(local) == 0).ToArray();
        if (installed.Length == 0) return "";
        var tags = installed.SelectMany(release => release.Tags).Distinct().ToArray();
        if (tags.Any(tag => ModDb.Stable(tag, out var patch) && patch.CompareTo(running) == 0)) return "";
        return tags.Length == 0 ? "No game versions listed." : $"ModDB doesn’t list {game}. {ListedVersions(tags)}";
    }

    internal static string ListedVersions(string[] tags)
    {
        if (tags.Length == 0) return "No game versions listed.";
        var newest = tags.OrderByDescending(value => ModDb.Stable(value, out var parsed) ? parsed : null);
        return $"Listed for {string.Join(", ", newest.Take(5))}" + (tags.Length > 5 ? $" (+{tags.Length - 5} more)" : "");
    }

    internal static string Preview(string? notes)
    {
        const int limit = 300;
        if (string.IsNullOrWhiteSpace(notes)) return "";
        var summary = notes.Replace("\n\n", "\n").Trim();
        if (summary.Length <= limit) return summary;
        var end = summary.LastIndexOfAny([' ', '\n'], limit - 1);
        if (end < limit * .75) end = char.IsHighSurrogate(summary[limit - 2]) ? limit - 2 : limit - 1;
        var snippet = summary[..end].TrimEnd();
        return snippet.EndsWith('.') || snippet.EndsWith('!') || snippet.EndsWith('?') ? snippet : snippet + "…";
    }

    private static Row[] Rows(Inventory inventory)
    {
        var counts = inventory.Mods.CountBy(mod => mod.Id).ToDictionary(pair => pair.Key, pair => pair.Value);
        var pins = inventory.Pins.ToHashSet(StringComparer.Ordinal);
        var disabled = inventory.Disabled.Select(key => key.Split('@', 2)[0]).ToHashSet(StringComparer.Ordinal);
        var roots = inventory.Roots.ToHashSet(StringComparer.Ordinal);
        var stableGame = ModDb.Stable(inventory.Game, out _);
        return inventory.Mods.Where(mod => mod.Id is not ("game" or "survival" or "creative" or UpdaterService.ModId))
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .Select(mod =>
            {
                var (status, detail) = mod switch
                {
                    _ when pins.Contains(mod.Id) => ("Pinned", "Pinned in the server updater config."),
                    _ when counts[mod.Id] > 1 => ("Blocked", "Multiple installed sources have this mod ID."),
                    _ when disabled.Contains(mod.Id) => ("Blocked", "The server has a disabled entry for this mod."),
                    _ when !mod.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                        || !roots.Contains(Path.GetDirectoryName(mod.Path) ?? "") =>
                        ("Blocked", "Only ZIPs in the server's resolved mod folders are eligible."),
                    _ when !ModDb.ValidId(mod.Id) => ("Blocked", "The installed mod ID cannot be checked on ModDB."),
                    _ when !ModDb.Stable(mod.Version, out _) || !stableGame =>
                        ("Blocked", "The installed mod and game must both have stable version numbers."),
                    _ => ((string?)null, "")
                };
                return new Row(new(mod.Id, mod.Version, inventory.Game, mod.Path), mod, status, detail);
            }).ToArray();
    }

    private InstalledModEntry Entry(Inventory inventory, Row row, long revision = 0)
    {
        var result = row.Status is null ? cache.GetValueOrDefault(row.Key) : null;
        return new InstalledModEntry
        {
            Id = row.Mod.Id,
            Name = row.Mod.Name,
            Version = row.Mod.Version,
            AvailableReleaseId = result?.ReleaseId ?? 0,
            ReleasePreview = result is { Stale: false } ? result.Preview : "",
            Label = $"{row.Mod.Name} [{row.Mod.Id}] {row.Mod.Version}"
                + (inventory.Pins.Contains(row.Mod.Id) ? " (pinned)" : ""),
            Status = row.Status ?? result?.Status ?? "Unchecked",
            AvailableVersion = result?.Version ?? "",
            CheckDetail = result is { Stale: true } ? "The last successful result is out of date." : result?.Detail ?? row.Detail,
            CheckedAt = result?.CheckedAt.ToString("O", CultureInfo.InvariantCulture) ?? "",
            Stale = result?.Stale ?? false,
            GameAdvisory = result is { Stale: false } ? result.Advisory : "",
            ReusedCheck = result is not null && result.Revision < revision
        };
    }

    private sealed record Row(CheckKey Key, Installed Mod, string? Status, string Detail);
    private readonly record struct CheckKey(string Id, string Version, string Game, string Path);
    private sealed record CheckResult(string Status, string Version, string Detail,
        DateTimeOffset CheckedAt, DateTimeOffset LastAttempt, bool Stale, long Revision, int ReleaseId = 0, string Preview = "", string Advisory = "");
}
