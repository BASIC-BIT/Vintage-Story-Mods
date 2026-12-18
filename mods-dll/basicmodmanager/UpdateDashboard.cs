using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using ProperVersion;

namespace BasicModManager;

internal sealed class UpdateDashboard(ModDb modDb, TimeProvider? clock = null)
{
    private const int MaxConcurrentChecks = InventoryLookup.BatchSize;
    private static readonly TimeSpan AutomaticRefresh = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CheckCooldown = TimeSpan.FromSeconds(30);
    private readonly TimeProvider timeProvider = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim refresh = new(1);
    private readonly ConcurrentDictionary<CheckKey, CheckResult> cache = new();
    private long completedRefresh;

    internal InstalledModEntry[] Snapshot(Inventory inventory, bool queueDetails = false)
    {
        var rows = Rows(inventory);
        var entries = rows.Select(row => Entry(inventory, row)).ToArray();
        if (!queueDetails) return entries;

        // Keep the first reply small even when the cache contains a changelog for every mod.
        // A deferred cache hit can be served without another ModDB request.
        var remaining = 16_000;
        var now = timeProvider.GetUtcNow();
        for (var i = 0; i < entries.Length; i++)
        {
            var item = entries[i];
            item.DetailsPending = rows[i].Status is null && (OperatorView.Unchecked(item)
                || !cache.TryGetValue(rows[i].Key, out var prior) || Due(prior, now, automatic: true));
            if (item.InstalledNotes.Length > remaining)
            {
                item.InstalledNotes = "";
                item.DetailsPending = true;
            }
            remaining -= item.InstalledNotes.Length;
        }
        return entries;
    }

    private static bool Due(CheckResult cached, DateTimeOffset now, bool automatic) =>
        now - cached.LastAttempt >= (automatic && !cached.Stale && cached.Status != "Check failed"
            ? AutomaticRefresh : CheckCooldown);

    internal async Task<InstalledModEntry[]> Lookup(Inventory inventory, string[] ids, CancellationToken cancel, bool retry = false)
    {
        if (!InventoryLookup.ValidBatch(ids)) throw new ArgumentException("Invalid metadata batch.", nameof(ids));
        var result = await Refresh(inventory, cancel, onlyId: retry && ids.Length == 1 ? ids[0] : null,
            batch: ids.ToHashSet(StringComparer.Ordinal));
        cancel.ThrowIfCancellationRequested();
        return result;
    }

