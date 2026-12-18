using System.Text.Json;
using System.Text.Json.Serialization;

namespace BasicModManager;

// A member with no original is an install. A member with no candidate is a removal.
internal sealed record ModSetMember(string ModId, string? OriginalVersion, string? OriginalPath, string? OriginalHash,
    string? CandidateVersion, string? CandidatePath, string? CandidateHash, int ReleaseId, int FileId = 0)
{
    internal bool Removal => CandidatePath is null;
    internal bool Downgrade => OriginalPath is not null && ModDb.Stable(OriginalVersion, out var before)
        && ModDb.Stable(CandidateVersion, out var after) && after.CompareTo(before) < 0;
}

// Only schema 1 recorded folder identities. Preserve those fields when archiving old records.
internal sealed record ModSetIdentity(uint DeviceMajor, uint DeviceMinor, ulong Inode);
internal sealed record ModSetTree(ModSetIdentity Identity, string Hash);
internal sealed record ModSetEvidence(string ActiveRoot, string? ReplacementRoot = null, ModSetIdentity? ActiveParent = null,
    ModSetIdentity? ReplacementParent = null, ModSetTree? Original = null, ModSetTree? Replacement = null);

internal sealed record ModSetTrial(int SchemaVersion, Guid Id, ModSetMember[] Members, ModSetEvidence Evidence,
    TrialPhase Phase, Guid Boot, string[] EffectiveRoots, bool PreserveDisplaced = false, bool Imported = false);

internal sealed class ModSetJournal(string directory, IReadOnlyCollection<string> effectiveRoots)
{
    // Schema 3 adds removals. Only a record with one is written as 3, so an earlier build can still read the rest.
    private const int SchemaVersion = 3;
    private const int RemovalSchema = 3;
    private const int RecordLimit = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal string JournalPath => Path.Combine(directory, "pending-set.json");
    internal string TrialDirectory(Guid id) => Path.Combine(directory, $"set-{id:N}");
    internal string Staged(Guid id, string modId) => Slot(id, "candidate", modId);
    internal string Archived(Guid id, string modId) => Slot(id, "original", modId);
    internal string Withdrawn(ModSetTrial trial, string modId) =>
        Slot(trial.Id, trial.Imported ? "returned" : "candidate", modId);

    private string Slot(Guid id, string role, string modId)
    {
        if (!ValidId(modId)) throw new IOException("Invalid mod ID for a staged ZIP.");
        return Path.Combine(TrialDirectory(id), $"{role}-{modId}.zip");
    }

    private string HistoryPath(Guid id) => Path.Combine(TrialDirectory(id), "history.json");
    internal ModSetTrial? Read() => ReadAt(JournalPath);

    internal ModSetTrial Begin(Guid id, IReadOnlyCollection<ModSetMember> members, string activeRoot, Guid boot)
    {
        var previous = Read();
        if (previous is not null && (!IsTerminal(previous) || previous.Id == id))
            throw new InvalidOperationException("Finish the pending changes and use a new change ID.");
        var schema = members.Any(member => member.Removal) ? RemovalSchema : 2;
        var trial = new ModSetTrial(schema, id, members.ToArray(), new(activeRoot), TrialPhase.Verified,
            boot, effectiveRoots.ToArray());
        RequireReady(trial);
        Paths.SyncDirectory(Path.GetDirectoryName(directory)!);
        if (previous is not null && Paths.Exists(TrialDirectory(previous.Id))) WriteHistory(previous);
        Save(trial, previous);
        return trial;
    }

    internal static bool IsTerminal(ModSetTrial trial) => trial.Phase is
        TrialPhase.Accepted or TrialPhase.Cancelled or TrialPhase.Restored or TrialPhase.RecoveryClosed;

    internal bool HasExpectedRoots(ModSetTrial trial) => Canonical(directory)
        && effectiveRoots.SequenceEqual(trial.EffectiveRoots, Paths.Comparer)
        && effectiveRoots.Contains(trial.Evidence.ActiveRoot, Paths.Comparer)
        && effectiveRoots.All(root => Canonical(root) && !AtOrUnder(directory, root) && !AtOrUnder(root, directory));

