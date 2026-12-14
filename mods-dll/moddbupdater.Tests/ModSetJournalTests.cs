using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace ModDbUpdater.Tests;

public sealed class ModSetJournalTests : IDisposable
{
    public static bool IsLinux => OperatingSystem.IsLinux();

    private readonly string folder = Directory.CreateTempSubdirectory("modset-journal-").FullName;
    private readonly Guid boot = Guid.NewGuid();
    private string Active => Path.Combine(folder, "Mods");
    private string State => Path.Combine(folder, "ModConfig", UpdaterService.ModId);
    private string[] Roots => [Active];
    private ModSetJournal Journal => new(State, Roots);

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void StatusDistinguishesLaterFilesFromAReplacedDirectory()
    {
        var trial = Prepare();
        Assert.False(ModSetActivation.HasActivatedRoots(trial.Evidence, Roots));
        var armed = Journal.Transition(trial, TrialPhase.Arming, boot);
        Assert.True(ModSetActivation.HasActivatedRoots(armed.Evidence, Roots));
        File.WriteAllText(Path.Combine(Active, "new.txt"), "new file");
        Assert.True(ModSetActivation.HasActivatedRoots(armed.Evidence, Roots));
        Directory.Move(armed.Evidence.ReplacementRoot, Path.Combine(folder, "moved"));
        Assert.False(ModSetActivation.HasActivatedRoots(armed.Evidence, Roots));
        Directory.CreateDirectory(armed.Evidence.ReplacementRoot);
        Assert.False(ModSetActivation.HasActivatedRoots(armed.Evidence, Roots));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void DowngradeAndInstallShareATrialAndRestoreThePriorSet()
    {
        var trial = Prepare();
        Assert.Equal(ModSetState.Original, Journal.Inspect(trial));
        Assert.Throws<InvalidOperationException>(() => Prepare());
        var original = trial.Members[0];
        var install = trial.Members[1];
        var armed = Journal.Transition(Journal.Read()!, TrialPhase.Arming, boot);
        Assert.Equal(original.CandidateHash, Archive.Hash(original.CandidatePath));
        Assert.Equal(install.CandidateHash, Archive.Hash(install.CandidatePath));
        Assert.Throws<InvalidOperationException>(() => Journal.Transition(armed, TrialPhase.Accepted, boot));

        var candidateBoot = Guid.NewGuid();
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, candidateBoot);
        Assert.Equal(original.OriginalHash, Archive.Hash(Path.Combine(accepted.Evidence.ReplacementRoot, "existing.zip")));
        var pending = Journal.Transition(accepted, TrialPhase.RollingBack, candidateBoot);

        Assert.Equal(TrialPhase.RollbackAwaitingRestart, pending.Phase);
        Assert.Equal(original.OriginalHash, Archive.Hash(original.OriginalPath!));
        Assert.False(File.Exists(install.CandidatePath));
        Assert.Throws<InvalidOperationException>(() => Journal.Transition(pending, TrialPhase.Restored, candidateBoot));
        var restored = Journal.Transition(pending, TrialPhase.Restored, Guid.NewGuid());
        Assert.Equal(TrialPhase.Restored, restored.Phase);
        Assert.False(Directory.Exists(restored.Evidence.ReplacementRoot));
        Assert.Equal(install.CandidateHash, Archive.Hash(Journal.Staged(restored.Id, install.ModId)));
    }