    internal async Task<InstalledModEntry[]> Refresh(Inventory inventory, CancellationToken cancel, string? onlyId = null,
        HashSet<string>? batch = null)
    {
        var all = Rows(inventory);
        var rows = batch is null ? all : all.Where(row => batch.Contains(row.Key.Id)).ToArray();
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
            var activeKeys = all.Select(row => row.Key).ToHashSet();
            foreach (var key in cache.Keys)
                if (!activeKeys.Contains(key)) cache.TryRemove(key, out _);

            var now = timeProvider.GetUtcNow();
            // A manual retry of one failed check can bypass the batch cooldown. Concurrent requests
            // for the same row still share a completed attempt.
            var uncheckedRows = rows.Where(row => row.Status is null && (onlyId is null || row.Key.Id == onlyId)
                && (!cache.TryGetValue(row.Key, out var cached) || (cached.Revision <= requestedAfter
                    && (Due(cached, now, automatic: batch is not null)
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
        Release? local = null;
        try
        {
            var releases = await modDb.Releases(key.Id, key.Version, key.Game, cancel, key.Target);
            var advisory = GameAdvisory(releases.Catalog, key.Version, key.Game);
            local = InstalledRelease(releases.Catalog, key.Version);
            if (releases.Exact.FirstOrDefault() is { } selected)
            {
                try
                {
                    await modDb.Resolve(key.Id, selected, cancel);
                    cache[key] = new("Update available", selected.Version, "", time, time, false, revision,
                        selected.Id, Preview(selected.Changelog), advisory, local);
                }
                catch (InvalidOperationException error)
                {
                    cache[key] = new("Blocked", selected.Version, error.Message, time, time, false, revision, Advisory: advisory, Installed: local);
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
                ? new("Current", "", "No newer release listed on ModDB.", time, time, false, revision, Advisory: advisory, Installed: local)
                : new("Blocked", blocked.Release.Version, blocked.BlockReason ?? "No eligible ZIP.", time, time, false, revision, Advisory: advisory, Installed: local);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or JsonException
            || error is OperationCanceledException)
        {
            // A failed download-link lookup must not discard an already matched installed release.
            var detail = local is null ? "The ModDB check failed." : "Couldn’t verify the newer release on ModDB.";
            cache[key] = cache.TryGetValue(key, out var previous) && previous.Status != "Check failed"
                ? previous with { Stale = true, Revision = revision, LastAttempt = time, Installed = local ?? previous.Installed }
                : new("Check failed", "", detail, time, time, false, revision, Installed: local);
        }
    }

    internal static Release? InstalledRelease(ListedRelease[] catalog, string version)
    {
        // SemVer precedence ignores build metadata. Two builds can have different notes.
        var matches = catalog.Where(item => item.Release.Version.TrimStart('v') == version.TrimStart('v'))
            .Select(item => item.Release).Take(2).ToArray();
        return matches is [var match] ? match : null;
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
        var roots = inventory.Roots.ToHashSet(Paths.Comparer);
        var mods = Path.Combine(inventory.DataPath, "Mods");
        var stableGame = ModDb.Stable(inventory.Game, out _);
        return inventory.Mods.Where(mod => mod.Id is not ("game" or "survival" or "creative" or UpdaterService.ModId))
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .Select(mod =>
            {
                var legacy = mod.Id == UpdaterService.LegacyModId;
                var (status, detail) = mod switch
                {
                    // Shown so a disabled copy is visible too. The service refuses every change to it.
                    _ when legacy => ("Blocked", "This is the old ModDB Updater preview. Remove its ZIP from the Mods folder by hand "
                        + "with the game or server stopped."),
                    _ when !inventory.CanLoad(mod.Side) => ("Blocked", inventory.Local ? "Server only." : "Client only."),
                    _ when pins.Contains(mod.Id) => ("Pinned", "Pinned in the BASIC Mod Manager config."),
                    _ when counts[mod.Id] > 1 => ("Blocked", "Multiple installed sources have this mod ID."),
                    _ when DisabledList.Mentions(inventory.Disabled, mod.Id) =>
                        ("Blocked", "This mod has a disabled entry. Enable it before updating."),
                    _ when inventory.Local && (!mod.Ready || inventory.OtherSources.Contains(mod.Id)) =>
                        ("Blocked", "This ZIP isn’t active in this world."),
                    _ when !mod.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                        || !roots.Contains(Path.GetDirectoryName(mod.Path) ?? "") =>
                        ("Blocked", "Only ZIPs in the active Mods folder are eligible."),
                    _ when !ModDb.ValidId(mod.Id) => ("Blocked", "The installed mod ID cannot be checked on ModDB."),
                    _ when !ModDb.Stable(mod.Version, out _) || !stableGame =>
                        ("Blocked", "The installed mod and game must both have stable version numbers."),
                    _ => ((string?)null, "")
                };
                // The service repeats every check before acting. These only decide which buttons to show.
                var managed = !legacy && ModDb.ValidId(mod.Id) && !pins.Contains(mod.Id) && counts[mod.Id] == 1 && !inventory.OtherSources.Contains(mod.Id)
                    && !inventory.Pending.Contains(mod.Id) && mod.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && Paths.Comparer.Equals(Path.GetDirectoryName(mod.Path), mods);
                return new Row(new(mod.Id, mod.Version, inventory.Game, mod.Path, inventory.Target), mod, status, detail,
                    State(inventory, mod), managed && ModSetJournal.RemovableVersion(mod.Version),
                    // Disable stops a loaded ZIP or cancels a pending enable. A ZIP the loader refused has nothing to stop.
                    managed && (mod.Loaded || DisabledList.Disables(inventory.LoadDisabled, mod.Id, mod.Version))
                        && DisabledList.Nameable(mod.Version) && !DisabledList.Disables(inventory.Disabled, mod.Id, mod.Version),
                    managed && DisabledList.Mentions(inventory.Disabled, mod.Id));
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
            InstalledReleaseId = result?.Installed?.Id ?? 0,
            Published = result?.Installed?.Published ?? "",
            InstalledNotes = result?.Installed?.Changelog ?? "",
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
            ReusedCheck = result is not null && result.Revision < revision,
            State = row.State,
            CanRemove = row.CanRemove,
            CanDisable = row.CanDisable,
            CanEnable = row.CanEnable
        };
    }

    // Compare the disabled list with what the loader actually loaded at startup.
    // The client reads its list on every world load. The server reads its own only at startup.
    // A ZIP that was not disabled at load was skipped for another reason, such as a duplicate ID. Its status says why.
    internal static string State(Inventory inventory, Installed mod) =>
        (DisabledList.Disables(inventory.Disabled, mod.Id, mod.Version), mod.Loaded) switch
        {
            (false, true) => "Enabled",
            (true, false) => "Disabled",
            (true, true) => inventory.Local ? "Disabled on next world load" : "Disabled on next restart",
            _ when DisabledList.Disables(inventory.LoadDisabled, mod.Id, mod.Version) =>
                inventory.Local ? "Enabled on next world load" : "Enabled on next restart",
            _ => ""
        };

    private sealed record Row(CheckKey Key, Installed Mod, string? Status, string Detail, string State,
        bool CanRemove, bool CanDisable, bool CanEnable);
    private readonly record struct CheckKey(string Id, string Version, string Game, string Path, ModTarget Target);
    private sealed record CheckResult(string Status, string Version, string Detail,
        DateTimeOffset CheckedAt, DateTimeOffset LastAttempt, bool Stale, long Revision, int ReleaseId = 0, string Preview = "", string Advisory = "", Release? Installed = null);
}