    private void RequireExpectedRoots(ModSetTrial trial)
    {
        if (!HasExpectedRoots(trial))
            throw new IOException($"Mod search paths changed. Check {trial.Evidence.ActiveRoot} and {JournalPath}.");
        Paths.RequireUnlinked(trial.Evidence.ActiveRoot);
        Paths.RequireUnlinked(TrialDirectory(trial.Id));
    }

    internal void RequireReady(ModSetTrial trial)
    {
        Validate(trial);
        RequireExpectedRoots(trial);
        new ModSetActivation(this, trial).RequireReady();
    }

    internal bool OriginalRestored(ModSetTrial trial)
    {
        RequireExpectedRoots(trial);
        foreach (var member in trial.Members)
        {
            if (member.CandidatePath is not null && Paths.Exists(member.CandidatePath)
                || Paths.Exists(Archived(trial.Id, member.ModId))) return false;
            if (member.OriginalPath is not null)
                TrialJournal.Expect(member.OriginalPath, member.OriginalHash!);
        }
        return true;
    }

    internal ModSetTrial Transition(ModSetTrial trial, TrialPhase phase, Guid boot)
    {
        RequireCurrent(trial);
        RequireExpectedRoots(trial);
        switch (trial.Phase, phase)
        {
            case (TrialPhase.Verified, TrialPhase.Cancelled):
                return Discard(trial, boot);
            case (TrialPhase.RollbackAwaitingRestart, TrialPhase.Restored or TrialPhase.RecoveryClosed) when trial.Boot != boot:
                if (!OriginalRestored(trial)) throw new IOException("The original ZIPs have not been restored.");
                return Record(trial, phase, boot);
            case (TrialPhase.Verified, TrialPhase.Arming):
                RequireReady(trial);
                Paths.VerifyMove(TrialDirectory(trial.Id), trial.Evidence.ActiveRoot);
                break;
            case (TrialPhase.Armed, TrialPhase.Accepted) when trial.Boot != boot:
                phase = TrialPhase.Accepting;
                break;
            case (TrialPhase.Armed, TrialPhase.Cancelling) when trial.Boot == boot:
            case (TrialPhase.Armed or TrialPhase.Accepted, TrialPhase.RollingBack):
                if (trial.Phase == TrialPhase.Accepted) RemoveCurrentHistory(trial);
                // An operator may already have restored the selected ZIPs while the server was stopped.
                if (OriginalRestored(trial))
                    return Record(trial, phase == TrialPhase.Cancelling ? TrialPhase.Cancelled
                        : TrialPhase.RollbackAwaitingRestart, trial.Boot);
                break;
            default:
                throw new InvalidOperationException($"Cannot change the update status from {trial.Phase} to {phase}.");
        }

        trial = ImportLegacy(trial);
        var files = new ModSetActivation(this, trial);
        var pending = files.Remaining(phase);
        return Apply(Record(trial, phase, boot), files, pending);
    }

    internal ModSetTrial Reconcile(ModSetTrial trial, Guid boot)
    {
        RequireCurrent(trial);
        if (trial.Phase is not (TrialPhase.Arming or TrialPhase.Accepting or TrialPhase.Cancelling or TrialPhase.RollingBack))
            return trial;
        RequireExpectedRoots(trial);
        trial = ImportLegacy(trial);
        var files = new ModSetActivation(this, trial);
        var pending = files.Remaining(trial.Phase);
        if (trial.Phase == TrialPhase.Arming && pending.Length != 0)
        {
            // Never finish publishing an interrupted selection into a different running inventory.
            // Return the approved originals, leaving unrelated ZIPs and edits exactly where they are.
            pending = files.Remaining(TrialPhase.Cancelling);
            var needsRestart = trial.Boot != boot && pending.Length != 0;
            trial = Record(trial, needsRestart ? TrialPhase.RollingBack : TrialPhase.Cancelling, boot);
        }
        else if (trial.Boot != boot && trial.Phase is TrialPhase.Cancelling or TrialPhase.RollingBack)
        {
            trial = Record(trial, TrialPhase.RollingBack, pending.Length == 0 ? trial.Boot : boot);
        }
        return Apply(trial, files, pending);
    }

