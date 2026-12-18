namespace BasicModManager;

internal sealed partial class UpdaterService
{
    private static bool Closed(Trial trial) =>
        trial.Phase is TrialPhase.Accepted or TrialPhase.Cancelled or TrialPhase.Restored or TrialPhase.RecoveryClosed;

    private static bool UseSet(string directory, ModSetTrial? set, Trial? single)
    {
        if (set is null) return false;
        if (single is null) return true;
        if (!ModSetJournal.IsTerminal(set)) return true;
        if (!Closed(single)) return false;
        // A pending trial always owns the operation, even over an older accepted plan.
        // When both are history, mutations still need the selected record's exact ID.
        return File.GetLastWriteTimeUtc(Path.Combine(directory, "pending-set.json"))
            >= File.GetLastWriteTimeUtc(Path.Combine(directory, "pending.json"));
    }

    private async Task<UpdaterResult> BuildSet(Inventory inventory, ModSetJournal journal, ChangeTarget[] targets,
        Func<Task<bool>> mayMutate, CancellationToken cancel)
    {
        var id = Guid.NewGuid();
        var work = journal.TrialDirectory(id);
        var members = new List<ModSetMember>();
        var candidates = new List<VerifiedCandidate>();
        var removed = new List<string>();
        var root = Path.Combine(inventory.DataPath, "Mods");
        if (!inventory.Roots.Contains(root, Paths.Comparer) || !Directory.Exists(root))
            return new("The active profile must load mods from its data Mods folder.");
        CheckPlanDiskInventory(inventory);
        if (!await mayMutate()) return new(inventory.Denied);
        Paths.RequireUnlinked(work);
        Directory.CreateDirectory(work);
        var stateDirectory = Path.GetDirectoryName(work)!;
        Paths.SyncDirectory(Path.GetDirectoryName(stateDirectory)!);
        Paths.SyncDirectory(stateDirectory);
        var staged = new List<string>();
        try
        {
            foreach (var target in targets)
            {
                var removal = target.Kind == "remove";
                CheckPermittedMod(inventory, target.ModId, removal);
                var original = inventory.Find(target.ModId);
                if (original is not null && !Paths.Comparer.Equals(Path.GetDirectoryName(original.Path), root))
                    return new($"{original.Name} is outside the data Mods folder. Select mods from that folder only.");
                if (removal)
                {
                    // Nothing to download. Record the exact ZIP that will move to backup.
                    if (original is null || target.Version.Length > 0 && target.Version != original.Version)
                        return new($"{target.ModId} is not installed here or changed since review. Refresh Installed and select it again.");
                    removed.Add(target.ModId);
                    members.Add(new ModSetMember(target.ModId, original.Version, original.Path,
                        Archive.Hash(original.Path), null, null, null, 0));
                    continue;
                }
                var release = await ResolveTarget(inventory, target, original?.Version, cancel);
                var url = await modDb.Resolve(target.ModId, release, cancel);
                var path = journal.Staged(id, target.ModId);
                staged.Add(path);
                if (!await mayMutate()) return new(inventory.Denied);
                await modDb.Download(url, path, cancel);
                var package = Archive.Verify(path);
                var hash = Archive.Hash(path);
                candidates.Add(new VerifiedCandidate(target.ModId, release.Version, release.Id, hash, package));
                members.Add(new ModSetMember(target.ModId, original?.Version, original?.Path,
                    original is null ? null : Archive.Hash(original.Path), release.Version,
                    ModSetJournal.CandidatePath(root, id, target.ModId), hash, release.Id, release.FileId));
            }

            var plan = UpdatePlanner.Validate(inventory, candidates, removed);
            if (!plan.Accepted) return Compatibility.Blocked(inventory, plan);

            if (!await mayMutate()) return new(inventory.Denied);
            CheckPlanDiskInventory(inventory);
            Paths.SyncDirectory(work);
            return SetStatus(inventory, journal, journal.Begin(id, members, root, boot));
        }
        finally
        {
            // A failed sync can still leave a published journal. Its downloads must survive.
            if (Directory.Exists(work) && journal.Read()?.Id != id)
            {
                foreach (var path in staged) File.Delete(path);
                if (!Directory.EnumerateFileSystemEntries(work).Any()) Directory.Delete(work);
            }
        }
    }

