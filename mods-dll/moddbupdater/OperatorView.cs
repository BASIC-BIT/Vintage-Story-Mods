namespace ModDbUpdater;

// Keep decisions about what is known separate from presentation and from server authorization.
internal static class OperatorView
{
    internal const int PlanLimit = 12;
    internal static bool HasUpdate(InstalledModEntry row) => row.Status == "Update available" && !row.Stale;
    internal static bool NeedsAttention(InstalledModEntry row) =>
        row.Stale || row.Status is "Blocked" or "Duplicate" or "Check failed";
    internal static bool Unchecked(InstalledModEntry row) => row.Status is "" or "Unchecked";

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
        if (items.Any(Unchecked)) return "Check all to look for updates.";
        if (items.Any(NeedsAttention)) return "No confirmed updates. Show all mods to review failed or blocked checks.";
        return items.Any(row => row.Status == "Pinned")
            ? "No updates found for unpinned mods." : "Your checked mods are up to date.";
    }

    internal static string UpdateFilter(InstalledModEntry[] items)
    {
        var count = items.Count(HasUpdate);
        return count == 0 && items.Any(row => Unchecked(row) || NeedsAttention(row))
            ? "Updates only" : $"Updates ({count})";
    }

    internal static string TrialHint(string phase, string[] actions) => phase switch
    {
        nameof(TrialPhase.Verified) => "The next restart still uses the current files.",
        nameof(TrialPhase.Armed) when actions.Contains("cancel") => "Restart from your host, then rejoin.",
        nameof(TrialPhase.Armed) when actions.Contains("accept") => "Check that the mods work before keeping these changes.",
        nameof(TrialPhase.RollbackAwaitingRestart) when actions.Length == 0 => "Restart from your host to finish rollback.",
        nameof(TrialPhase.Accepted) when actions.Contains("rollback") => "You can roll back until you verify another download.",
        _ when Finished(phase) => "No pending changes.",
        _ when phase.Length == 0 => "",
        _ => "Check the server files and startup logs."
    };

    internal static string RowStatus(InstalledModEntry item)
    {
        if (item.Stale) return "Check failed · old result";
        if (HasUpdate(item)) return $"Update to {item.AvailableVersion}";
        if (Unchecked(item)) return item.Version.Length > 0 ? $"Installed {item.Version}" : "Not checked";
        return item.Status == "Current" ? "Up to date" : item.Status;
    }

    internal static string ReviewLabel(InstalledModEntry item) =>
        HasUpdate(item) && item.AvailableReleaseId > 0 ? $"Review {item.AvailableVersion}"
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

    internal static string FailureMessage(string action, string reason) => ChangesFiles(action)
        ? $"{reason}\nRefresh update status before you retry." : reason;

    internal static string RestoreNotice(bool isPlan, bool beforeRestart)
    {
        var change = isPlan
            ? "The entire Mods folder will move aside now, including later additions and edits. The previous folder will take its place."
            : "The previous files will be put back in place now.";
        return change + (beforeRestart ? " No restart is needed."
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
        && query.AllGameVersions == applied.AllGameVersions && query.TagId == applied.TagId;
}
