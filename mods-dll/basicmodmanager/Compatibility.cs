using ProperVersion;

namespace BasicModManager;

internal static class Compatibility
{
    internal static UpdatePresentation Audit(Inventory inventory, InstalledModEntry[]? rows = null)
    {
        return WithAdvisories(Describe(inventory, UpdatePlanner.Inspect(inventory), current: true), rows);
    }

    internal static UpdatePresentation WithAdvisories(UpdatePresentation original, InstalledModEntry[]? rows)
    {
        var notes = rows?.Where(item => item.GameAdvisory.Length > 0 && !item.Stale && !item.DetailsPending)
            .Select(item => $"{item.Name} {item.Version}  ·  {item.GameAdvisory}").ToArray() ?? [];
        if (notes.Length == 0) return original;
        var report = new UpdatePresentation
        {
            Heading = original.Heading, Context = original.Context, Summary = original.Summary,
            DetailsLabel = original.DetailsLabel, Details = original.Details, LookupId = original.LookupId,
            ConflictCount = original.ConflictCount, AdvisoryCount = notes.Length
        };
        const string label = "ModDB game version notices";
        if (report.Details.Length > 0) report.Details += $"\n\n{label}\n";
        else report.DetailsLabel = label;
        report.Details += string.Join("\n\n", notes);
        return report;
    }

    internal static UpdaterResult Blocked(Inventory inventory, UpdatePlanValidation validation)
    {
        var report = Describe(inventory, validation, current: false);
        return new($"{report.Heading}\n{report.Details}", Presentation: report);
    }

    private static UpdatePresentation Describe(Inventory inventory, UpdatePlanValidation validation, bool current)
    {
        var groups = validation.Issues.GroupBy(issue => issue.DependencyId ?? issue.ModId, StringComparer.Ordinal)
            .OrderBy(group => group.Key != "game").ThenBy(group => group.Key, StringComparer.Ordinal).ToArray();
        var count = groups.Length;
        var server = $"Vintage Story {inventory.Game}";
        var mods = validation.FinalInventory.Count(mod => mod.Id is not ("game" or "survival" or "creative" or UpdaterService.ModId or UpdaterService.LegacyModId));
        var context = current ? $"{mods} enabled mod{(mods == 1 ? "" : "s")}  ·  {server}"
            : validation.Candidates is [var candidate] ? $"{candidate.ModId} {candidate.Version}  ·  {server}"
            : validation.Candidates.Length == 0 ? $"Selected changes  ·  {server}"
            : $"{validation.Candidates.Length} releases checked  ·  {server}";
        var missing = inventory.SkippedEntries == 0 ? "" : $"  ·  Missing metadata for {inventory.SkippedEntries}";
        var summary = count == 0 ? "All declared version requirements are met."
            : inventory.Local ? current ? "These requirements are unmet in this profile." : "No local mods changed."
            : current ? "These requirements are unmet on the running server." : "No server mods changed.";
        var heading = count == 0 ? (inventory.SkippedEntries > 0 ? "Partial compatibility check" : "Dependencies satisfied")
            : count == 1 ? "1 compatibility conflict" : $"{count} compatibility conflicts";
        var lookup = "";
        var details = new List<string>();
        foreach (var group in groups)
        {
            var id = group.Key;
            var blockers = group.Where(issue => issue.DependencyId is null
                || issue.Kind == UpdatePlanIssueKind.InvalidDependency).Select(issue => issue.Message).Distinct();
            details.AddRange(blockers);
            var requirements = group.Where(issue => issue.DependencyId is not null
                && issue.Kind != UpdatePlanIssueKind.InvalidDependency).ToArray();
            if (requirements.Length == 0) continue;

            var first = requirements[0];
            var selected = validation.Candidates.Any(candidate => candidate.ModId == id);
            var version = validation.FinalInventory.FirstOrDefault(mod => mod.Id == id)?.Version;
            var status = first.Kind switch
            {
                UpdatePlanIssueKind.Duplicate => "Multiple copies installed",
                UpdatePlanIssueKind.Disabled => "Disabled",
                UpdatePlanIssueKind.RemovedDependency => "Selected for removal",
                UpdatePlanIssueKind.Pinned => "Pinned and unavailable",
                UpdatePlanIssueKind.UnavailableDependency => inventory.Local ? "Not active in this profile" : "Not running on the server",
                UpdatePlanIssueKind.MissingDependency => "Missing",
                _ when id == "game" => $"Running {inventory.Game}",
                _ => selected ? $"Selected {version}" : $"Installed {version}"
            };
            if (lookup.Length == 0 && id is not ("game" or "creative" or "survival" or UpdaterService.ModId or UpdaterService.LegacyModId)
                && first.Kind is UpdatePlanIssueKind.MissingDependency or UpdatePlanIssueKind.IncompatibleDependency
                && !inventory.Pins.Contains(id)) lookup = id;

            // Only combine the display. Verification still checks each owner's actual requirement.
            var versions = requirements.Select(issue => issue.Requirement!).Where(value => value is not ("" or "*"))
                .Distinct().ToArray();
            var minimum = "";
            if (versions.Length > 0 && versions.All(value => SemVer.TryParse(value, out _)))
            {
                var highest = versions.Aggregate((left, right) => UpdaterService.Satisfies(left, right) ? left : right);
                minimum = $"  ·  Needs {highest} or newer";
            }
            var name = id == "game" ? "Vintage Story" : id;
            var lines = requirements.GroupBy(issue => issue.Requirement).Select(owners =>
            {
                var suffix = versions.Length == 1 && minimum.Length > 0 || owners.Key is "" or "*" ? "" : $" ({owners.Key}+)";
                return $"Required by {string.Join(", ", owners.Select(issue => issue.ModId).Distinct())}{suffix}";
            });
            details.Add($"{name}  ·  {status}{minimum}\n{string.Join('\n', lines)}");
        }

        return new()
        {
            Heading = heading,
            Context = context + missing,
            Summary = summary,
            DetailsLabel = count == 0 ? "" : "Unmet requirements",
            Details = string.Join("\n\n", details),
            ConflictCount = count,
            LookupId = lookup
        };
    }
}
