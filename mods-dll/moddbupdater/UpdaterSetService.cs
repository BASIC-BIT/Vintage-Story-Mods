namespace ModDbUpdater;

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
        if (!OperatingSystem.IsLinux())
            return new("This server can review versions. Applying these changes requires a Linux host that can swap folders.");
        var id = Guid.NewGuid();
        var work = journal.TrialDirectory(id);
        var members = new List<ModSetMember>();
        var candidates = new List<VerifiedCandidate>();
        var root = Path.Combine(inventory.DataPath, "Mods");
        if (!inventory.Roots.Contains(root) || !Directory.Exists(root))
            return new("The server must load mods from the Mods folder in its data directory to make these changes.");
        CheckPlanDiskInventory(inventory);
        if (!await mayMutate()) return new("Server control permission is required.");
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
                var original = inventory.Find(target.ModId);
                if (original is null) CheckAbsent(inventory, target.ModId);
                else
                {
                    CheckOriginal(inventory, original);
                    if (Path.GetDirectoryName(original.Path) != root)
                        return new($"{original.Name} is outside the server’s data Mods folder. Select mods from that folder only.");
                }

                var release = await ResolveTarget(inventory, target, original?.Version, cancel);
                var url = await modDb.Resolve(target.ModId, release, cancel);
                var path = journal.Staged(id, target.ModId);
                staged.Add(path);
                if (!await mayMutate()) return new("Server control permission is required.");
                await modDb.Download(url, path, cancel);
                var package = Archive.Verify(path);
                var hash = Archive.Hash(path);
                candidates.Add(new VerifiedCandidate(target.ModId, release.Version, release.Id, hash, package));
                members.Add(new ModSetMember(target.ModId, original?.Version, original?.Path,
                    original is null ? null : Archive.Hash(original.Path), release.Version,
                    Path.Combine(root, $"moddb-set-{id:N}-{target.ModId}.zip"), hash, release.Id, release.FileId));
            }

            var plan = UpdatePlanner.Validate(inventory, candidates);
            if (!plan.Accepted)
            {
                var details = string.Join('\n', plan.Issues.Select(issue => issue.Message).Distinct());
                return new(details, Presentation: new UpdatePresentation
                {
                    Heading = "Couldn’t verify changes",
                    Summary = "Resolve the conflicts below and verify your changes again.",
                    DetailsLabel = "Conflicts",
                    Details = details
                });
            }

            if (!await mayMutate()) return new("Server control permission is required.");
            CheckPlanDiskInventory(inventory);
            foreach (var entry in members)
            {
                if (entry.OriginalPath is null) CheckAbsent(inventory, entry.ModId);
                else
                {
                    CheckOriginal(inventory, inventory.Find(entry.ModId)!);
                    TrialJournal.Expect(entry.OriginalPath, entry.OriginalHash!);
                }
                TrialJournal.ExpectAbsent(entry.CandidatePath);
            }
            Paths.SyncDirectory(work);
            return SetStatus(inventory, journal, journal.Begin(id, members, root, boot));
        }
        finally
        {
            // A replacement tree, including one left by an interrupted Begin, belongs to recovery.
            if (Directory.Exists(work) && !Directory.EnumerateDirectories(work).Any())
            {
                foreach (var path in staged) File.Delete(path);
                if (!Directory.EnumerateFileSystemEntries(work).Any()) Directory.Delete(work);
            }
        }
    }

    private static void CheckPlanDiskInventory(Inventory inventory)
    {
        var tracked = inventory.Mods.Where(mod => mod.Id is not ("game" or "creative" or "survival"))
            .Where(mod => mod.Path.Length > 0).ToLookup(mod => mod.Path, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in inventory.Roots.Where(Directory.Exists))
        {
            Paths.RequireUnlinked(root);
            foreach (var entry in Directory.EnumerateFileSystemEntries(root))
            {
                var extension = Path.GetExtension(entry).ToLowerInvariant();
                if (extension != ".zip")
                {
                    if (tracked.Contains(entry)
                        || Directory.Exists(entry) && (File.Exists(Path.Combine(entry, "modinfo.json"))
                            || Directory.EnumerateFiles(entry).Any(file => Path.GetExtension(file).ToLowerInvariant() is ".dll" or ".cs")))
                        throw new InvalidOperationException($"The server needs a verifiable ZIP for each mod. Check {entry}.");
                    continue;
                }
                Paths.RequireUnlinked(entry);
                var package = ReadArchiveMetadata(entry);
                var original = tracked[entry].SingleOrDefault()
                    ?? throw new InvalidOperationException($"The ZIP does not match the running inventory. Review {entry} or restart the server.");
                if (package.Id != original.Id || package.Version != original.Version || package.Side != original.Side
                    || !package.Dependencies.OrderBy(item => item.Key, StringComparer.Ordinal)
                        .SequenceEqual(original.Dependencies.OrderBy(item => item.Key, StringComparer.Ordinal))
                    || !seen.Add(entry))
                    throw new InvalidOperationException($"The running dependency metadata differs from {entry}. Restart the server to read the current files.");
            }
        }
        if (tracked.Any(entry => !seen.Contains(entry.Key)))
            throw new InvalidOperationException("An enabled mod source is missing or outside the verified ZIP inventory.");
    }

    private async Task<Release> ResolveTarget(Inventory inventory, ChangeTarget target, string? original,
        CancellationToken cancel)
    {
        var releases = await modDb.Releases(target.ModId, original, inventory.Game, cancel);
        var eligible = target.Kind switch
        {
            "downgrade" when original is not null => releases.Downgrades,
            "update" when original is not null => releases.Exact,
            "install" when original is null => releases.Exact,
            "" => releases.Exact,
            _ => []
        };
        return eligible.SingleOrDefault(release => release.Id == target.ReleaseId)
            ?? throw new InvalidOperationException($"Release {target.ReleaseId} for {target.ModId} is no longer eligible for this action.");
    }

    private async Task<UpdaterResult> ExecuteSet(Inventory inventory, ModSetJournal journal, ModSetTrial trial,
        string action, Guid requested, Func<Task<bool>> mayMutate, CancellationToken cancel)
    {
        if (!journal.HasExpectedRoots(trial))
            return new("The server’s mod search paths have changed. Review the recorded paths.",
                TrialId: trial.Id, RecoveryInstructions: SetRecovery(journal, trial), TrialState: "Unknown", IsPlan: true);
        if (action == "status") return SetStatus(inventory, journal, trial);
        if (action == "observe")
        {
            if (!OperatingSystem.IsLinux()) return SetStatus(inventory, journal, trial);
            trial = journal.Reconcile(trial, boot);
            if (trial.Boot != boot && (trial.Phase is TrialPhase.Armed or TrialPhase.Accepted)
                && SetOriginalLoaded(inventory, trial) && ModSetActivation.IsOriginalActive(trial.Evidence, inventory.Roots))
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
            if (journal.Inspect(trial) != ModSetState.Original)
                throw new IOException("The mod set changed. Review the recorded directories.");
            var verified = new List<VerifiedCandidate>();
            foreach (var item in trial.Members)
            {
                var original = inventory.Find(item.ModId);
                if (item.OriginalPath is null) CheckAbsent(inventory, item.ModId);
                else
                {
                    if (original?.Path != item.OriginalPath || original.Version != item.OriginalVersion)
                        return new($"{item.ModId} changed since review. Discard the download and verify your changes again.");
                    CheckOriginal(inventory, original);
                    TrialJournal.Expect(item.OriginalPath, item.OriginalHash!);
                }
                var choices = await modDb.Releases(item.ModId, item.OriginalVersion, inventory.Game, cancel);
                var approved = choices.Exact.Concat(choices.Downgrades).SingleOrDefault(release => release.Id == item.ReleaseId);
                if (approved is null || approved.Version != item.CandidateVersion
                    || item.FileId > 0 && approved.FileId != item.FileId)
                    return new($"{item.ModId} no longer offers the exact approved release.");
                await modDb.Resolve(item.ModId, approved, cancel);
                var path = journal.Staged(trial.Id, item.ModId);
                TrialJournal.Expect(path, item.CandidateHash);
                verified.Add(new VerifiedCandidate(item.ModId, item.CandidateVersion, item.ReleaseId,
                    item.CandidateHash, Archive.Verify(path)));
            }
            var plan = UpdatePlanner.Validate(inventory, verified);
            if (!plan.Accepted) return new(string.Join('\n', plan.Issues.Select(issue => issue.Message)));
            if (action == "recheck") return SetStatus(inventory, journal, trial);
        }

        if (!await mayMutate()) return new("Server control permission is required.");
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
        else if (action == "resume" && trial.Phase is TrialPhase.Arming or TrialPhase.Cancelling or TrialPhase.RollingBack)
            trial = journal.Reconcile(trial, boot);
        else return new("That action is no longer available. Refresh update status.");
        return SetStatus(inventory, journal, trial);
    }

    private static bool SetCandidateLoaded(Inventory inventory, ModSetTrial trial) => trial.Members.All(item =>
        Matches(inventory, item.ModId, item.CandidateVersion, item.CandidatePath));

    private static bool SetOriginalLoaded(Inventory inventory, ModSetTrial trial) => inventory.Ready && trial.Members.All(item =>
        item.OriginalPath is null ? inventory.Mods.All(mod => mod.Id != item.ModId)
            : Matches(inventory, item.ModId, item.OriginalVersion!, item.OriginalPath));

    private UpdaterResult SetStatus(Inventory inventory, ModSetJournal journal, ModSetTrial trial)
    {
        var (heading, summary, actions) = trial.Phase switch
        {
            TrialPhase.Verified => (trial.Members.Length == 1 ? "Download verified" : "Downloads verified", "ZIP and dependency checks passed. Once you confirm, the server swaps the Mods folder and keeps the original for rollback. Only load mods from authors you trust.", new[] { "arm", "recheck", "discard" }),
            TrialPhase.Armed when trial.Boot == boot => ("Ready for next restart", "The new files are in place. Any restart can now load these changes. Restart through your host, then rejoin.", ["cancel"]),
            TrialPhase.Armed when SetCandidateLoaded(inventory, trial) => ("Changes loaded", "The server loaded every selected ZIP and started the world. Check that the mods work before you keep the changes.", ["accept", "rollback"]),
            TrialPhase.Armed => ("Couldn’t confirm all changes", "Check the server log to see which versions loaded.", ["rollback"]),
            TrialPhase.Accepted when inventory.Ready && !SetCandidateLoaded(inventory, trial) =>
                ("Changes kept", "The server couldn’t confirm every kept ZIP is running now. Check Installed and the server log. Rollback still moves the entire Mods folder aside, including later edits.", ["rollback"]),
            TrialPhase.Accepted => ("Changes kept", "You can roll back until another download is verified. Rollback moves the entire Mods folder aside, including later edits.", ["rollback"]),
            TrialPhase.RollbackAwaitingRestart when trial.Boot != boot && inventory.Ready =>
                ("Original startup unconfirmed", "Check what loaded and confirm recovery before closing it.", ["close-recovery"]),
            TrialPhase.RollbackAwaitingRestart => ("Restart to finish rollback", "The prior files are in place. Restart the server from your host, then rejoin to verify them.", []),
            TrialPhase.Restored => ("Original mod set restored", "The restored inventory was confirmed after startup.", []),
            TrialPhase.Cancelled => ("Changes cancelled", "The current mods remain in place. No restart is needed.", []),
            TrialPhase.RecoveryClosed => ("Recovery closed", "The original files are in place. Check startup logs.", []),
            _ => ("Recovery action needed", "A file move was interrupted. Resume recovery to check the files and finish the move.", ["resume"])
        };
        if (trial.Phase is TrialPhase.Armed or TrialPhase.Accepted &&
            !ModSetActivation.HasActivatedRoots(trial.Evidence, inventory.Roots))
        {
            heading = "Review the server files";
            summary = "A recorded Mods directory moved or changed identity. Check the active and retained folders against the recovery instructions before making changes.";
            actions = [];
        }
        var count = trial.Members.Length == 1 ? "1 change" : $"{trial.Members.Length} changes";
        var restoring = trial.Phase is TrialPhase.RollingBack or TrialPhase.Cancelling or TrialPhase.RollbackAwaitingRestart
            or TrialPhase.Restored or TrialPhase.RecoveryClosed;
        var rollbackChanges = string.Join('\n', trial.Members.Select(item =>
            $"{item.ModId} · {item.CandidateVersion} → {item.OriginalVersion ?? "Not installed"}"));
        var changes = restoring ? rollbackChanges : string.Join('\n', trial.Members.Select(item =>
            $"{item.ModId} · {item.OriginalVersion ?? "Not installed"} → {item.CandidateVersion} · ModDB {item.ReleaseId}"));
        if (trial.PreserveDisplaced && trial.Phase is (TrialPhase.RollbackAwaitingRestart or TrialPhase.Restored
            or TrialPhase.RecoveryClosed or TrialPhase.Cancelled))
            summary += $" The displaced directory, including later file changes, is preserved at {trial.Evidence.ReplacementRoot}.";
        var recovery = trial.Phase is TrialPhase.Restored or TrialPhase.RecoveryClosed or TrialPhase.Cancelled
            ? "" : SetRecovery(journal, trial);
        if (trial.Phase == TrialPhase.Accepted && actions.Contains("rollback"))
            changes += $"\n\nPrevious Mods folder\n{trial.Evidence.ReplacementRoot}"
                + "\nThis full copy stays on disk after the next update. Archive it once you no longer need it.";
        var presentation = new UpdatePresentation
        {
            Heading = heading,
            Summary = summary,
            Context = count,
            DetailsLabel = restoring ? "Rollback changes" : trial.Phase == TrialPhase.Cancelled ? "Cancelled versions" : "Selected releases",
            Details = changes,
            RollbackChanges = rollbackChanges
        };
        return new($"{heading}\n{summary}\n{changes}" + (recovery.Length == 0 ? "" : $"\n\n{recovery}"), actions, TrialId: trial.Id,
            Presentation: presentation, TrialSummary: ModSetJournal.IsTerminal(trial) ? "" : $"{heading}  ·  {count}",
            RecoveryInstructions: recovery, TrialState: trial.Phase.ToString(), IsPlan: true);
    }

    private static string SetRecovery(ModSetJournal journal, ModSetTrial trial) =>
        "Keep a restorable backup of your world, configs and mod data."
        + "\n\n1. Stop the server and pause automatic restarts."
        + $"\n\n2. Check the recorded phase and directory fingerprints in\n{journal.JournalPath}"
        + $"\n\nActive Mods directory\n{trial.Evidence.ActiveRoot}"
        + $"\nRetained directory\n{trial.Evidence.ReplacementRoot}"
        + "\n\nIf you cannot identify both folders, stop here and check their hashes. Never overwrite or delete a folder."
        + "\n\n3. Only if the new Mods folder is active, rename these folders in order on the same filesystem."
        + "\n   a. Move the active folder to an unused path outside every mod folder."
        + "\n   b. Move the intact original from the retained path to the active path."
        + "\n   c. Move the new Mods folder from the temporary path to the exact retained path."
        + "\n\n4. Restore the backup if the mods changed saved data. Then start the server and check its log.";
}
