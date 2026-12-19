namespace BasicModManager;

internal static class ClientInventory
{
    // A multiplayer loader also searches the game's own files, extra mod paths and
    // a per-server download cache. None is an installation target for My Mods.
    internal static Inventory FromLoader(Installed[] loaded, IEnumerable<string> searchPaths, string[] disabled,
        string[] pins, string dataPath, string game, int skipped)
    {
        var data = Path.GetFullPath(dataPath);
        var root = Path.Combine(data, "Mods");
        if (!searchPaths.Any(path => Paths.Comparer.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), root)))
            throw new InvalidOperationException("The game isn’t loading mods from this profile’s Mods folder.");

        bool Included(Installed mod) => mod.Id is "game" or "creative" or "survival"
            || Paths.Comparer.Equals(Path.GetDirectoryName(mod.Path), root);

        return new Inventory(loaded.Where(Included).ToArray(), [root], disabled, pins, data, game, true, skipped, ModTarget.Client)
        {
            OtherSources = loaded.Where(mod => !Included(mod)).Select(mod => mod.Id).Distinct().ToArray()
        };
    }

    // ModLoader.Mods omits disabled and shadowed ZIPs. Read those manifests once off the game
    // thread so a disabled ZIP neither disappears from Installed nor counts as a running dependency.
    // A server lists only ZIPs disabled now or at boot. Any other unknown ZIP stays a refusal.
    internal static Inventory IncludeInactive(Inventory inventory, CancellationToken cancel)
    {
        inventory.RequireProfileRoot();
        if (inventory.Local) Paths.RequireUnlinked(inventory.Roots.Single());
        var active = inventory.Mods.Select(mod => mod.Path).ToHashSet(Paths.Comparer);
        var entries = inventory.Mods.ToList();
        var originals = RetainedUpgrades(inventory);
        var skipped = inventory.SkippedEntries;
        foreach (var file in inventory.Roots.SelectMany(root =>
        {
            // A root that vanished, is linked or can't be listed is skipped like a malformed ZIP. File operations check it again.
            try
            {
                if (!Directory.Exists(root)) return [];
                Paths.RequireUnlinked(root);
                return Directory.GetFiles(root);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                skipped++;
                return [];
            }
        }))
        {
            cancel.ThrowIfCancellationRequested();
            if (active.Contains(file) || !file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                Paths.RequireUnlinked(file);
                var info = UpdaterService.ReadArchiveMetadata(file);
                if (originals.TryGetValue(file, out var original) && original.Id == info.Id
                    && original.Version == info.Version && OriginalMatches(file, original.Hash)) continue;
                if (!inventory.Local && !DisabledList.Disables(inventory.Disabled, info.Id, info.Version)
                    && !DisabledList.Disables(inventory.LoadDisabled, info.Id, info.Version)) continue;
                entries.Add(new(info.Id, info.Id, info.Version, info.Side, file, info.Dependencies.ToArray(), false, Loaded: false));
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // Retain the listing warning. File operations independently verify every ZIP on disk.
                skipped++;
            }
        }
        return inventory with { Mods = entries.ToArray(), SkippedEntries = skipped };
    }

    // During an upgrade the known fallback is intentionally left in Mods until Keep.
    // Hide only the recorded bytes and only when the exact replacement is running.
    private static Dictionary<string, (string Id, string Version, string Hash)> RetainedUpgrades(Inventory profile)
    {
        var matches = new Dictionary<string, (string, string, string)>(Paths.Comparer);
        try
        {
            var direct = new TrialJournal(profile.StatePath, profile.InRoots).Read();
            var group = new ModSetJournal(profile.StatePath, profile.Roots).Read();
            if (direct is { Phase: TrialPhase.Armed, IsInstall: false }
                && UpdaterService.Matches(profile, direct.ModId, direct.CandidateVersion, direct.CandidatePath))
                matches[direct.OriginalPath] = (direct.ModId, direct.OriginalVersion, direct.OriginalHash);
            if (group is { Phase: TrialPhase.Armed })
                foreach (var item in group.Members)
                    if (item.OriginalPath is not null && !item.Downgrade && !item.Removal
                        && UpdaterService.Matches(profile, item.ModId, item.CandidateVersion!, item.CandidatePath!))
                        matches[item.OriginalPath] = (item.ModId, item.OriginalVersion!, item.OriginalHash!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Text.Json.JsonException)
        {
            // Status will surface the damaged record. Treat all copies as unverified.
            matches.Clear();
        }
        return matches;
    }

    private static bool OriginalMatches(string path, string hash)
    {
        try { return Paths.IsSingleRegularFile(path) && Archive.Hash(path) == hash; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
