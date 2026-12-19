namespace BasicModManager;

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

    // A row that won't load as it is now, or will change at the next load, says so in the list itself.
    internal static bool Switched(InstalledModEntry item) => item.State is not ("" or "Enabled");

    internal static string InstalledStatus(InstalledModEntry item)
    {
        var version = item.Version.Length == 0 ? "Installed" : item.Version;
        if (Switched(item)) return version + "  ·  " + item.State;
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
        target.Kind == "remove" ? "Selected for removal" : target.Version.Length > 0 ? $"Selected {target.Version}" : "Selected";

    // Row actions the server allows for this row. The server checks each one again before acting.
    internal static string[] RowActions(InstalledModEntry row) =>
        new[] { (row.CanDisable, "disable"), (row.CanEnable, "enable"), (row.CanRemove, "remove") }
            .Where(action => action.Item1).Select(action => action.Item2).ToArray();

    // Disable and Enable together mean the list names only another version: the installed ZIP loads, and Enable just clears that entry.
    internal static bool StaleEntry(InstalledModEntry row) => row is { CanDisable: true, CanEnable: true };

    internal static string EnableLabel(InstalledModEntry row) => StaleEntry(row) ? "Unblock" : "Enable";

    internal static ChangeTarget Removal(InstalledModEntry row) => new()
    {
        ModId = row.Id,
        Kind = "remove",
        Version = row.Version,
        Label = $"Remove {Name(row)} {row.Version}".TrimEnd()
    };

    // One pick per mod. A removal and a version replace each other. Returns the pick it replaced.
    internal static ChangeTarget? Pick(IDictionary<string, ChangeTarget> chosen, ChangeTarget pick)
    {
        chosen.TryGetValue(pick.ModId, out var prior);
        chosen[pick.ModId] = pick;
        return prior;
    }

    internal static string Picked(ChangeTarget pick) =>
        pick.Kind == "remove" ? $"Added to Changes: {pick.Label}" : $"Selected {pick.Label}";

    internal static string ChangeStatus(ChangeTarget pick) => pick.Kind == "remove" ? "Removal  ·  ZIP moves to backup"
        : $"{char.ToUpperInvariant(pick.Kind.FirstOrDefault())}{(pick.Kind.Length > 1 ? pick.Kind[1..] : "")}  ·  ModDB {pick.ReleaseId}";

    // A selection of removals only downloads nothing.
    internal static bool Downloads(IEnumerable<ChangeTarget> picks) => picks.Any(pick => pick.Kind != "remove");

    internal static string PlanAction(IEnumerable<ChangeTarget> picks) => Downloads(picks) ? "Download and verify" : "Verify changes";

    // Status lists a removal as "modid · 1.0.0 → Removed".
    internal static bool HasRemoval(string selection) =>
        selection.Split('\n').Any(line => line.TrimEnd().EndsWith("→ Removed", StringComparison.Ordinal));

    internal static (string Title, string Body, string Confirm) SwitchPrompt(InstalledModEntry row, bool enable, bool local)
    {
        var name = Name(row);
        if (enable && StaleEntry(row))
            return ($"Unblock {name}?", $"{name} {row.Version} isn’t disabled, but the disabled list still has an entry for another version of it, which blocks updates. "
                + "Unblocking removes that entry. Which version loads doesn’t change.", "Unblock");
        // Reversing a change that hasn't loaded yet only restores what is running now.
        // "… on next restart" in Server Mods, "… on next world load" in My Mods.
        var reverts = row.State.StartsWith(enable ? "Disabled on next " : "Enabled on next ", StringComparison.Ordinal);
        var timing = reverts ? "This cancels the pending change, so no restart is needed."
            : local ? "The change takes effect on the next world load." : "The change takes effect on the next server restart.";
        var body = enable
            ? $"The game will load {name} again. {timing} If one of its dependencies is missing or disabled, nothing changes and the result names it."
            : $"The ZIP stays in Mods but the game won’t load it. {timing} If an enabled mod requires it, nothing changes and the result names those mods.";
        return (enable ? $"Enable {name}?" : $"Disable {name}?", body, enable ? "Enable" : "Disable");
    }

    // A switch reply replaces the rows, and Updates or a search can hide the switched mod. Its result then goes in the footer,
    // and focus moves to the row now selected, or to the empty list's action.
    internal static (string Footer, string Focus) AfterSwitch(string id, string[] visible, string text, bool detail) =>
        visible.Contains(id) ? ("", detail ? "installed-back" : "installed:" + id)
        : (text, visible.Length > 0 ? "installed:" + visible[0] : "empty-action");

    internal static bool Refused(UpdatePresentation result) => result.Heading.StartsWith("Can’t", StringComparison.Ordinal);

    // Disable and enable aren't journaled, so a lost reply leaves no record to check. Never retry one blindly.
    internal static string TimeoutMessage(string action) => action is "disable" or "enable"
        ? $"The server didn’t reply, so the {action} may or may not have been saved. Close and reopen Server Mods to see the mod’s current state before trying again."
        : "The server didn’t reply. Repeat the request.";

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

    // Server Mods answers metadata from its last inventory. A list or file change makes its rows wrong.
    internal static bool InvalidatesSnapshot(string action) => ChangesFiles(action) || RefreshesInventory(action);

    // Server actions whose answer depends on ZIPs the loader skipped, such as disabled ones: rows and checks list them,
    // a release review or a switch acts on them, and a removal is confirmed or refused by finding one. Browse and details
    // read only ModDB. Cancel, discard, rollback and close-recovery move recorded files and report phases that never
    // look for a skipped ZIP. Metadata scans only when no scanned inventory is cached.
    internal static bool ReadsInactive(string action) => action is "installed" or "metadata" or "checkall" or "check"
        or "versions" or "review" or "download" or "install" or "plan" or "status" or "arm" or "recheck" or "accept"
        or "resume" or "observe" or "disable" or "enable";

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

    // A version entry disables one ZIP. Restoring a different version of a mod disabled that way brings it back.
    // Withdrawn is null for a removal and Restored is null for an install. Neither can bring a disabled mod back.
    internal static string RestoredWhileDisabled(string[] disabled,
        IEnumerable<(string Id, string? Withdrawn, string? Restored)> changes, bool restoring) => string.Join(' ', changes
        .Where(change => change is { Withdrawn: not null, Restored: not null }
            && DisabledList.Disables(disabled, change.Id, change.Withdrawn) && !DisabledList.Disables(disabled, change.Id, change.Restored))
        .Select(change => $"{change.Id} is disabled as {change.Withdrawn}. "
            + (restoring ? $"The restored {change.Restored} will load." : $"Rolling back restores {change.Restored}, which will load.")
            + " Disable it again after the restart if you want it off."));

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
