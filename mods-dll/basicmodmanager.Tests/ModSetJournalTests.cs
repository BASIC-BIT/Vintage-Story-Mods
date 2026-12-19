using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace BasicModManager.Tests;

public sealed class ModSetJournalTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("modset-journal-").FullName;
    private readonly Guid boot = Guid.NewGuid();
    private string Active => Path.Combine(folder, "Mods");
    private string State => Path.Combine(folder, "ModConfig", UpdaterService.ModId);
    private string[] Roots => [Active];
    private ModSetJournal Journal => new(State, Roots);

    [Fact]
    public void DowngradeAndInstallShareATrialAndRestoreThePriorSet()
    {
        var trial = Prepare();
        Journal.RequireReady(trial);
        Assert.Throws<InvalidOperationException>(() => Prepare());
        var original = trial.Members[0];
        var install = trial.Members[1];
        var armed = Journal.Transition(Journal.Read()!, TrialPhase.Arming, boot);
        Assert.Equal(original.CandidateHash, Archive.Hash(original.CandidatePath!));
        Assert.Equal(install.CandidateHash, Archive.Hash(install.CandidatePath!));
        Assert.False(File.Exists(original.OriginalPath));
        Assert.Throws<InvalidOperationException>(() => Journal.Transition(armed, TrialPhase.Accepted, boot));

        var candidateBoot = Guid.NewGuid();
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, candidateBoot);
        Assert.Equal(original.OriginalHash, Archive.Hash(Journal.Archived(accepted.Id, "existing")));
        var pending = Journal.Transition(accepted, TrialPhase.RollingBack, candidateBoot);
        Assert.Equal(TrialPhase.RollbackAwaitingRestart, pending.Phase);
        Assert.Equal(original.OriginalHash, Archive.Hash(original.OriginalPath!));
        Assert.False(File.Exists(install.CandidatePath));
        Assert.Throws<InvalidOperationException>(() => Journal.Transition(pending, TrialPhase.Restored, candidateBoot));
        var restored = Journal.Transition(pending, TrialPhase.Restored, Guid.NewGuid());
        Assert.Equal(TrialPhase.Restored, restored.Phase);
        Assert.True(Journal.OriginalRestored(restored));
        Assert.Equal(install.CandidateHash, Archive.Hash(Journal.Staged(restored.Id, install.ModId)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void InterruptedActivationRequiresTheEntireSelectionBeforeAccepting(int completed, bool removal = false)
    {
        var trial = Prepare(removal: removal);
        WriteIntent(TrialPhase.Arming);
        var moves = new ModSetActivation(Journal, trial).Remaining(TrialPhase.Arming);
        foreach (var move in moves.Take(completed)) move.Apply(reverse: false);
        var restarting = Guid.NewGuid();
        var result = Journal.Reconcile(Journal.Read()!, restarting);
        if (completed == moves.Length)
        {
            Assert.Equal(TrialPhase.Armed, result.Phase);
            Assert.Equal(boot, result.Boot);
            Assert.Equal(TrialPhase.Accepted, Journal.Transition(result, TrialPhase.Accepted, restarting).Phase);
        }
        else
        {
            Assert.Equal(completed == 0 ? TrialPhase.Cancelled : TrialPhase.RollbackAwaitingRestart, result.Phase);
            Assert.Equal(restarting, result.Boot);
            Assert.True(Journal.OriginalRestored(result));
            Assert.False(File.Exists(trial.Members[1].CandidatePath));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void InterruptedRollbackUsesTheBootThatActuallyRestoredTheSet(int completed)
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        WriteIntent(TrialPhase.RollingBack);
        var moves = new ModSetActivation(Journal, armed).Remaining(TrialPhase.RollingBack);
        foreach (var move in moves.Take(completed)) move.Apply(reverse: true);
        var restarting = Guid.NewGuid();
        var restored = Journal.Reconcile(Journal.Read()!, restarting);
        Assert.Equal(TrialPhase.RollbackAwaitingRestart, restored.Phase);
        Assert.Equal(completed == moves.Length ? boot : restarting, restored.Boot);
        Assert.True(Journal.OriginalRestored(restored));
        Assert.False(File.Exists(armed.Members[1].CandidatePath));
    }

    [Fact]
    public void AnInterruptedCancellationAfterARebootStillNeedsARestart()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        WriteIntent(TrialPhase.Cancelling);
        var restarting = Guid.NewGuid();
        var restored = Journal.Reconcile(Journal.Read()!, restarting);
        Assert.Equal(TrialPhase.RollbackAwaitingRestart, restored.Phase);
        Assert.Equal(restarting, restored.Boot);
        Assert.True(Journal.OriginalRestored(armed));
    }

    [Fact]
    public void VerifiedDiscardAllowsActiveEditsAndReclaimsOnlyStagedZips()
    {
        var trial = Prepare();
        var original = trial.Members[0].OriginalPath!;
        File.WriteAllText(original, "edited after preparation");
        var marker = Path.Combine(Journal.TrialDirectory(trial.Id), "notes");
        File.WriteAllText(marker, "operator file");
        var cancelled = Journal.Transition(trial, TrialPhase.Cancelled, boot);
        Assert.Equal(TrialPhase.Cancelled, cancelled.Phase);
        Assert.Equal("edited after preparation", File.ReadAllText(original));
        Assert.Equal("operator file", File.ReadAllText(marker));
        Assert.All(trial.Members, m => Assert.False(File.Exists(Journal.Staged(trial.Id, m.ModId))));
        Assert.Equal(TrialPhase.Verified, Prepare().Phase);
    }

    [Fact]
    public void DiscardRefusesToDeleteEditedDownloadsOrPartialActivations()
    {
        var trial = Prepare();
        var path = Journal.Staged(trial.Id, "added");
        File.WriteAllText(path, "host replacement");
        Assert.Throws<IOException>(() => Journal.Transition(trial, TrialPhase.Cancelled, boot));
        Assert.Equal("host replacement", File.ReadAllText(path));
        Assert.True(File.Exists(Journal.Staged(trial.Id, "existing")));
        File.Move(path, trial.Members[1].CandidatePath!);
        Assert.Throws<IOException>(() => Journal.Transition(trial, TrialPhase.Cancelled, boot));
        Assert.Equal(TrialPhase.Verified, Journal.Read()!.Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UndoAndRollbackLeaveLaterAdditionsAndEditsActive(bool cancel)
    {
        var unrelated = Path.Combine(Directory.CreateDirectory(Active).FullName, "untouched.zip");
        File.WriteAllText(unrelated, "unselected");
        var trial = Prepare();
        var armed = Journal.Transition(trial, TrialPhase.Arming, boot);
        var runningBoot = cancel ? boot : Guid.NewGuid();
        var from = cancel ? armed : Journal.Transition(armed, TrialPhase.Accepted, runningBoot);
        File.WriteAllText(unrelated, "manual update");
        var extra = Path.Combine(Active, "new.zip");
        File.WriteAllText(extra, "manual install");
        var pending = Journal.Transition(from, cancel ? TrialPhase.Cancelling : TrialPhase.RollingBack, runningBoot);
        Assert.True(Journal.OriginalRestored(pending));
        var finished = cancel ? pending : Journal.Transition(pending, TrialPhase.Restored, Guid.NewGuid());
        Assert.Equal(cancel ? TrialPhase.Cancelled : TrialPhase.Restored, finished.Phase);
        Assert.Equal("manual install", File.ReadAllText(extra));
        Assert.Equal("manual update", File.ReadAllText(unrelated));
        Assert.DoesNotContain(Directory.EnumerateDirectories(State, "*", SearchOption.AllDirectories),
            path => Path.GetFileName(path) == "replacement");
        Assert.Equal("latest version", File.ReadAllText(armed.Members[0].OriginalPath!));
    }

    [Fact]
    public void ConflictingRollbackPreservesEverySelectedFileAndTheIntentForRecovery()
    {
        var trial = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        WriteIntent(TrialPhase.RollingBack);
        var saved = Journal.Archived(trial.Id, "existing");
        File.WriteAllText(saved, "changed by host operator");
        Assert.Throws<IOException>(() => Journal.Reconcile(Journal.Read()!, Guid.NewGuid()));
        Assert.Equal(TrialPhase.RollingBack, Journal.Read()!.Phase);
        Assert.Equal("changed by host operator", File.ReadAllText(saved));
        Assert.Equal("older version", File.ReadAllText(trial.Members[0].CandidatePath!));
        Assert.Equal("fresh install", File.ReadAllText(trial.Members[1].CandidatePath!));
    }

    [Fact]
    public void OfflineFileManagerMovesLeaveTheRecordReconcilable()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        foreach (var member in armed.Members)
            File.Move(member.CandidatePath!, Journal.Staged(armed.Id, member.ModId));
        File.Move(Journal.Archived(armed.Id, "existing"), armed.Members[0].OriginalPath!);
        var recoveryBoot = Guid.NewGuid();
        var pending = Journal.Transition(armed, TrialPhase.RollingBack, recoveryBoot);
        Assert.Equal(boot, pending.Boot);
        Assert.Equal(TrialPhase.Restored, Journal.Transition(pending, TrialPhase.Restored, recoveryBoot).Phase);
        Assert.Equal("latest version", File.ReadAllText(armed.Members[0].OriginalPath!));
    }

    [Fact]
    public async Task ANewSingleTrialOwnsRollbackEvenWhenAnOlderPlanWasKept()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, Guid.NewGuid());
        using var updater = new UpdaterService();
        var inventory = new Inventory([], Roots, [], [], folder, "1.22.7", true, 0);
        Task<UpdaterResult> Request(string action, Guid id) => updater.Execute(inventory,
            new UpdateRequest { Action = action }, id, () => Task.FromResult(true));
        var kept = await Request("status", Guid.Empty);
        Assert.Contains(Journal.TrialDirectory(accepted.Id), kept.Presentation!.Details);
        Assert.Contains("couldn’t confirm", kept.Presentation.Summary);
        Assert.Contains("rollback", kept.Actions!);

        var single = new TrialJournal(State, inventory.InRoots);
        var id = Guid.NewGuid();
        var original = armed.Members[0].CandidatePath!;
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

    [Fact]
    public void ANewTrialRetainsTheAcceptedRecordAndRejectsStaleActions()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, Guid.NewGuid());
        var next = Prepare(hasInstalledDependency: true);

        var history = Path.Combine(Journal.TrialDirectory(accepted.Id), "history.json");
        Assert.Contains("Accepted", File.ReadAllText(history), StringComparison.Ordinal);
        Assert.Equal("latest version", File.ReadAllText(Journal.Archived(accepted.Id, "existing")));
        Assert.Equal(next.Id, Journal.Read()!.Id);
        Assert.Throws<IOException>(() => Journal.Transition(accepted, TrialPhase.RollingBack, Guid.NewGuid()));
        Journal.RequireReady(next);
    }

    [Fact]
    public void ANewTrialCanReplaceTheRecordAfterFinishedFilesWereRemoved()
    {
        var finished = Journal.Transition(Prepare(), TrialPhase.Cancelled, boot);
        var previousDirectory = Journal.TrialDirectory(finished.Id);
        Directory.Delete(previousDirectory, recursive: true);

        var next = Prepare();

        Assert.Equal(next.Id, Journal.Read()!.Id);
        Assert.False(Directory.Exists(previousDirectory));
        Journal.RequireReady(next);
    }

    [Fact]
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

    [Theory]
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

    [Fact]
    public void AChangeToAnUninvolvedSearchRootBlocksActivation()
    {
        var trial = Prepare();
        var next = new ModSetJournal(State, [Active, Path.Combine(folder, "OtherMods")]);

        Assert.Throws<IOException>(() => next.Transition(trial, TrialPhase.Arming, boot));

        Assert.Equal(TrialPhase.Verified, Journal.Read()!.Phase);
        Journal.RequireReady(trial);
    }

    [Fact]
    public void ARemovalRoundTripsWithoutCandidateFieldsAndRollsBackAfterRestart()
    {
        var trial = Prepare(removal: true);
        var json = File.ReadAllText(Journal.JournalPath);
        Assert.Contains("\"SchemaVersion\": 3", json);
        Assert.Equal(trial.Members, Journal.Read()!.Members);
        var gone = Assert.Single(trial.Members, member => member.Removal);
        Assert.True(gone is { CandidateVersion: null, CandidatePath: null, CandidateHash: null, ReleaseId: 0 });
        Assert.DoesNotContain("\"CandidatePath\": null", json);

        var armed = Journal.Transition(trial, TrialPhase.Arming, boot);
        Assert.False(File.Exists(gone.OriginalPath));
        var running = Guid.NewGuid();
        var kept = Journal.Transition(armed, TrialPhase.Accepted, running);
        Assert.Equal("removed mod", File.ReadAllText(Journal.Archived(kept.Id, "gone")));
        var pending = Journal.Transition(kept, TrialPhase.RollingBack, running);
        Assert.Equal(TrialPhase.RollbackAwaitingRestart, pending.Phase);
        Assert.Equal("removed mod", File.ReadAllText(gone.OriginalPath!));
        Assert.Equal(TrialPhase.Restored, Journal.Transition(pending, TrialPhase.Restored, Guid.NewGuid()).Phase);
    }

    [Theory]
    [InlineData("CandidateHash")]
    [InlineData("CandidateVersion")]
    [InlineData("ReleaseId")]
    [InlineData("FileId")]
    [InlineData("OriginalPath")]
    [InlineData("OriginalHash")]
    [InlineData("OriginalVersion")]
    [InlineData("ModId")]
    [InlineData("Neither")]
    [InlineData("SchemaVersion")]
    [InlineData("EmptyVersion")]
    [InlineData("LongVersion")]
    [InlineData("PrereleaseUpdate")]
    public void MalformedRemovalsFailClosed(string field)
    {
        Prepare(removal: true);
        var record = JsonNode.Parse(File.ReadAllText(Journal.JournalPath))!.AsObject();
        var gone = record["Members"]![2]!.AsObject();
        switch (field)
        {
            case "EmptyVersion": gone["OriginalVersion"] = ""; break;
            case "LongVersion": gone["OriginalVersion"] = new string('1', 81); break;
            // Only a removal may carry an unstable original. An update still compares versions.
            case "PrereleaseUpdate": record["Members"]![0]!["OriginalVersion"] = "2.0.0-pre.3"; break;
            case "CandidateHash": gone[field] = new string('A', 64); break;
            case "CandidateVersion": gone[field] = "2.0.0"; break;
            case "ReleaseId" or "FileId": gone[field] = 7; break;
            case "OriginalPath": gone[field] = Path.Combine(folder, "gone.zip"); break;
            case "ModId": gone[field] = "Gone Mod"; break;
            case "SchemaVersion": record[field] = 2; break;
            case "Neither":
                foreach (var name in new[] { "OriginalPath", "OriginalHash", "OriginalVersion" }) gone.Remove(name);
                break;
            default: gone.Remove(field); break;
        }
        File.WriteAllText(Journal.JournalPath, record.ToJsonString());
        Assert.Throws<IOException>(() => Journal.Read());
    }

    [Theory]
    [InlineData("2.0.0-pre.3")]
    [InlineData("nightly-7")]
    public void ARemovalKeepsAnyInstalledVersionString(string version)
    {
        Prepare(removal: true);
        var record = JsonNode.Parse(File.ReadAllText(Journal.JournalPath))!.AsObject();
        record["Members"]![2]!["OriginalVersion"] = version;
        File.WriteAllText(Journal.JournalPath, record.ToJsonString());
        Assert.Equal(version, Journal.Read()!.Members[2].OriginalVersion);
    }

    [Fact]
    public void ASelectionWithoutRemovalsIsWrittenAsSchemaTwoForEarlierBuilds()
    {
        Prepare();
        var json = File.ReadAllText(Journal.JournalPath);
        Assert.Contains("\"SchemaVersion\": 2", json);
        // A schema 3 record without a removal, from an earlier build of this one, still loads.
        File.WriteAllText(Journal.JournalPath, json.Replace("\"SchemaVersion\": 2", "\"SchemaVersion\": 3"));
        Assert.Equal(3, Journal.Read()!.SchemaVersion);
        File.WriteAllText(Journal.JournalPath, json);
        var armed = Journal.Transition(Journal.Read()!, TrialPhase.Arming, boot);
        Assert.Equal((2, TrialPhase.Armed), (armed.SchemaVersion, armed.Phase));
        Assert.Equal(2, Journal.Read()!.SchemaVersion);
    }

    private ModSetTrial Prepare(bool hasInstalledDependency = false, bool candidateChanged = false, bool removal = false)
    {
        Directory.CreateDirectory(Active);
        var original = hasInstalledDependency ? Journal.Read()!.Members[0].CandidatePath! : Path.Combine(Active, "existing.zip");
        if (!File.Exists(original)) File.WriteAllText(original, "latest version");
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Journal.TrialDirectory(id));

        var version = hasInstalledDependency ? "3.0.0" : "1.0.0";
        var staged = Journal.Staged(id, "existing");
        var dependency = Journal.Staged(id, "added");
        var added = ModSetJournal.CandidatePath(Active, id, "added");
        File.WriteAllText(staged, hasInstalledDependency ? "later version" : "older version");
        File.WriteAllText(dependency, "fresh install");
        var members = new List<ModSetMember>
        {
            new("existing", hasInstalledDependency ? "1.0.0" : "2.0.0", original, Archive.Hash(original),
                version, ModSetJournal.CandidatePath(Active, id, "existing"), Archive.Hash(staged), 101)
        };
        if (!hasInstalledDependency)
            members.Add(new("added", null, null, null, "1.0.0", added, Archive.Hash(dependency), 102));
        if (removal)
        {
            var gone = Path.Combine(Active, "gone.zip");
            File.WriteAllText(gone, "removed mod");
            members.Add(new("gone", "1.0.0", gone, Archive.Hash(gone), null, null, null, 0));
        }
        if (candidateChanged) File.AppendAllText(staged, "changed after approval");
        return Journal.Begin(id, members, Active, boot);
    }

    private void WriteIntent(TrialPhase phase)
    {
        var pending = JsonNode.Parse(File.ReadAllText(Journal.JournalPath))!.AsObject();
        pending["Phase"] = phase.ToString();
        File.WriteAllText(Journal.JournalPath, pending.ToJsonString());
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