    [Theory(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    [InlineData(true)]
    [InlineData(false)]
    public void InterruptedActivationUsesTheBootThatActuallyPublishedTheSet(bool exchangeCompleted)
    {
        var trial = Prepare();
        WriteIntent(TrialPhase.Arming);
        if (exchangeCompleted) Paths.ExchangeDirectories(Active, trial.Evidence.ReplacementRoot);

        var restarting = Guid.NewGuid();
        var armed = Journal.Reconcile(Journal.Read()!, restarting);

        Assert.Equal(TrialPhase.Armed, armed.Phase);
        Assert.Equal(exchangeCompleted ? boot : restarting, armed.Boot);
        Assert.Equal(ModSetState.Activated, Journal.Inspect(armed));
    }

    [Theory(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    [InlineData(true)]
    [InlineData(false)]
    public void InterruptedRollbackUsesTheBootThatActuallyRestoredTheSet(bool exchangeCompleted)
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        WriteIntent(TrialPhase.RollingBack);
        if (exchangeCompleted) Paths.ExchangeDirectories(Active, armed.Evidence.ReplacementRoot);

        var restarting = Guid.NewGuid();
        var restoredFiles = Journal.Reconcile(Journal.Read()!, restarting);

        Assert.Equal(TrialPhase.RollbackAwaitingRestart, restoredFiles.Phase);
        Assert.Equal(exchangeCompleted ? boot : restarting, restoredFiles.Boot);
        Assert.Equal(ModSetState.Original, Journal.Inspect(restoredFiles));
        Assert.False(File.Exists(armed.Members[1].CandidatePath));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void AnInterruptedCancellationAfterARebootStillNeedsARestart()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        WriteIntent(TrialPhase.Cancelling);

        var restarting = Guid.NewGuid();
        var restoredFiles = Journal.Reconcile(Journal.Read()!, restarting);

        Assert.Equal(TrialPhase.RollbackAwaitingRestart, restoredFiles.Phase);
        Assert.Equal(restarting, restoredFiles.Boot);
        Assert.Equal(ModSetState.Original, Journal.Inspect(restoredFiles));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void VerifiedDiscardAllowsActiveEditsAndReclaimsTheUnexchangedCopy()
    {
        var trial = Prepare();
        var original = trial.Members[0].OriginalPath!;
        File.WriteAllText(original, "edited after preparation");

        var cancelled = Journal.Transition(trial, TrialPhase.Cancelled, boot);

        Assert.Equal(TrialPhase.Cancelled, cancelled.Phase);
        Assert.Equal("edited after preparation", File.ReadAllText(original));
        Assert.False(Directory.Exists(trial.Evidence.ReplacementRoot));
        Assert.True(File.Exists(Journal.Staged(trial.Id, trial.Members[0].ModId)));
        Assert.Equal(TrialPhase.Verified, Prepare().Phase);
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void VerifiedDiscardKeepsTheTrialTerminalIfTheInactiveCopyChanged()
    {
        var trial = Prepare();
        var changed = Path.Combine(trial.Evidence.ReplacementRoot, "existing.zip");
        File.WriteAllText(changed, "edited inactive copy");

        var error = Assert.Throws<IOException>(() => Journal.Transition(trial, TrialPhase.Cancelled, boot));

        Assert.Contains(trial.Evidence.ReplacementRoot, error.Message, StringComparison.Ordinal);
        Assert.Equal(TrialPhase.Cancelled, Journal.Read()!.Phase);
        Assert.Equal("edited inactive copy", File.ReadAllText(changed));
        Assert.Equal("latest version", File.ReadAllText(trial.Members[0].OriginalPath!));
        Assert.Equal(TrialPhase.Verified, Prepare().Phase);
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void VerifiedDiscardCannotMarkAnUnexpectedExchangeCancelled()
    {
        var trial = Prepare();
        Paths.ExchangeDirectories(Active, trial.Evidence.ReplacementRoot);

        Assert.Throws<IOException>(() => Journal.Transition(trial, TrialPhase.Cancelled, boot));

        Assert.Equal(TrialPhase.Verified, Journal.Read()!.Phase);
        Assert.Equal(ModSetState.Activated, Journal.Inspect(trial));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void SameBootCancellationRestoresActiveFilesAndReclaimsThePreparedCopy()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);

        var cancelled = Journal.Transition(armed, TrialPhase.Cancelling, boot);

        Assert.Equal(TrialPhase.Cancelled, cancelled.Phase);
        Assert.False(Directory.Exists(armed.Evidence.ReplacementRoot));
        Assert.Equal("latest version", File.ReadAllText(armed.Members[0].OriginalPath!));
        Assert.Equal(armed.Members[0].CandidateHash, Archive.Hash(Journal.Staged(armed.Id, armed.Members[0].ModId)));
    }

    [Theory(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    [InlineData(true)]
    [InlineData(false)]
    public void RollbackAndSameBootCancellationRetainAnEditedActiveSet(bool cancel)
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var runningBoot = cancel ? boot : Guid.NewGuid();
        var from = cancel ? armed : Journal.Transition(armed, TrialPhase.Accepted, runningBoot);
        File.WriteAllText(Path.Combine(Active, "operator.txt"), "operator added while candidate was active");

        var pending = Journal.Transition(from, cancel ? TrialPhase.Cancelling : TrialPhase.RollingBack, runningBoot);
        Assert.True(pending.PreserveDisplaced);
        Assert.True(Journal.Read()!.PreserveDisplaced);
        Assert.NotEqual(armed.Evidence.Replacement.Hash, pending.Evidence.Replacement.Hash);
        Assert.Equal(ModSetState.Original, Journal.Inspect(pending));
        Assert.False(File.Exists(Path.Combine(Active, "operator.txt")));
        Assert.Equal("latest version", File.ReadAllText(armed.Members[0].OriginalPath!));

        var finished = cancel ? pending : Journal.Transition(pending, TrialPhase.Restored, Guid.NewGuid());
        Assert.Equal(cancel ? TrialPhase.Cancelled : TrialPhase.Restored, finished.Phase);
        Assert.Equal("operator added while candidate was active",
            File.ReadAllText(Path.Combine(finished.Evidence.ReplacementRoot, "operator.txt")));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void ReconcileDoesNotResnapshotEditsMadeAfterARecordedRollbackIntent()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var marker = Path.Combine(Active, "operator.txt");
        File.WriteAllText(marker, "first edit");
        var (evidence, _) = ModSetActivation.SnapshotRollback(armed.Evidence, Roots);
        WriteIntent(TrialPhase.RollingBack, evidence);
        File.WriteAllText(marker, "later edit");

        Assert.Throws<IOException>(() => Journal.Reconcile(Journal.Read()!, Guid.NewGuid()));

        var pending = Journal.Read()!;
        Assert.Equal(evidence.Replacement.Hash, pending.Evidence.Replacement.Hash);
        Assert.Equal(TrialPhase.RollingBack, pending.Phase);
        Assert.Equal("later edit", File.ReadAllText(marker));
        Assert.Equal("latest version", File.ReadAllText(Path.Combine(evidence.ReplacementRoot, "existing.zip")));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void RecoveryCanCloseAndRetainAnInactiveCopyEditedAfterRollback()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var pending = Journal.Transition(armed, TrialPhase.RollingBack, Guid.NewGuid());
        var changed = Path.Combine(pending.Evidence.ReplacementRoot, "operator.txt");
        File.WriteAllText(changed, "post-rollback edits");

        var error = Assert.Throws<IOException>(() => Journal.Transition(pending, TrialPhase.RecoveryClosed, Guid.NewGuid()));

        Assert.Contains(pending.Evidence.ReplacementRoot, error.Message, StringComparison.Ordinal);
        Assert.Equal(TrialPhase.RecoveryClosed, Journal.Read()!.Phase);
        Assert.Equal("post-rollback edits", File.ReadAllText(changed));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void ConflictingRollbackPreservesBothTreesAndLeavesTheIntentForRecovery()
    {
        var activated = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        WriteIntent(TrialPhase.RollingBack);
        var saved = Path.Combine(activated.Evidence.ReplacementRoot, "existing.zip");
        File.WriteAllText(saved, "changed by host operator");

        Assert.Throws<IOException>(() => Journal.Reconcile(Journal.Read()!, Guid.NewGuid()));

        Assert.Equal(TrialPhase.RollingBack, Journal.Read()!.Phase);
        Assert.Equal("changed by host operator", File.ReadAllText(saved));
        Assert.Equal("older version", File.ReadAllText(activated.Members[0].CandidatePath));
        Assert.Equal("fresh install", File.ReadAllText(activated.Members[1].CandidatePath));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void OfflineFileManagerRenamesLeaveTheRecordedTreesReconcilable()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var other = armed.Evidence.ReplacementRoot;
        var temporary = Path.Combine(folder, "offline-recovery-temp");
        Directory.Move(Active, temporary);
        Directory.Move(other, Active);
        Directory.Move(temporary, other);

        var recoveryBoot = Guid.NewGuid();
        var pending = Journal.Transition(armed, TrialPhase.RollingBack, recoveryBoot);

        Assert.Equal(boot, pending.Boot);
        Assert.Equal(TrialPhase.Restored, Journal.Transition(pending, TrialPhase.Restored, recoveryBoot).Phase);
        Assert.Equal("latest version", File.ReadAllText(armed.Members[0].OriginalPath!));
        Assert.False(Directory.Exists(other));
        Assert.Equal("older version", File.ReadAllText(Journal.Staged(armed.Id, armed.Members[0].ModId)));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public async Task ANewSingleTrialOwnsRollbackEvenWhenAnOlderPlanWasKept()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, Guid.NewGuid());
        using var updater = new UpdaterService();
        var inventory = new Inventory([], Roots, [], [], folder, "1.22.7", true, 0);
        Task<UpdaterResult> Request(string action, Guid id) => updater.Execute(inventory,
            new UpdateRequest { Action = action }, id, () => Task.FromResult(true));
        var kept = await Request("status", Guid.Empty);
        Assert.Contains(accepted.Evidence.ReplacementRoot, kept.Presentation!.Details);
        Assert.Contains("couldn’t confirm", kept.Presentation.Summary);
        Assert.Contains("rollback", kept.Actions!);

        var single = new TrialJournal(State, inventory.InRoots);
        var id = Guid.NewGuid();
        var original = armed.Members[0].CandidatePath;
        var candidate = Path.Combine(Active, $"moddb-trial-{id:N}.zip");
        var staged = Path.Combine(Directory.CreateDirectory(single.TrialDirectory(id)).FullName, "candidate.zip");
        File.WriteAllText(staged, "a newer release");
        single.Begin(new Trial(id, "existing", "1.0.0", "3.0.0", 103, original, Archive.Hash(original),
            candidate, Archive.Hash(staged), TrialPhase.Verified, boot));
        var trial = single.Transition(single.Read()!, TrialPhase.Arming, boot);
        Assert.Equal(TrialPhase.Armed, trial.Phase);
        // Even a touched set record cannot take over while the single trial is unfinished.
        File.SetLastWriteTimeUtc(Journal.JournalPath, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(id, (await Request("status", Guid.Empty)).TrialId);
        var stale = await Request("rollback", accepted.Id);
        Assert.Contains("pending changes were updated", stale.Text);
        Assert.Equal(TrialPhase.Armed, single.Read()!.Phase);
        Assert.Equal(TrialPhase.Accepted, Journal.Read()!.Phase);
        Assert.Equal("a newer release", File.ReadAllText(candidate));
        Assert.Equal("older version", File.ReadAllText(original));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void ANewTrialRetainsTheAcceptedRecordAndRejectsStaleActions()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, Guid.NewGuid());
        var next = Prepare(hasInstalledDependency: true);

        var history = Path.Combine(Journal.TrialDirectory(accepted.Id), "history.json");
        Assert.Contains("Accepted", File.ReadAllText(history), StringComparison.Ordinal);
        Assert.Equal("latest version", File.ReadAllText(Path.Combine(accepted.Evidence.ReplacementRoot, "existing.zip")));
        Assert.Equal(next.Id, Journal.Read()!.Id);
        Assert.Throws<IOException>(() => Journal.Transition(accepted, TrialPhase.RollingBack, Guid.NewGuid()));
        Assert.Equal(ModSetState.Original, Journal.Inspect(next));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void ANewTrialCanReplaceTheRecordAfterFinishedFilesWereRemoved()
    {
        var finished = Journal.Transition(Prepare(), TrialPhase.Cancelled, boot);
        var previousDirectory = Journal.TrialDirectory(finished.Id);
        Directory.Delete(previousDirectory, recursive: true);

        var next = Prepare();

        Assert.Equal(next.Id, Journal.Read()!.Id);
        Assert.False(Directory.Exists(previousDirectory));
        Assert.Equal(ModSetState.Original, Journal.Inspect(next));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void ANewTrialRefusesToOverwriteMismatchedHistory()
    {
        var trial = Journal.Transition(Prepare(), TrialPhase.Cancelled, boot);
        var history = Path.Combine(Journal.TrialDirectory(trial.Id), "history.json");
        var mismatched = JsonNode.Parse(File.ReadAllText(Journal.JournalPath))!.AsObject();
        mismatched["Phase"] = nameof(TrialPhase.Restored);
        File.WriteAllText(history, mismatched.ToJsonString());

        Assert.Throws<IOException>(() => Prepare());

        Assert.Equal(TrialPhase.Cancelled, Journal.Read()!.Phase);
        Assert.Equal(mismatched.ToJsonString(), File.ReadAllText(history));
        Assert.Empty(Directory.GetDirectories(State, "replacement", SearchOption.AllDirectories));
    }

    [Theory(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    [InlineData(true)]
    [InlineData(false)]
    public void CurrentAcceptedRecordCanRollbackAfterAnInterruptedRollover(bool archived)
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var candidateBoot = Guid.NewGuid();
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, candidateBoot);

        var history = Path.Combine(Journal.TrialDirectory(accepted.Id), "history.json");
        if (archived)
            File.Copy(Journal.JournalPath, history);
        else
        {
            Assert.Throws<IOException>(() => Prepare(hasInstalledDependency: true, candidateChanged: true));
            Assert.False(File.Exists(history));
        }

        var pending = Journal.Transition(accepted, TrialPhase.RollingBack, candidateBoot);
        Assert.Equal(TrialPhase.Restored, Journal.Transition(pending, TrialPhase.Restored, Guid.NewGuid()).Phase);
        Assert.Equal(TrialPhase.Verified, Prepare().Phase);
    }

    [Fact]
    public void UnsupportedSchemaFailsClosedAndLeavesTheRecord()
    {
        Directory.CreateDirectory(State);
        const string unsupported = """{"SchemaVersion":42}""";
        File.WriteAllText(Journal.JournalPath, unsupported);

        Assert.Throws<IOException>(() => Journal.Read());

        Assert.Equal(unsupported, File.ReadAllText(Journal.JournalPath));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void AChangeToAnUninvolvedSearchRootBlocksActivation()
    {
        var trial = Prepare();
        var next = new ModSetJournal(State, [Active, Path.Combine(folder, "OtherMods")]);

        Assert.Throws<IOException>(() => next.Transition(trial, TrialPhase.Arming, boot));

        Assert.Equal(TrialPhase.Verified, Journal.Read()!.Phase);
        Assert.Equal(ModSetState.Original, Journal.Inspect(trial));
    }

    private ModSetTrial Prepare(bool hasInstalledDependency = false, bool candidateChanged = false)
    {
        Directory.CreateDirectory(Active);
        var original = Path.Combine(Active, "existing.zip");
        if (!File.Exists(original)) File.WriteAllText(original, "latest version");
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Journal.TrialDirectory(id));

        var version = hasInstalledDependency ? "3.0.0" : "1.0.0";
        var staged = Journal.Staged(id, "existing");
        var dependency = Journal.Staged(id, "added");
        var added = Path.Combine(Active, "added.zip");
        File.WriteAllText(staged, hasInstalledDependency ? "later version" : "older version");
        File.WriteAllText(dependency, "fresh install");
        var members = new List<ModSetMember>
        {
            new("existing", hasInstalledDependency ? "1.0.0" : "2.0.0", original, Archive.Hash(original),
                version, original, Archive.Hash(staged), 101)
        };
        if (!hasInstalledDependency)
            members.Add(new("added", null, null, null, "1.0.0", added, Archive.Hash(dependency), 102));
        if (candidateChanged) File.AppendAllText(staged, "changed after approval");
        return Journal.Begin(id, members, Active, boot);
    }

    private void WriteIntent(TrialPhase phase, ModSetEvidence? evidence = null)
    {
        var pending = JsonNode.Parse(File.ReadAllText(Journal.JournalPath))!.AsObject();
        pending["Phase"] = phase.ToString();
        if (evidence is not null)
        {
            pending["Evidence"] = JsonSerializer.SerializeToNode(evidence);
            pending["PreserveDisplaced"] = true;
        }
        File.WriteAllText(Journal.JournalPath, pending.ToJsonString());
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
