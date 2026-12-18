namespace ModDbUpdater;

internal sealed record VerifiedCandidate(string ModId, string Version, int ReleaseId, string Sha256, Package Manifest);

internal enum UpdatePlanIssueKind
{
    InvalidCandidate,
    Duplicate,
    Pinned,
    Disabled,
    InvalidDependency,
    MissingDependency,
    IncompatibleDependency,
    UnavailableDependency,
    RemovedDependency
}

internal sealed record UpdatePlanIssue(UpdatePlanIssueKind Kind, string ModId, string Message,
    string? DependencyId = null, string? Requirement = null);

internal sealed record UpdatePlanValidation(VerifiedCandidate[] Candidates, Installed[] FinalInventory,
    UpdatePlanIssue[] Issues)
{
    internal bool Accepted => Issues.Length == 0;
}

internal static class UpdatePlanner
{
    // Removed IDs leave the final inventory. Mods that stay and still require one block the plan.
    internal static UpdatePlanValidation Validate(Inventory inventory, IReadOnlyCollection<VerifiedCandidate> candidates,
        IReadOnlyCollection<string>? removals = null)
    {
        var selected = candidates.OrderBy(candidate => candidate.ModId, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.ReleaseId)
            .ThenBy(candidate => candidate.Version, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Sha256, StringComparer.Ordinal)
            .ToArray();
        var removed = (removals ?? []).ToHashSet(StringComparer.Ordinal);
        var issues = new List<UpdatePlanIssue>();
        if (selected.Length == 0 && removed.Count == 0)
            issues.Add(new(UpdatePlanIssueKind.InvalidCandidate, "", "Select at least one verified release."));

        var byId = inventory.Mods.ToLookup(mod => mod.Id, StringComparer.Ordinal);
        foreach (var id in removed.Order(StringComparer.Ordinal))
            if (CheckRemoval(inventory, byId[id].Count(), id, selected) is { } refused)
                issues.Add(refused);
        var replacements = new Dictionary<string, Installed>(StringComparer.Ordinal);
        foreach (var choices in selected.GroupBy(candidate => candidate.ModId, StringComparer.Ordinal))
        {
            var id = choices.Key;
            var originals = byId[id].ToArray();
            if (choices.Count() > 1 || originals.Length > 1)
            {
                issues.Add(new(UpdatePlanIssueKind.Duplicate, id, choices.Count() > 1
                    ? $"Select only one version of {id}." : $"More than one installed mod uses the ID {id}."));
                continue;
            }

            var candidate = choices.Single();
            var original = originals.SingleOrDefault();
            var issue = CheckCandidate(inventory, original, candidate);
            if (issue is not null)
            {
                issues.Add(issue);
                continue;
            }

            var manifest = candidate.Manifest;
            replacements.Add(id, new Installed(id, original?.Name ?? id, manifest.Version, manifest.Side, "",
                manifest.Dependencies.OrderBy(dependency => dependency.Key, StringComparer.Ordinal).ToArray(), Ready: false));
        }

        var unchanged = inventory.Mods.Where(mod => !replacements.ContainsKey(mod.Id) && !removed.Contains(mod.Id)
                && !IsDisabled(inventory, mod) && (!inventory.Local || mod.Ready && inventory.CanLoad(mod.Side)))
            .ToArray();
        var final = unchanged.Concat(replacements.Values)
            .OrderBy(mod => mod.Id, StringComparer.Ordinal)
            .ThenBy(mod => mod.Path, StringComparer.Ordinal)
            .ThenBy(mod => mod.Version, StringComparer.Ordinal)
            .ToArray();
        issues.AddRange(DependencyIssues(inventory, final, replacements, removed, audit: false));
        return new(selected, final, issues.ToArray());
    }

    // Inspect the active snapshot. Only the affected graph blocks a new change.
    internal static UpdatePlanValidation Inspect(Inventory inventory)
    {
        var active = inventory.Mods.Where(mod => inventory.CanLoad(mod.Side) && !IsDisabled(inventory, mod)
                && (!inventory.Local || mod.Ready))
            .OrderBy(mod => mod.Id, StringComparer.Ordinal).ToArray();
        return new([], active, DependencyIssues(inventory, active, new(StringComparer.Ordinal), [], audit: true));
    }

