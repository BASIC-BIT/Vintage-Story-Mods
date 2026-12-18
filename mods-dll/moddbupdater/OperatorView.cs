namespace ModDbUpdater;

// Keep decisions about what is known separate from presentation and from server authorization.
internal static class OperatorView
{
    internal const int PlanLimit = 64;
    internal static bool HasUpdate(InstalledModEntry row) =>
        row.Status == "Update available" && !row.Stale && !row.DetailsPending
        && row.AvailableReleaseId > 0 && !string.IsNullOrWhiteSpace(row.AvailableVersion);
    internal static bool NeedsAttention(InstalledModEntry row) =>
        row.Stale || row.Status is "Blocked" or "Duplicate" or "Check failed";
    internal static bool Unchecked(InstalledModEntry row) => row.Status is "" or "Unchecked";

    // Only the server's checked release is eligible. Never replace an explicit selection.
    internal static ChangeTarget[] SuggestedUpdates(InstalledModEntry[] rows, IReadOnlyDictionary<string, ChangeTarget> chosen) =>
        rows.Where(item => HasUpdate(item) && !chosen.ContainsKey(item.Id))
            .DistinctBy(item => item.Id)
            .Select(item => new ChangeTarget
            {
                ModId = item.Id,
                ReleaseId = item.AvailableReleaseId,
                Version = item.AvailableVersion,
                Label = $"{Name(item)} {item.Version} → {item.AvailableVersion}",
                Kind = "update"
            }).ToArray();

    internal static string Name(InstalledModEntry row) => row.Name.Length > 0 ? row.Name : row.Label;