    private static void CheckPlanDiskInventory(Inventory inventory)
    {
        // One metadata pass covers every selection. Never re-open the whole catalog per ZIP.
        var builtIns = inventory.Mods.Where(mod => mod.Id is "game" or "creative" or "survival")
            .Select(mod => mod.Path).ToHashSet(Paths.Comparer);
        var tracked = inventory.Mods.Where(mod => mod.Id is not ("game" or "creative" or "survival"))
            .Where(mod => mod.Path.Length > 0).ToLookup(mod => mod.Path, Paths.Comparer);
        var seen = new HashSet<string>(Paths.Comparer);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in inventory.Roots.Where(Directory.Exists))
        {
            Paths.RequireUnlinked(root);
            foreach (var entry in Directory.EnumerateFileSystemEntries(root))
            {
                var extension = Path.GetExtension(entry).ToLowerInvariant();
                if (extension != ".zip")
                {
                    if (tracked.Contains(entry) || (extension is ".dll" or ".cs" && !builtIns.Contains(entry))
                        || Directory.Exists(entry) && (File.Exists(Path.Combine(entry, "modinfo.json"))
                            || Directory.EnumerateFiles(entry).Any(file => Path.GetExtension(file).ToLowerInvariant() is ".dll" or ".cs")))
                        throw new InvalidOperationException($"Each mod needs a verifiable ZIP. Check {entry}.");
                    continue;
                }
                Paths.RequireUnlinked(entry);
                var package = ReadArchiveMetadata(entry);
                if (!seenIds.Add(package.Id))
                    throw new InvalidOperationException($"More than one ZIP provides {package.Id}. Review {entry}.");
                var original = tracked[entry].SingleOrDefault()
                    ?? throw new InvalidOperationException($"The ZIP does not match the running inventory. Review {entry} or restart the {inventory.Machine}.");
                if (package.Id != original.Id || package.Version != original.Version || package.Side != original.Side
                    || !package.Dependencies.OrderBy(item => item.Key, StringComparer.Ordinal)
                        .SequenceEqual(original.Dependencies.OrderBy(item => item.Key, StringComparer.Ordinal))
                    || !seen.Add(entry))
                    throw new InvalidOperationException($"The running dependency metadata differs from {entry}. Restart the {inventory.Machine} to read the current files.");
            }
        }
        if (tracked.Any(entry => !seen.Contains(entry.Key)))
            throw new InvalidOperationException("An enabled mod source is missing or outside the verified ZIP inventory.");
    }

    private async Task<Release> ResolveTarget(Inventory inventory, ChangeTarget target, string? original,
        CancellationToken cancel)
    {
        var releases = await modDb.Releases(target.ModId, original, inventory.Game, cancel, inventory.Target);
        var eligible = target.Kind switch
        {
            "downgrade" when original is not null => releases.Downgrades,
            "update" when original is not null => releases.Exact,
            "install" when original is null => releases.Exact,
            "" => releases.Exact,
            _ => []
        };
        return eligible.SingleOrDefault(release => release.Id == target.ReleaseId
            && (string.IsNullOrEmpty(target.Version) || target.Version == release.Version))
            ?? throw new InvalidOperationException($"Release {target.ReleaseId} for {target.ModId} is no longer eligible for this action.");
    }

    private async Task<UpdaterResult> ExecuteSet(Inventory inventory, ModSetJournal journal, ModSetTrial trial,
        string action, Guid requested, Func<Task<bool>> mayMutate, CancellationToken cancel)
    {
        if (!journal.HasExpectedRoots(trial))
            return new("The mod search paths have changed. Review the recorded paths.",
                TrialId: trial.Id, RecoveryInstructions: SetRecovery(journal, trial, inventory.Local), TrialState: "Unknown", IsPlan: true);
        if (action == "status") return SetStatus(inventory, journal, trial);
        if (action == "observe")
        {
            if (!Paths.CanMove) return SetStatus(inventory, journal, trial);
            trial = journal.Reconcile(trial, boot);
            if (trial.Boot != boot && (trial.Phase is TrialPhase.Armed or TrialPhase.Accepted)
                && SetOriginalLoaded(inventory, trial) && journal.OriginalRestored(trial))
                trial = journal.Transition(trial, TrialPhase.RollingBack, boot);
            if (trial.Boot != boot && trial.Phase == TrialPhase.RollbackAwaitingRestart
                && SetOriginalLoaded(inventory, trial))
                trial = journal.Transition(trial, TrialPhase.Restored, boot);
            return SetStatus(inventory, journal, trial);
        }
        if (requested != trial.Id) return new("The pending changes were updated. Refresh update status.");

        if (trial.Phase == TrialPhase.Verified && (action is "arm" or "recheck"))
        {
            CheckPlanDiskInventory(inventory);
            journal.RequireReady(trial);
            var verified = new List<VerifiedCandidate>();
            var removed = new List<string>();
            foreach (var item in trial.Members)
            {
                CheckPermittedMod(inventory, item.ModId, item.Removal);
                var original = inventory.Find(item.ModId);
                if (!Paths.Comparer.Equals(original?.Path, item.OriginalPath) || original?.Version != item.OriginalVersion)
                    return new($"{item.ModId} changed since review. Discard the download and verify your changes again.");
                if (item.Removal)
                {
                    removed.Add(item.ModId);
                    continue;
                }
                var choices = await modDb.Releases(item.ModId, item.OriginalVersion, inventory.Game, cancel, inventory.Target);
                var approved = choices.Exact.Concat(choices.Downgrades).SingleOrDefault(release => release.Id == item.ReleaseId);
                if (approved is null || approved.Version != item.CandidateVersion
                    || item.FileId > 0 && approved.FileId != item.FileId)
                    return new($"{item.ModId} no longer offers the exact approved release.");
                await modDb.Resolve(item.ModId, approved, cancel);
                var path = journal.Staged(trial.Id, item.ModId);
                TrialJournal.Expect(path, item.CandidateHash!);
                verified.Add(new VerifiedCandidate(item.ModId, item.CandidateVersion!, item.ReleaseId,
                    item.CandidateHash!, Archive.Verify(path)));
            }
            var plan = UpdatePlanner.Validate(inventory, verified, removed);
            if (!plan.Accepted) return Compatibility.Blocked(inventory, plan);
            if (action == "recheck") return SetStatus(inventory, journal, trial);
        }

        if (!Paths.CanMove && action != "discard") return new("Moving verified ZIPs requires Windows or Linux.");
        if (!await mayMutate()) return new(inventory.Denied);
        var next = action switch
        {
            "arm" when trial.Phase == TrialPhase.Verified => TrialPhase.Arming,
            "discard" when trial.Phase == TrialPhase.Verified => TrialPhase.Cancelled,
            "cancel" when trial.Phase == TrialPhase.Armed && trial.Boot == boot => TrialPhase.Cancelling,
            "accept" when trial.Phase == TrialPhase.Armed && trial.Boot != boot && SetCandidateLoaded(inventory, trial) => TrialPhase.Accepted,
            "rollback" when trial.Phase is TrialPhase.Armed or TrialPhase.Accepted => TrialPhase.RollingBack,
            "close-recovery" when trial.Phase == TrialPhase.RollbackAwaitingRestart && trial.Boot != boot
                && inventory.Ready => TrialPhase.RecoveryClosed,
            _ => (TrialPhase?)null
        };
        if (next == TrialPhase.Arming) CheckPlanDiskInventory(inventory);
        if (next is not null) trial = journal.Transition(trial, next.Value, boot);
        else if (action == "resume" && trial.Phase is TrialPhase.Arming or TrialPhase.Accepting or TrialPhase.Cancelling or TrialPhase.RollingBack)
            trial = journal.Reconcile(trial, boot);
        else return new("That action is no longer available. Refresh update status.");
        return SetStatus(inventory, journal, trial);
    }

    private static bool SetCandidateLoaded(Inventory inventory, ModSetTrial trial) => trial.Members.All(item => item.Removal
        ? inventory.Ready && inventory.Mods.All(mod => mod.Id != item.ModId)
        : Matches(inventory, item.ModId, item.CandidateVersion!, item.CandidatePath!));

    // A disabled original never loads. Back in place and still disabled, it is as it was.
    private static bool SetOriginalLoaded(Inventory inventory, ModSetTrial trial) => inventory.Ready && trial.Members.All(item =>
        item.OriginalPath is null ? inventory.Mods.All(mod => mod.Id != item.ModId)
            : Matches(inventory, item.ModId, item.OriginalVersion!, item.OriginalPath)
            || DisabledList.Disables(inventory.Disabled, item.ModId, item.OriginalVersion!) && inventory.Mods.Any(mod =>
                mod.Id == item.ModId && mod.Version == item.OriginalVersion && !mod.Loaded && Paths.Comparer.Equals(mod.Path, item.OriginalPath)));

    private UpdaterResult SetStatus(Inventory inventory, ModSetJournal journal, ModSetTrial trial)
    {
        var (heading, summary, actions) = trial.Phase switch
        {
            TrialPhase.Verified => (trial.Members.Any(m => m.Removal) ? "Changes verified" : trial.Members.Length == 1 ? "Download verified" : "Downloads verified", "ZIP and dependency checks passed. The active Mods folder is unchanged.", new[] { "arm", "recheck", "discard" }),
            TrialPhase.Armed when trial.Boot == boot => ("Ready for next restart", inventory.Local ? "Restart Vintage Story and enter a world to apply the selected changes." : "The selected changes are in place. Restart the server to apply them.", ["cancel"]),
            TrialPhase.Armed when SetCandidateLoaded(inventory, trial) => ("Changes loaded", "The world started with every selected change.", ["accept", "rollback"]),
            TrialPhase.Armed => ("Couldn’t confirm all changes", "Check the startup log to see which versions loaded.", ["rollback"]),
            TrialPhase.Accepted when inventory.Ready && !SetCandidateLoaded(inventory, trial) =>
                ("Changes kept", $"The {inventory.Machine} couldn’t confirm every kept ZIP is running now. Check Installed and the startup log.", ["rollback"]),
            TrialPhase.Accepted => ("Changes kept", "You can roll back these changes until you verify another change.", ["rollback"]),
            TrialPhase.RollbackAwaitingRestart when trial.Boot != boot && inventory.Ready =>
                ("Original startup unconfirmed", "Check what loaded and confirm recovery before closing it.", ["close-recovery"]),
            TrialPhase.RollbackAwaitingRestart => ("Restart to finish rollback", "The previous ZIPs are back in place. Startup is still unconfirmed.", []),
            TrialPhase.Restored => ("Original mod set restored", "The previous versions loaded after startup.", []),
            TrialPhase.Cancelled => ("Changes cancelled", "The current mods remain in place. No restart is needed.", []),
            TrialPhase.RecoveryClosed => ("Recovery closed", "The original files are in place. Check startup logs.", []),
            _ => ("Recovery action needed", "A file move was interrupted. Resume recovery to check the files and finish the move.", ["resume"])
        };
        if (!Paths.CanMove && trial.Phase == TrialPhase.Verified)
        {
            summary = "The ZIPs are verified outside Mods. Loading them requires Windows or Linux.";
            actions = ["recheck", "discard"];
        }
        if (trial.Phase == TrialPhase.Verified && trial.Members.Any(m => m.Downgrade))
            summary += " Loading an older version moves the newer ZIP to backup before restart.";
        if (trial.Phase == TrialPhase.Verified && trial.Members.Any(m => m.Removal))
            summary += " Loading moves each removed ZIP to backup before restart.";
        if (trial.Phase == TrialPhase.Armed && trial.Boot != boot && !trial.Imported && trial.SchemaVersion != 1
            && trial.Members.Any(m => m.OriginalPath is not null && !m.Downgrade && !m.Removal))
            summary += " Duplicate ID warnings are expected until you keep the updates.";
        var count = trial.Members.Length == 1 ? "1 change" : $"{trial.Members.Length} changes";
        var restoring = trial.Phase is TrialPhase.RollingBack or TrialPhase.Cancelling or TrialPhase.RollbackAwaitingRestart
            or TrialPhase.Restored or TrialPhase.RecoveryClosed;
        var restores = trial.Members.Select(item => (item.ModId, item.CandidateVersion, item.OriginalVersion)).ToArray();
        var reenabled = trial.Phase is TrialPhase.Restored or TrialPhase.RecoveryClosed ? ""
            : OperatorView.RestoredWhileDisabled(inventory.Disabled, restores, restoring: true);
        var rollbackChanges = string.Join('\n', trial.Members.Select(item =>
            $"{item.ModId} · {item.CandidateVersion ?? "Removed"} → {item.OriginalVersion ?? "Not installed"}"))
            + (reenabled.Length == 0 ? "" : $"\n\n{reenabled}");
        if (!restoring && (actions.Contains("rollback") || actions.Contains("cancel"))
            && OperatorView.RestoredWhileDisabled(inventory.Disabled, restores, restoring: false) is { Length: > 0 } warning)
            summary += $" {warning}";
        var changes = restoring ? rollbackChanges : string.Join('\n', trial.Members.Select(item => item.Removal
            ? $"{item.ModId} · {item.OriginalVersion} → Removed"
            : $"{item.ModId} · {item.OriginalVersion ?? "Not installed"} → {item.CandidateVersion} · ModDB {item.ReleaseId}"));
        var recovery = trial.Phase is TrialPhase.Restored or TrialPhase.RecoveryClosed or TrialPhase.Cancelled
            ? "" : SetRecovery(journal, trial, inventory.Local);
        if (trial.Phase == TrialPhase.Accepted && trial.Members.Any(item => item.OriginalPath is not null))
            changes += $"\n\nPrevious ZIPs\n{trial.Evidence.ReplacementRoot ?? journal.TrialDirectory(trial.Id)}";
        var presentation = new UpdatePresentation
        {
            Heading = heading,
            Summary = summary,
            Context = count,
            DetailsLabel = restoring ? "Rollback changes" : trial.Phase == TrialPhase.Cancelled ? "Cancelled versions"
                : trial.Members.Any(m => m.Removal) ? "Selected changes" : "Selected releases",
            Details = changes,
            RollbackChanges = rollbackChanges
        };
        return new($"{heading}\n{summary}\n{changes}" + (recovery.Length == 0 ? "" : $"\n\n{recovery}"), actions, TrialId: trial.Id,
            Presentation: presentation, TrialSummary: ModSetJournal.IsTerminal(trial) ? "" : $"{heading}  ·  {count}",
            RecoveryInstructions: recovery, TrialState: trial.Phase.ToString(), IsPlan: true);
    }

    private static string SetRecovery(ModSetJournal journal, ModSetTrial trial, bool local)
    {
        var oldLayout = trial.SchemaVersion == 1 && trial.Phase != TrialPhase.Verified;
        var steps = new System.Text.StringBuilder(local ? "1. Exit Vintage Story completely." : "1. Stop the server and pause automatic restarts.")
            .Append(" Keep a backup of the world, configs and mod data.")
            .Append("\n\n2. Check each selected ZIP against the paths and SHA-256 hashes in\n").Append(journal.JournalPath)
            .Append("\n\nNever overwrite a file. If a ZIP is at both locations or its hash differs, do not restart.")
            .Append("\n\n3. Restore any archived originals first, including removed mods. Then move each new ZIP out of Mods. Skip moves already completed.");
        foreach (var item in trial.Members)
        {
            steps.Append("\n\n").Append(item.ModId);
            if (item.OriginalPath is not null)
            {
                var source = oldLayout && trial.Evidence.ReplacementRoot is { } previous
                    ? Path.Combine(previous, Path.GetFileName(item.OriginalPath)) : journal.Archived(trial.Id, item.ModId);
                steps.Append(item.Removal ? "\nRemoved mod. Restore if missing\n" : "\nRestore if missing\n")
                    .Append(source).Append("\n→ ").Append(item.OriginalPath);
            }
            if (item.Removal) continue;
            var destination = oldLayout
                ? journal.Withdrawn(trial with { Imported = true }, item.ModId) : journal.Withdrawn(trial, item.ModId);
            steps.Append("\nWithdraw if present\n").Append(item.CandidatePath).Append("\n→ ").Append(destination);
        }
        return steps.Append("\n\n4. Restore your backup if saved data changed. Restart and check the log.").ToString();
    }
}
