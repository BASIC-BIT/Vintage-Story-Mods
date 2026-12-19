namespace BasicModManager;

internal sealed partial class UpdaterService
{
    private async Task<UpdaterResult> Browse(Inventory inventory, UpdateRequest request, CancellationToken cancel)
    {
        if (request.Action == "details")
        {
            var detail = await modDb.Details(request.ModId, cancel);
            if (detail is null) return new("ModDB no longer lists this mod.");
            var entry = new CatalogEntry
            {
                Id = request.ModId,
                Name = detail.Name,
                Summary = detail.Description,
                Side = detail.Side,
                Author = detail.Author,
                Tags = detail.Tags,
                Thumbnail = detail.LogoUrl ?? "",
                Images = detail.ImageUrls,
                Url = detail.PublicUrl,
                Downloads = detail.Downloads,
                Comments = detail.Comments,
                Follows = detail.Follows,
                Category = "m"
            };
            return new($"{entry.Name}\n{entry.Url}\n{entry.Summary}", CatalogDetail: entry);
        }

        var page = await modDb.Search(request, inventory.Game, cancel);
        // Tag lookup is ancillary. Search remains useful when that endpoint is unavailable.
        CatalogTag[] tags = [];
        string[] versions = [];
        if (!request.HasCatalogFilters)
        {
            try
            {
                tags = (await modDb.Tags(cancel)).Select(tag => new CatalogTag { Id = tag.Id, Name = tag.Name }).ToArray();
            }
            catch (Exception error) when (error is HttpRequestException or IOException or System.Text.Json.JsonException)
            {
                // The current page still works without a tag picker.
            }

            try
            {
                versions = await modDb.GameVersions(cancel);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or System.Text.Json.JsonException)
            {
                // Browsing all versions does not require a game tag.
            }
        }

        var entries = (await modDb.WithArtwork(page.Mods, cancel)).Select(item => new CatalogEntry
        {
            Id = item.Id,
            Name = item.Name,
            Summary = item.Summary,
            Author = item.Author,
            Tags = item.Tags,
            Side = item.Side,
            Thumbnail = item.LogoUrl ?? "",
            Url = item.PublicUrl,
            Downloads = item.Downloads,
            Comments = item.Comments,
            Follows = item.Follows,
            Category = item.Category
        }).ToArray();
        var text = entries.Length == 0 ? "No mods match this search."
            : string.Join('\n', entries.Select(item => $"{item.Id} · {item.Name}"));
        return new(text, Catalog: entries, CatalogTags: tags, CatalogPage: page.Page + 1,
            CatalogTotal: page.Total, CatalogHasMore: page.HasMore, CatalogTruncated: page.Truncated,
            GameVersions: versions, NextCursor: page.NextCursor);
    }

    private (string Summary, string State) TrialBanner(Inventory inventory, string directory)
    {
        try
        {
            var sets = new ModSetJournal(directory, inventory.Roots);
            var set = sets.Read();
            var journal = new TrialJournal(directory, inventory.InRoots);
            var single = journal.Read();
            var status = UseSet(directory, set, single)
                ? SetStatus(inventory, sets, set!)
                : single is null ? null : Status(inventory, journal, single);
            return (status?.TrialSummary ?? "", status?.TrialState ?? "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Text.Json.JsonException)
        {
            return ("Couldn’t read update status. Refresh for details.", "Unknown");
        }
    }

    // A disabled mod may be removed or switched on and off, never updated.
    private static void CheckPermittedMod(Inventory inventory, string id, bool removal = false)
    {
        if (inventory.OtherSources.Contains(id))
            throw new InvalidOperationException("This mod is supplied by a server or another folder. My Mods leaves it alone.");
        if (id is "game" or "creative" or "survival" or ModId or LegacyModId || inventory.Pins.Contains(id))
            throw new InvalidOperationException("Built-in mods, pinned mods and BASIC Mod Manager itself can’t be changed.");
        if (!removal && DisabledList.Mentions(inventory.Disabled, id))
            throw new InvalidOperationException("This mod is disabled. Enable it before updating.");
    }

    private static string CheckAbsent(Inventory inventory, string id, string? armedCandidate = null)
    {
        CheckPermittedMod(inventory, id);
        if (inventory.Mods.Any(mod => mod.Id == id && !Paths.Comparer.Equals(mod.Path, armedCandidate)))
            throw new InvalidOperationException("This mod already has an installed source.");
        var root = Path.Combine(inventory.DataPath, "Mods");
        if (!inventory.Roots.Contains(root, Paths.Comparer) || !Directory.Exists(root))
            throw new InvalidOperationException("The data Mods folder is missing from the active search paths.");
        Paths.RequireUnlinked(root);
        ScanForDuplicates(inventory, id, null, armedCandidate);
        return root;
    }

    private static void CheckInstalledProviders(Inventory inventory, Package package)
    {
        foreach (var dependency in package.Dependencies.Keys)
        {
            if (dependency == "game" || inventory.Find(dependency) is not { } provider
                || !provider.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            Paths.RequireUnlinked(provider.Path);
            var current = ReadArchiveMetadata(provider.Path);
            if (current.Id != provider.Id || current.Version != provider.Version || current.Side != provider.Side)
                throw new InvalidOperationException($"The dependency ZIP changed since startup. Restart or review {provider.Path}.");
            ScanForDuplicates(inventory, provider.Id, provider.Path, null);
        }
    }

    // Mods in an unfinished file change: verified, armed, awaiting keep or rollback, or mid-move.
    private static string[] Pending(Trial? single, ModSetTrial? set) =>
    [
        .. single is not null && !Closed(single) ? [single.ModId] : Array.Empty<string>(),
        .. set is not null && !ModSetJournal.IsTerminal(set) ? set.Members.Select(item => item.ModId) : []
    ];

    // Files already moved for a change that hasn't loaded and been kept. The running inventory no longer
    // shows what loads next, and a record holds no dependencies for its downloads.
    private static bool AwaitingRestart(Trial? single, ModSetTrial? set) =>
        single is not null && !Closed(single) && single.Phase != TrialPhase.Verified
        || set is not null && !ModSetJournal.IsTerminal(set) && set.Phase != TrialPhase.Verified;

    private static Inventory WithPending(Inventory inventory)
    {
        try
        {
            var single = new TrialJournal(inventory.StatePath, inventory.InRoots).Read();
            var set = new ModSetJournal(inventory.StatePath, inventory.Roots).Read();
            return inventory with
            {
                // Until then no row can be switched or removed.
                Pending = AwaitingRestart(single, set) ? inventory.Mods.Select(mod => mod.Id).ToArray() : Pending(single, set)
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Text.Json.JsonException)
        {
            // An unreadable record could cover any mod. Status explains the problem.
            return inventory with { Pending = inventory.Mods.Select(mod => mod.Id).ToArray() };
        }
    }

    private static bool OriginalLoaded(Inventory inventory, Trial trial) => trial.IsInstall
        ? inventory.Ready && inventory.Mods.All(mod => mod.Id != trial.ModId)
        : Matches(inventory, trial.ModId, trial.OriginalVersion, trial.OriginalPath);
}