    private ModSetTrial Apply(ModSetTrial trial, ModSetActivation files, ZipMove[] pending)
    {
        Paths.SyncDirectory(directory);
        try
        {
            files.Apply(trial.Phase, pending);
        }
        catch (Exception failure) when (trial.Phase == TrialPhase.Arming && failure is IOException or UnauthorizedAccessException)
        {
            // Ordinary move failures are reversible immediately. If another program changed
            // a selected ZIP, retain the intent so recovery will never overwrite it.
            try
            {
                var undo = Record(trial, TrialPhase.Cancelling, trial.Boot);
                Apply(undo, files, files.Remaining(undo.Phase));
            }
            catch (Exception recovery) when (recovery is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Update interrupted. Before restarting, check {JournalPath}. {recovery.Message}",
                    new AggregateException(failure, recovery));
            }
            throw new IOException($"The original ZIPs are in place. {failure.Message}", failure);
        }
        Paths.SyncDirectory(trial.Evidence.ActiveRoot);
        Paths.SyncDirectory(TrialDirectory(trial.Id));
        return Record(trial, trial.Phase switch
        {
            TrialPhase.Arming => TrialPhase.Armed,
            TrialPhase.Accepting => TrialPhase.Accepted,
            TrialPhase.Cancelling => TrialPhase.Cancelled,
            TrialPhase.RollingBack => TrialPhase.RollbackAwaitingRestart,
            _ => throw new InvalidOperationException("No ZIP moves are pending.")
        }, trial.Boot);
    }

    private ModSetTrial Discard(ModSetTrial trial, Guid boot)
    {
        foreach (var item in trial.Members)
        {
            TrialJournal.ExpectAbsent(Archived(trial.Id, item.ModId));
            if (item.Removal) continue;
            TrialJournal.ExpectAbsent(item.CandidatePath!);
            TrialJournal.Expect(Staged(trial.Id, item.ModId), item.CandidateHash!);
        }
        var cancelled = Record(trial, TrialPhase.Cancelled, boot);
        foreach (var item in trial.Members.Where(item => !item.Removal))
        {
            var path = Staged(trial.Id, item.ModId);
            TrialJournal.Expect(path, item.CandidateHash!);
            File.Delete(path);
        }
        Paths.SyncDirectory(TrialDirectory(trial.Id));
        return cancelled;
    }

    private ModSetTrial ImportLegacy(ModSetTrial trial)
    {
        if (trial.SchemaVersion != 1) return trial;
        // A preview build kept an entire directory, plus a second copy of every
        // download. Leave both intact. Import only the selected originals needed
        // for future rollback, and use separate paths for withdrawn ZIPs.
        var active = trial.Members.Any(item => Paths.Exists(item.CandidatePath!));
        var backup = trial.Evidence.ReplacementRoot!;
        if (active)
        {
            Paths.RequireUnlinked(backup);
            foreach (var item in trial.Members)
            {
                TrialJournal.Expect(item.CandidatePath!, item.CandidateHash!);
                if (item.OriginalPath is null) continue;
                TrialJournal.ExpectAbsent(item.OriginalPath);
                var source = Path.Combine(backup, Path.GetFileName(item.OriginalPath));
                var target = Archived(trial.Id, item.ModId);
                TrialJournal.Expect(source, item.OriginalHash!);
                Paths.RequireUnlinked(target);
                if (!Paths.Exists(target))
                {
                    var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (var reader = File.OpenRead(source))
                        using (var writer = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                        {
                            reader.CopyTo(writer);
                            writer.Flush(flushToDisk: true);
                        }
                        TrialJournal.Expect(temp, item.OriginalHash!);
                        Paths.MoveNoReplace(temp, target);
                    }
                    finally { File.Delete(temp); }
                }
                TrialJournal.Expect(target, item.OriginalHash!);
            }
        }
        else RequireReady(trial);
        var previous = Path.Combine(TrialDirectory(trial.Id), "legacy.json");
        if (!Paths.Exists(previous)) WriteAt(trial, previous, overwrite: false);
        else if (!SameRecord(trial, ReadAt(previous))) throw new IOException($"Review the earlier update record at {previous}.");
        // Schema 1 had no removals.
        var current = trial with { SchemaVersion = 2, Imported = active,
            Evidence = new(trial.Evidence.ActiveRoot), PreserveDisplaced = false };
        Save(current, trial);
        return current;
    }

    private ModSetTrial Record(ModSetTrial trial, TrialPhase phase, Guid boot)
    {
        var updated = trial with { Phase = phase, Boot = boot };
        Save(updated, trial);
        return updated;
    }

    private ModSetTrial? ReadAt(string path)
    {
        Paths.RequireUnlinked(path, directory);
        if (!Paths.Exists(path)) return null;
        try
        {
            // Let a concurrent atomic replace of the record proceed on Windows.
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length > RecordLimit) throw new IOException($"Update record exceeds the size limit. Check {path}.");
            var trial = JsonSerializer.Deserialize<ModSetTrial>(input, Json)
                ?? throw new IOException($"Empty update record. Check {path}.");
            Validate(trial);
            return trial;
        }
        catch (JsonException exception)
        {
            throw new IOException($"Unreadable update record. Check {path}.", exception);
        }
    }

    private void Validate(ModSetTrial trial)
    {
        var evidence = trial.Evidence;
        if (trial.SchemaVersion is < 1 or > SchemaVersion || trial.Id == Guid.Empty || trial.Boot == Guid.Empty
            || !Enum.IsDefined(trial.Phase) || evidence is null || !Canonical(evidence.ActiveRoot)
            || trial.SchemaVersion == 1 && (trial.Imported
                || evidence.ReplacementRoot != Path.Combine(TrialDirectory(trial.Id), "replacement")
                || evidence.ActiveParent is null || evidence.ReplacementParent is null
                || evidence.Original?.Identity is null || evidence.Replacement?.Identity is null
                || evidence.Original.Identity == evidence.Replacement.Identity
                || !ValidHash(evidence.Original.Hash) || !ValidHash(evidence.Replacement.Hash))
            || trial.SchemaVersion >= 2 && (evidence != new ModSetEvidence(evidence.ActiveRoot)
                || trial.Imported && trial.Phase == TrialPhase.Verified)
            || trial.EffectiveRoots is null || trial.EffectiveRoots.Any(root => !Canonical(root))
            || !trial.EffectiveRoots.Contains(evidence.ActiveRoot, Paths.Comparer))
            throw new IOException($"Invalid update record. Check {JournalPath}.");
        ValidateMembers(trial.Members, evidence.ActiveRoot, trial.Id, removals: trial.SchemaVersion >= RemovalSchema);
    }

    private static void ValidateMembers(ModSetMember[]? members, string activeRoot, Guid id, bool removals)
    {
        if (members is not { Length: > 0 and <= OperatorView.PlanLimit } || !Canonical(activeRoot))
            throw new IOException("Missing mods or an invalid Mods folder in the update record.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var slots = new HashSet<string>(Paths.Comparer);
        foreach (var member in members)
        {
            if (member is null || !ValidId(member.ModId) || !ids.Add(member.ModId))
                throw new IOException("The update record contains an invalid or duplicate download.");
            var target = default(ProperVersion.SemVer);
            if (member.Removal)
            {
                // A removal is an original with no download. Every candidate field stays empty.
                if (!removals || member.CandidateVersion is not null || member.CandidateHash is not null
                    || member.ReleaseId != 0 || member.FileId != 0)
                    throw new IOException("The update record contains an invalid removal.");
            }
            else if (member.ReleaseId <= 0 || !ModDb.Stable(member.CandidateVersion, out target)
                || !ValidHash(member.CandidateHash) || member.CandidatePath != CandidatePath(activeRoot, id, member.ModId)
                || !slots.Add(member.CandidatePath))
                throw new IOException("The update record contains an invalid or duplicate download.");
            else if (member.OriginalPath is null && member.OriginalHash is null && member.OriginalVersion is null)
                continue;
            // A removal never compares versions, so any installed version string can leave, prereleases included.
            if (!ValidSlot(member.OriginalPath, activeRoot) || !ValidHash(member.OriginalHash)
                || (member.Removal ? !RemovableVersion(member.OriginalVersion)
                    : !ModDb.Stable(member.OriginalVersion, out var current) || current.CompareTo(target) == 0)
                || !slots.Add(member.OriginalPath!))
                throw new IOException("The update record contains an invalid or duplicate original.");
        }
    }

    internal static string CandidatePath(string root, Guid id, string modId) =>
        Path.Combine(root, $"moddb-set-{id:N}-{modId}.zip");

    private static bool Canonical(string? path) => !string.IsNullOrEmpty(path) && path.IndexOf('\0') < 0
        && Path.IsPathFullyQualified(path) && path == Path.GetFullPath(path) && !Path.EndsInDirectorySeparator(path);

    private static bool AtOrUnder(string path, string root) =>
        Paths.Comparer.Equals(path, root) || path.StartsWith(root + Path.DirectorySeparatorChar, Paths.Comparison);

    private static bool ValidSlot(string? path, string activeRoot) => Canonical(path)
        && Paths.Comparer.Equals(Path.GetDirectoryName(path), activeRoot) && !Path.GetFileName(path)!.Contains('\\')
        && Path.GetFileName(path)!.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && Path.GetFileName(path)!.Length > 4 && path!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 128 }
        && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-');

    // The same bound a request puts on a removal's reviewed version.
    internal static bool RemovableVersion(string? version) => version is { Length: > 0 and <= 80 }
        && !version.Any(char.IsControl);

    private static bool ValidHash(string? hash) => hash is { Length: 64 }
        && hash.All(c => c is >= 'A' and <= 'F' or >= '0' and <= '9');

    private void RequireCurrent(ModSetTrial? expected)
    {
        if (!SameRecord(expected, Read()))
            throw new IOException($"The pending changes were updated. Check {JournalPath}.");
    }

    private static bool SameRecord(ModSetTrial? expected, ModSetTrial? actual)
    {
        if (expected is null || actual is null) return expected == actual;
        return expected == (actual with { Members = expected.Members, EffectiveRoots = expected.EffectiveRoots })
            && expected.Members.SequenceEqual(actual.Members) && expected.EffectiveRoots.SequenceEqual(actual.EffectiveRoots);
    }

    private void Save(ModSetTrial trial, ModSetTrial? previous)
    {
        Validate(trial);
        RequireCurrent(previous);
        WriteAt(trial, JournalPath, overwrite: previous is not null);
    }

    private void RemoveCurrentHistory(ModSetTrial trial)
    {
        var path = HistoryPath(trial.Id);
        if (!SameRecord(trial, ReadAt(path))) return;
        File.Delete(path);
        Paths.SyncDirectory(TrialDirectory(trial.Id));
    }

    private void WriteHistory(ModSetTrial trial)
    {
        if (HasMatchingHistory(trial)) Paths.SyncDirectory(TrialDirectory(trial.Id));
        else WriteAt(trial, HistoryPath(trial.Id), overwrite: false);
    }

    private bool HasMatchingHistory(ModSetTrial trial)
    {
        var path = HistoryPath(trial.Id);
        var archived = ReadAt(path);
        if (archived is null) return false;
        if (!SameRecord(trial, archived)) throw new IOException($"The update history differs. Check {path}.");
        return true;
    }

    private static void WriteAt(ModSetTrial trial, string path, bool overwrite)
    {
        Paths.RequireUnlinked(path);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(trial, Json);
        if (bytes.Length > RecordLimit) throw new IOException($"Update record exceeds the size limit. Check {path}.");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (output)
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
            Paths.SyncDirectory(Path.GetDirectoryName(path)!);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