    private static UpdatePlanIssue[] DependencyIssues(Inventory inventory, Installed[] final,
        Dictionary<string, Installed> replacements, HashSet<string> removed, bool audit)
    {
        var issues = new List<UpdatePlanIssue>();
        var finalById = final.ToLookup(mod => mod.Id, StringComparer.Ordinal);

        if (audit)
            foreach (var group in finalById.Where(group => group.Count() > 1))
                issues.Add(new(UpdatePlanIssueKind.Duplicate, group.Key, $"Multiple installed copies use the ID {group.Key}."));

        var forward = new Queue<Installed>(audit ? final : replacements.Values);
        var visited = new HashSet<Installed>();
        var checkedEdges = new HashSet<(Installed Owner, string Dependency, string Requirement)>();
        while (forward.TryDequeue(out var mod))
        {
            if (!visited.Add(mod)) continue;
            foreach (var (dependency, requirement) in mod.Dependencies.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                if (CheckDependency(mod, dependency, requirement) is { } provider)
                    forward.Enqueue(provider);
        }

        foreach (var mod in final.Where(mod => !replacements.ContainsKey(mod.Id)))
            foreach (var (dependency, requirement) in mod.Dependencies.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                if (replacements.ContainsKey(dependency) || removed.Contains(dependency))
                    CheckDependency(mod, dependency, requirement);

        return issues.ToArray();

        Installed? CheckDependency(Installed owner, string dependency, string requirement)
        {
            if (!checkedEdges.Add((owner, dependency, requirement))) return null;
            var description = requirement is "" or "*" ? dependency : $"{dependency} {requirement} or newer";
            UpdatePlanIssue Failure(UpdatePlanIssueKind kind, string reason) =>
                new(kind, owner.Id, $"{owner.Id} requires {description}. {reason}", dependency, requirement);

            var providers = finalById[dependency].ToArray();
            if (!ModDb.ValidId(dependency) || dependency == owner.Id)
                issues.Add(Failure(UpdatePlanIssueKind.InvalidDependency, "The dependency ID is invalid or refers to the mod itself."));
            else if (dependency == "game")
            {
                if (!UpdaterService.Satisfies(inventory.Game, requirement))
                    issues.Add(Failure(UpdatePlanIssueKind.IncompatibleDependency, $"This {inventory.Machine} runs Vintage Story {inventory.Game}."));
            }
            else if (providers.Length > 1)
                issues.Add(Failure(UpdatePlanIssueKind.Duplicate, $"Multiple installed copies use the ID {dependency}."));
            else if (providers.SingleOrDefault() is not { } provider)
            {
                if (removed.Contains(dependency))
                    issues.Add(Failure(UpdatePlanIssueKind.RemovedDependency, $"You selected {dependency} for removal."));
                else if (HasDisabledSelection(inventory, dependency))
                    issues.Add(Failure(UpdatePlanIssueKind.Disabled, $"{dependency} has a disabled ID or version."));
                else if (inventory.Pins.Contains(dependency))
                    issues.Add(Failure(UpdatePlanIssueKind.Pinned, $"{dependency} is pinned."));
                else
                    issues.Add(Failure(UpdatePlanIssueKind.MissingDependency, $"Select a compatible version of {dependency} and verify both mods together."));
            }
            else if (!UpdaterService.Satisfies(provider.Version, requirement))
                issues.Add(Failure(UpdatePlanIssueKind.IncompatibleDependency, replacements.ContainsKey(dependency)
                    ? $"You selected {dependency} {provider.Version}." : $"The {inventory.Machine} has {dependency} {provider.Version} installed."));
            else if (!inventory.CanLoad(provider.Side) || (!provider.Ready && !replacements.ContainsKey(dependency)))
                issues.Add(Failure(UpdatePlanIssueKind.UnavailableDependency, $"{dependency} is not running on the {inventory.Machine}."));
            else
                return provider;
            return null;
        }
    }

    private static UpdatePlanIssue? CheckCandidate(Inventory inventory, Installed? original, VerifiedCandidate candidate)
    {
        var id = candidate.ModId;
        var manifest = candidate.Manifest;
        if (!inventory.CanLoad(manifest.Side) && manifest.Side is "client" or "server")
            return new(UpdatePlanIssueKind.InvalidCandidate, id, inventory.Local
                ? $"{id} is a server-only mod. My Mods can’t install it."
                : $"{id} is a client-only mod. Server Mods can’t install it.");
        if (!ModDb.ValidId(id) || candidate.ReleaseId <= 0 || candidate.Sha256.Length != 64
            || !candidate.Sha256.All(Uri.IsHexDigit) || !ModDb.Stable(candidate.Version, out _)
            || manifest.Id != id || manifest.Version != candidate.Version
            || !inventory.CanLoad(manifest.Side)
            || (original is not null && original.Side != manifest.Side))
            return new(UpdatePlanIssueKind.InvalidCandidate, id, $"The verified ZIP for {id} does not match an eligible exact release.");

        if (id is "game" or "creative" or "survival" or UpdaterService.ModId)
            return new(UpdatePlanIssueKind.InvalidCandidate, id, $"{id} cannot be changed by this updater.");
        if (inventory.OtherSources.Contains(id) || inventory.Local && original is { Ready: false })
            return new(UpdatePlanIssueKind.InvalidCandidate, id, $"{id} is not active from this profile’s Mods folder.");
        if (inventory.Pins.Contains(id))
            return new(UpdatePlanIssueKind.Pinned, id, $"{id} is pinned.");
        if (HasDisabledSelection(inventory, id))
            return new(UpdatePlanIssueKind.Disabled, id, $"{id} has a disabled ID or version.");
        return null;
    }

    // A disabled or inactive ZIP may be removed. Updating one stays refused in CheckCandidate.
    private static UpdatePlanIssue? CheckRemoval(Inventory inventory, int installed, string id, VerifiedCandidate[] selected)
    {
        if (id is "game" or "creative" or "survival" or UpdaterService.ModId)
            return new(UpdatePlanIssueKind.InvalidCandidate, id, $"{id} cannot be changed by this updater.");
        if (inventory.OtherSources.Contains(id))
            return new(UpdatePlanIssueKind.InvalidCandidate, id, $"{id} is not active from this profile’s Mods folder.");
        if (inventory.Pins.Contains(id))
            return new(UpdatePlanIssueKind.Pinned, id, $"{id} is pinned.");
        if (installed > 1 || selected.Any(candidate => candidate.ModId == id))
            return new(UpdatePlanIssueKind.Duplicate, id, installed > 1
                ? $"More than one installed mod uses the ID {id}." : $"Select only one change for {id}.");
        return installed == 0 ? new(UpdatePlanIssueKind.InvalidCandidate, id, $"{id} is not installed.") : null;
    }

    private static bool HasDisabledSelection(Inventory inventory, string id) =>
        inventory.Disabled.Any(key => key == id || key.StartsWith(id + "@", StringComparison.Ordinal));

    private static bool IsDisabled(Inventory inventory, Installed mod) =>
        inventory.Disabled.Contains(mod.Id) || inventory.Disabled.Contains($"{mod.Id}@{mod.Version}");
}
