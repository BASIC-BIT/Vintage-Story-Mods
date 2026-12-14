using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModDbUpdater;

internal sealed record ModSetMember(string ModId, string? OriginalVersion, string? OriginalPath, string? OriginalHash,
    string CandidateVersion, string CandidatePath, string CandidateHash, int ReleaseId, int FileId = 0);

internal sealed record ModSetTrial(int SchemaVersion, Guid Id, ModSetMember[] Members, ModSetEvidence Evidence,
    TrialPhase Phase, Guid Boot, string[] EffectiveRoots,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PreserveDisplaced = false);

internal sealed class ModSetJournal(string directory, IReadOnlyCollection<string> effectiveRoots)
{
    private const int SchemaVersion = 1;
    private const int RecordLimit = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal string JournalPath => Path.Combine(directory, "pending-set.json");
    internal string TrialDirectory(Guid id) => Path.Combine(directory, $"set-{id:N}");
    internal string Staged(Guid id, string modId)
    {
        if (!ValidId(modId)) throw new IOException("Invalid mod ID for a staged set ZIP.");
        return Path.Combine(TrialDirectory(id), $"candidate-{modId}.zip");
    }

    private string ReplacementRoot(Guid id) => Path.Combine(TrialDirectory(id), "replacement");
    private string HistoryPath(Guid id) => Path.Combine(TrialDirectory(id), "history.json");

    internal ModSetTrial? Read() => ReadAt(JournalPath);