    internal static InstalledModEntry[] Filter(InstalledModEntry[] items, string search, bool updatesOnly)
    {
        var term = search.Trim();
        return items.Where(item => (!updatesOnly || HasUpdate(item))
            && (term.Length == 0 || Name(item).Contains(term, StringComparison.OrdinalIgnoreCase)
                || item.Id.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    internal static string Summary(InstalledModEntry[] items)
    {
        var updates = items.Count(HasUpdate);
        var attention = items.Count(NeedsAttention);
        var remaining = items.Count(Unchecked);
        var pinned = items.Count(row => row.Status == "Pinned");
        var parts = new List<string> { $"{items.Length} installed" };
        if (remaining == items.Length) return parts[0];
        if (updates > 0) parts.Add(updates == 1 ? "1 update" : $"{updates} updates");
        if (attention > 0) parts.Add($"{attention} to review");
        if (pinned > 0) parts.Add($"{pinned} pinned");
        if (remaining > 0) parts.Add($"{remaining} unchecked");
        if (parts.Count == 1 && items.All(item => item.Status == "Current")) parts.Add("All up to date");
        return string.Join("  ·  ", parts);
    }

    internal static string EmptyUpdates(InstalledModEntry[] items)
    {
        if (items.Any(item => item.DetailsPending)) return "Looking for updates on ModDB…";
        if (items.Any(Unchecked)) return "Some mods haven’t been checked yet.";
        if (items.Any(NeedsAttention)) return "Some checks failed or were blocked.";
        return items.Any(row => row.Status == "Pinned")
            ? "Unpinned mods have no confirmed updates." : "Your checked mods are up to date.";
    }

    internal static string UpdatesTab(InstalledModEntry[] items, bool withCount)
    {
        var count = items.Count(HasUpdate);
        return withCount && count > 0 ? $"Updates ({count})" : "Updates";
    }

    internal static bool RestartRequired(string phase, string[] actions) =>
        phase == nameof(TrialPhase.Armed) && actions.Contains("cancel")
        || phase == nameof(TrialPhase.RollbackAwaitingRestart) && actions.Length == 0;

    internal static string RowStatus(InstalledModEntry item)
    {
        if (item.DetailsPending) return "Loading from ModDB…";
        if (item.Stale) return "ModDB unavailable · saved result";
        if (HasUpdate(item)) return $"Update to {item.AvailableVersion}";
        if (Unchecked(item)) return item.Version.Length > 0 ? $"Installed {item.Version}" : "Not checked";
        return item.Status == "Current" ? "Up to date" : item.Status;
    }

    internal static string InstalledStatus(InstalledModEntry item)
    {
        var version = item.Version.Length == 0 ? "Installed" : item.Version;
        if (item.DetailsPending) return version;
        if (item.Stale || item.Status == "Check failed") return version + "  ·  ModDB error";
        if (HasUpdate(item)) return version + "  ·  Update " + item.AvailableVersion;
        if (item.Status == "Pinned") return version + "  ·  Pinned";
        return version;
    }

    internal static string Notes(InstalledModEntry item)
    {
        if (item.InstalledNotes.Length > 0) return item.InstalledNotes;
        if (item.DetailsPending) return "Loading release notes from ModDB…";
        if (item.Stale || item.Status == "Check failed") return "Couldn’t load release notes from ModDB.";
        if (item.CheckedAt.Length == 0 && item.CheckDetail.Length > 0) return item.CheckDetail;
        return item.InstalledReleaseId == 0 ? "No unique ModDB release matches this installed version."
            : "The author didn’t publish a changelog for this release.";
    }

    internal static string ReviewLabel(InstalledModEntry item) =>
        HasUpdate(item) ? $"Review {item.AvailableVersion}"
        : item.Stale || item.Status == "Check failed" ? "Retry check" : "Check this mod";

    internal static string SelectedVersion(ChangeTarget target) =>
        target.Version.Length > 0 ? $"Selected {target.Version}" : "Selected";

    internal static string SelectionCount(int count) => count == 1 ? "1 mod selected" : $"{count} mods selected";

    internal static bool Compatible(ModVersionEntry release) =>
        release.Status is "Compatible update" or "Compatible install" or "Compatible downgrade";

    internal static bool Finished(string state) =>
        state is nameof(TrialPhase.Restored) or nameof(TrialPhase.RecoveryClosed) or nameof(TrialPhase.Cancelled);

    internal static bool NeedsTrial(string state, string summary) =>
        !Finished(state) && state != nameof(TrialPhase.Accepted) && (state.Length > 0 || summary.Length > 0);

    internal static bool ChangesFiles(string action) =>
        action is "download" or "install" or "plan" or "arm" or "discard" or "cancel" or "accept"
            or "rollback" or "resume" or "close-recovery";

    // My Mods caches its inventory. Keeping an upgrade archives a ZIP, and a list change alters every row state.
    internal static bool RefreshesInventory(string action) =>
        action is "accept" or "resume" or "close-recovery" or "disable" or "enable";

    internal static string FailureMessage(string action, string reason) => ChangesFiles(action)
        ? $"{reason}\nRefresh update status before you retry." : reason;

    internal static string RestoreNotice(bool isPlan, bool beforeRestart, bool local = false)
    {
        var change = isPlan
            ? "Only the listed ZIPs will change. Other files will stay in place."
            : "The previous files will be put back in place now.";
        return change + (beforeRestart ? " No restart is needed."
            : local ? " Restart Vintage Story and enter a world. Restore a world backup separately if saved data changed."
            : " Restart through your host to finish. Restore a world backup separately if the mods changed saved data.");
    }

    internal static string TrialSelection(UpdateResponse trial, string action)
    {
        var presentation = trial.Presentation;
        if (action is "rollback" or "cancel" && presentation?.RollbackChanges is { Length: > 0 } changes) return changes;
        return (trial.IsPlan ? presentation?.Details : presentation?.Context) ?? "";
    }

    internal static string Side(string side) => side.ToLowerInvariant() switch
    {
        "server" => "Server only",
        "client" => "Client only",
        "both" or "universal" => "Server + client",
        _ => side
    };

    internal static bool SameQuery(UpdateRequest query, UpdateRequest? applied) =>
        applied is not null && query.SearchText == applied.SearchText && query.Sort == applied.Sort
        && query.AllGameVersions == applied.AllGameVersions && query.TagId == applied.TagId
        && query.Side == applied.Side && query.Category == applied.Category && query.Contributor == applied.Contributor
        && query.Ascending == applied.Ascending && query.TagIds.SequenceEqual(applied.TagIds)
        && query.GameVersions.SequenceEqual(applied.GameVersions);
}