    internal ModSetTrial Begin(Guid id, IReadOnlyCollection<ModSetMember> members, string activeRoot, Guid boot)
    {
        var previous = Read();
        if (previous is not null && (!IsTerminal(previous) || previous.Id == id))
            throw new InvalidOperationException("Finish the pending changes and use a new change ID.");
        var approved = members.ToArray();
        ValidateMembers(approved, activeRoot);
        if (id == Guid.Empty || boot == Guid.Empty || !HasExpectedRoots(effectiveRoots, activeRoot))
            throw new IOException("The saved paths or change IDs are invalid.");

        var replacements = approved.ToDictionary(member => Path.GetFileName(member.CandidatePath),
            member => new ModSetCandidate(Staged(id, member.ModId), member.CandidateHash), StringComparer.Ordinal);
        var removals = approved.Where(member => member.OriginalPath is not null).ToDictionary(
            member => Path.GetFileName(member.OriginalPath!), member => member.OriginalHash!, StringComparer.Ordinal);
        if (previous is not null && Paths.Exists(TrialDirectory(previous.Id))) HasMatchingHistory(previous);
        var evidence = ModSetActivation.Prepare(activeRoot, ReplacementRoot(id), effectiveRoots, replacements, removals);
        var trial = new ModSetTrial(SchemaVersion, id, approved, evidence, TrialPhase.Verified, boot, effectiveRoots.ToArray());

        try
        {
            Paths.SyncDirectory(Path.GetDirectoryName(directory)!);
            if (previous is not null && Paths.Exists(TrialDirectory(previous.Id))) WriteHistory(previous);
            Save(trial, previous);
            return trial;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try
            {
                // A failed directory sync can occur after the new pending record was renamed into place.
                if (SameRecord(previous, Read())) ModSetActivation.DiscardPrepared(evidence, effectiveRoots);
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{error.Message} Could not safely remove {evidence.ReplacementRoot}: {cleanupError.Message}",
                    new AggregateException(error, cleanupError));
            }
            throw;
        }
    }

    internal static bool IsTerminal(ModSetTrial trial) => trial.Phase is
        TrialPhase.Accepted or TrialPhase.Cancelled or TrialPhase.Restored or TrialPhase.RecoveryClosed;

    internal bool HasExpectedRoots(ModSetTrial trial) => HasExpectedRoots(trial.EffectiveRoots, trial.Evidence.ActiveRoot);

    internal ModSetState Inspect(ModSetTrial trial)
    {
        Validate(trial);
        RequireExpectedRoots(trial);
        return ModSetActivation.Inspect(trial.Evidence, effectiveRoots);
    }

    private void RequireExpectedRoots(ModSetTrial trial)
    {
        if (!HasExpectedRoots(trial))
            throw new IOException($"Mod search paths changed. Check {trial.Evidence.ActiveRoot} and {trial.Evidence.ReplacementRoot}.");
    }

    internal ModSetTrial Transition(ModSetTrial trial, TrialPhase phase, Guid boot)
    {
        RequireCurrent(trial);
        RequireExpectedRoots(trial);
        switch (trial.Phase, phase)
        {
            case (TrialPhase.Verified, TrialPhase.Cancelled):
                return Finish(trial, phase, boot);
            case (TrialPhase.Armed, TrialPhase.Cancelling) when trial.Boot == boot:
            case (TrialPhase.Armed or TrialPhase.Accepted, TrialPhase.RollingBack):
                return BeginRollback(trial, phase, boot);
            case (TrialPhase.RollbackAwaitingRestart, TrialPhase.Restored or TrialPhase.RecoveryClosed) when trial.Boot != boot:
                return Finish(trial, phase, boot);
            case (TrialPhase.Verified, TrialPhase.Arming):
                RequireState(trial, ModSetState.Original);
                return Reconcile(Record(trial, phase, boot), boot);
            case (TrialPhase.Armed, TrialPhase.Accepted) when trial.Boot != boot:
                RequireState(trial, ModSetState.Activated);
                return Record(trial, phase, boot);
            default:
                throw new InvalidOperationException($"Cannot change the update status from {trial.Phase} to {phase}.");
        }
    }

    private void RequireState(ModSetTrial trial, ModSetState expected)
    {
        if (Inspect(trial) != expected)
            throw new IOException($"The mod files don’t match the recorded status. Check {trial.Evidence.ActiveRoot} and {trial.Evidence.ReplacementRoot}.");
    }

    private ModSetTrial BeginRollback(ModSetTrial trial, TrialPhase phase, Guid boot)
    {
        var (evidence, state) = ModSetActivation.SnapshotRollback(trial.Evidence, effectiveRoots);
        if (trial.Phase == TrialPhase.Accepted) RemoveCurrentHistory(trial);

        // Keep the earlier boot if an operator already restored the directories offline.
        var pending = trial with
        {
            Evidence = evidence,
            Phase = phase,
            Boot = state == ModSetState.Original ? trial.Boot : boot,
            PreserveDisplaced = trial.PreserveDisplaced || evidence.Replacement != trial.Evidence.Replacement
        };
        Save(pending, trial);
        return Reconcile(pending, boot);
    }

    internal ModSetTrial Reconcile(ModSetTrial trial, Guid boot)
    {
        RequireCurrent(trial);
        var target = trial.Phase switch
        {
            TrialPhase.Arming => ModSetState.Activated,
            TrialPhase.Cancelling or TrialPhase.RollingBack => ModSetState.Original,
            _ => (ModSetState?)null
        };
        if (target is null) return trial;

        // Save the boot that will make the exchange before making it. A retry can then tell
        // whether the current game loader ran before or after the files changed.
        if (Inspect(trial) != target && trial.Boot != boot)
        {
            var interruptedCancellation = trial.Phase == TrialPhase.Cancelling;
            trial = Record(trial, interruptedCancellation ? TrialPhase.RollingBack : trial.Phase, boot);
        }

        var complete = trial.Phase switch
        {
            TrialPhase.Arming => TrialPhase.Armed,
            TrialPhase.Cancelling when trial.Boot == boot => TrialPhase.Cancelled,
            _ => TrialPhase.RollbackAwaitingRestart
        };
        // A retry may have found an intent whose file was renamed but whose parent was never synced.
        Paths.SyncDirectory(directory);
        if (target == ModSetState.Activated)
            ModSetActivation.Activate(trial.Evidence, effectiveRoots);
        else
            ModSetActivation.Rollback(trial.Evidence, effectiveRoots);
        return complete == TrialPhase.Cancelled ? Finish(trial, complete, trial.Boot) : Record(trial, complete, trial.Boot);
    }

    private ModSetTrial Finish(ModSetTrial trial, TrialPhase phase, Guid boot)
    {
        ModSetActivation.RequireOriginalActive(trial.Evidence, effectiveRoots);
        if (phase != TrialPhase.Cancelled)
        {
            foreach (var member in trial.Members)
            {
                if (member.OriginalPath is not null) TrialJournal.Expect(member.OriginalPath, member.OriginalHash!);
                if (member.CandidatePath != member.OriginalPath) TrialJournal.ExpectAbsent(member.CandidatePath);
            }
        }
        var finished = Record(trial, phase, boot);
        if (finished.PreserveDisplaced) return finished;
        try
        {
            ModSetActivation.DiscardUnexchanged(trial.Evidence, effectiveRoots);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            var outcome = phase == TrialPhase.Cancelled ? "The changes were cancelled." : "Rollback recovery is closed.";
            throw new IOException($"{outcome} Could not safely remove the displaced copy at {trial.Evidence.ReplacementRoot}. {error.Message}", error);
        }
        return finished;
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
            using var input = File.OpenRead(path);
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
        if (trial.SchemaVersion != SchemaVersion || trial.Id == Guid.Empty || trial.Boot == Guid.Empty
            || trial.Phase is not (TrialPhase.Verified or TrialPhase.Arming or TrialPhase.Armed
                or TrialPhase.Cancelling or TrialPhase.Cancelled or TrialPhase.Accepted or TrialPhase.RollingBack
                or TrialPhase.RollbackAwaitingRestart or TrialPhase.Restored or TrialPhase.RecoveryClosed)
            || evidence is null || !Canonical(evidence.ActiveRoot) || evidence.ReplacementRoot != ReplacementRoot(trial.Id)
            || evidence.ActiveParent is null || evidence.ReplacementParent is null || evidence.Original?.Identity is null
            || evidence.Replacement?.Identity is null || evidence.Original.Identity == evidence.Replacement.Identity
            || !ValidHash(evidence.Original.Hash) || !ValidHash(evidence.Replacement.Hash)
            || trial.EffectiveRoots is null || trial.EffectiveRoots.Any(root => !Canonical(root))
            || !trial.EffectiveRoots.Contains(evidence.ActiveRoot, StringComparer.Ordinal))
            throw new IOException($"Invalid update record. Check {JournalPath}.");
        ValidateMembers(trial.Members, evidence.ActiveRoot);
    }

    private static void ValidateMembers(ModSetMember[]? members, string activeRoot)
    {
        if (members is not { Length: > 0 } || !Canonical(activeRoot))
            throw new IOException("Missing mods or an invalid Mods folder in the update record.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var slots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members)
        {
            if (member is null || !ValidId(member.ModId) || !ids.Add(member.ModId) || member.ReleaseId <= 0
                || string.IsNullOrWhiteSpace(member.CandidateVersion) || !ValidHash(member.CandidateHash)
                || !ValidSlot(member.CandidatePath, activeRoot) || !slots.Add(member.CandidatePath))
                throw new IOException("The update record contains an invalid or duplicate download.");
            if (member.OriginalPath is null && member.OriginalHash is null && member.OriginalVersion is null)
                continue;
            if (!ValidSlot(member.OriginalPath, activeRoot) || !ValidHash(member.OriginalHash)
                || string.IsNullOrWhiteSpace(member.OriginalVersion)
                || (member.OriginalPath != member.CandidatePath && !slots.Add(member.OriginalPath!)))
                throw new IOException("The update record contains an invalid or duplicate original.");
        }
    }

    private bool HasExpectedRoots(IReadOnlyCollection<string> recorded, string activeRoot) =>
        Canonical(directory) && effectiveRoots.SequenceEqual(recorded, StringComparer.Ordinal)
        && effectiveRoots.Contains(activeRoot, StringComparer.Ordinal)
        && effectiveRoots.All(root => Canonical(root) && !AtOrUnder(directory, root) && !AtOrUnder(root, directory));

    private static bool Canonical(string? path) => !string.IsNullOrEmpty(path) && path.IndexOf('\0') < 0
        && Path.IsPathFullyQualified(path) && path == Path.GetFullPath(path) && !Path.EndsInDirectorySeparator(path);

    private static bool AtOrUnder(string path, string root) =>
        path == root || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static bool ValidSlot(string? path, string activeRoot) => Canonical(path)
        && Path.GetDirectoryName(path) == activeRoot && !Path.GetFileName(path)!.Contains('\\')
        && Path.GetFileName(path)!.Length > 4 && path!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 128 }
        && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-');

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
