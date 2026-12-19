using System.IO.Compression;
using Xunit;

namespace BasicModManager.Tests;

public sealed class ArchiveAndJournalTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("basicmodmanager-tests-").FullName;

    [Fact]
    public void ValidArchiveUsesRootMetadataAndDependencyRequirements()
    {
        var zip = MakeZip("assets/probe/content.txt");
        var metadata = Archive.Verify(zip);
        Assert.Equal("probe", metadata.Id);
        Assert.Equal("2.0.0", metadata.Version);
        Assert.Equal("server", metadata.Side);
        Assert.Equal("1.22.7", metadata.Dependencies["game"]);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("/root")]
    [InlineData("nested/../escape")]
    [InlineData("modinfo.JSON")]
    [InlineData("C:/absolute")]
    [InlineData("nested\\escape")]
    public void UnsafeOrAmbiguousEntryIsRejected(string entry)
    {
        Assert.Throws<InvalidDataException>(() => Archive.Verify(MakeZip(entry)));
    }

    [Fact]
    public void EqualLengthCorruptionIsRejected()
    {
        var zip = MakeZip("uncompressed.txt");
        var bytes = File.ReadAllBytes(zip);
        var offset = bytes.AsSpan().IndexOf("unique archive fixture"u8);
        Assert.True(offset > 0);
        bytes[offset] ^= 1;
        File.WriteAllBytes(zip, bytes);
        Assert.Throws<InvalidDataException>(() => Archive.Verify(zip));
    }

    [Fact]
    public void JournalResumesAfterCandidateWasAlreadyMovedAndAfterOriginalWasAlreadyArchived()
    {
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        var pending = Path.Combine(Path.GetDirectoryName(store.TrialDirectory(trial.Id))!, "pending.json");
        Assert.DoesNotContain("IsInstall", File.ReadAllText(pending));
        Assert.Equal(trial, store.Read());
        File.Move(store.Staged(trial), trial.CandidatePath);
        var armed = store.Transition(trial, TrialPhase.Arming, trial.Boot);
        Assert.Equal(TrialPhase.Armed, armed.Phase);
        Assert.Equal(trial.OriginalHash, Archive.Hash(trial.OriginalPath));

        File.Move(armed.OriginalPath, store.Archived(armed));
        var accepted = store.Transition(armed, TrialPhase.Accepting, armed.Boot);
        Assert.Equal(TrialPhase.Accepted, accepted.Phase);
        Assert.Equal(trial.OriginalHash, Archive.Hash(store.Archived(trial)));

        File.Move(accepted.CandidatePath, store.Staged(accepted));
        File.Move(store.Archived(accepted), accepted.OriginalPath);
        var rollback = store.Transition(accepted, TrialPhase.RollingBack, accepted.Boot);
        Assert.Equal(TrialPhase.RollbackAwaitingRestart, rollback.Phase);
        Assert.True(store.OriginalRestored(rollback));
        Assert.Equal(rollback, store.Reconcile(store.Read()!, rollback.Boot));
    }

    [Fact]
    public void InstallCanBeAcceptedAndResumedBackToAbsence()
    {
        var (store, trial) = MakeTrial(isInstall: true);
        store.Begin(trial);
        Assert.Equal(trial, store.Read());
        Assert.True(store.OriginalRestored(trial));

        File.Move(store.Staged(trial), trial.CandidatePath);
        var acceptingBoot = Guid.NewGuid();
        var armed = store.Transition(trial, TrialPhase.Arming, trial.Boot);
        Assert.Equal(TrialPhase.Armed, armed.Phase);
        Assert.Equal(trial.Boot, armed.Boot);
        var accepted = store.Transition(armed, TrialPhase.Accepting, acceptingBoot);
        Assert.Equal(TrialPhase.Accepted, accepted.Phase);
        Assert.Equal(accepted.CandidateHash, Archive.Hash(accepted.CandidatePath));
        Assert.False(File.Exists(store.Archived(accepted)));

        File.Move(accepted.CandidatePath, store.Staged(accepted));
        var restored = store.Reconcile(accepted with { Phase = TrialPhase.RollingBack }, Guid.NewGuid());
        Assert.Equal(TrialPhase.RollbackAwaitingRestart, restored.Phase);
        Assert.Equal(acceptingBoot, restored.Boot);
        Assert.True(store.OriginalRestored(restored));
        Assert.Equal(restored.CandidateHash, Archive.Hash(store.Staged(restored)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(restored.CandidatePath)!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithdrawsNewInstallAndLeavesUnmanagedFilesInPlace(bool cancel)
    {
        Assert.SkipUnless(Paths.CanMove, "Requires a host with supported ZIP moves.");
        var (store, trial) = MakeTrial(isInstall: true);
        var unmanagedPath = Path.Combine(Path.GetDirectoryName(trial.CandidatePath)!, "unmanaged.zip");
        File.WriteAllText(unmanagedPath, "unmanaged");
        store.Begin(trial);

        var armed = store.Transition(trial, TrialPhase.Arming, trial.Boot);
        Assert.Equal(TrialPhase.Armed, armed.Phase);
        var withdrawalBoot = cancel ? trial.Boot : Guid.NewGuid();
        var withdrawn = store.Transition(armed, cancel ? TrialPhase.Cancelling : TrialPhase.RollingBack, withdrawalBoot);
        Assert.Equal(cancel ? TrialPhase.Cancelled : TrialPhase.RollbackAwaitingRestart, withdrawn.Phase);
        Assert.Equal(withdrawalBoot, withdrawn.Boot);
        Assert.True(store.OriginalRestored(withdrawn));
        Assert.Equal(trial.CandidateHash, Archive.Hash(store.Staged(withdrawn)));
        Assert.Equal("unmanaged", File.ReadAllText(unmanagedPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InstallRollbackPreservesAnUnexpectedOriginalSlotOrArchive(bool activeSlot)
    {
        var (store, trial) = MakeTrial(isInstall: true);
        store.Begin(trial);
        File.Move(store.Staged(trial), trial.CandidatePath);
        var armed = store.Transition(trial, TrialPhase.Arming, trial.Boot);
        var unmanagedPath = activeSlot ? trial.OriginalPath : store.Archived(trial);
        File.WriteAllText(unmanagedPath, "unmanaged");
        Assert.Throws<IOException>(() => store.Transition(armed, TrialPhase.RollingBack, trial.Boot));
        Assert.Equal(TrialPhase.RollingBack, store.Read()!.Phase);
        Assert.Equal("unmanaged", File.ReadAllText(unmanagedPath));
        Assert.Equal(trial.CandidateHash, Archive.Hash(trial.CandidatePath));
    }

    [Fact]
    public void VerifiedInstallCanBeDiscardedWithNoOriginal()
    {
        var (store, trial) = MakeTrial(isInstall: true);
        store.Begin(trial);
        var discarded = store.DiscardDownload(trial, trial.Boot);
        Assert.Equal(TrialPhase.Cancelled, discarded.Phase);
        Assert.True(store.OriginalRestored(discarded));
        Assert.False(File.Exists(store.Staged(discarded)));
    }

    [Fact]
    public void InstallRollbackLeavesAReplacedCandidateInPlace()
    {
        var (store, trial) = MakeTrial(isInstall: true);
        store.Begin(trial);
        File.Move(store.Staged(trial), trial.CandidatePath);
        var armed = store.Transition(trial, TrialPhase.Arming, trial.Boot);
        File.WriteAllText(trial.CandidatePath, "replacement bytes");

        Assert.Throws<IOException>(() => store.Transition(armed, TrialPhase.RollingBack, trial.Boot));
        Assert.Equal(TrialPhase.RollingBack, store.Read()!.Phase);
        Assert.Equal("replacement bytes", File.ReadAllText(trial.CandidatePath));
        Assert.False(File.Exists(store.Staged(trial)));
    }

    [Fact]
    public void ConflictingFilesArePreservedAndPendingIntentSurvives()
    {
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        File.WriteAllText(trial.CandidatePath, "external");
        Assert.Throws<IOException>(() => store.Transition(trial, TrialPhase.Arming, trial.Boot));
        Assert.Equal(TrialPhase.Arming, store.Read()!.Phase);
        Assert.Equal("external", File.ReadAllText(trial.CandidatePath));
        Assert.Equal(trial.CandidateHash, Archive.Hash(store.Staged(trial)));
        Assert.Equal(trial.OriginalHash, Archive.Hash(trial.OriginalPath));
    }

    [Fact]
    public void ChangedOriginalBlocksWithdrawalDuringRollback()
    {
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        File.Move(store.Staged(trial), trial.CandidatePath);
        var armed = store.Transition(trial, TrialPhase.Arming, trial.Boot);
        File.WriteAllText(armed.OriginalPath, "changed");
        Assert.Throws<IOException>(() => store.Transition(armed, TrialPhase.RollingBack, armed.Boot));
        Assert.Equal(TrialPhase.RollingBack, store.Read()!.Phase);
        Assert.Equal(trial.CandidateHash, Archive.Hash(trial.CandidatePath));
        Assert.Equal("changed", File.ReadAllText(trial.OriginalPath));
    }

    [Fact]
    public void ArmsAndRollsBackThroughAtomicMoves()
    {
        Assert.SkipUnless(Paths.CanMove, "Requires a host with supported ZIP moves.");
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        trial = store.Transition(trial, TrialPhase.Arming, trial.Boot);
        Assert.True(File.Exists(trial.CandidatePath));
        Assert.True(File.Exists(trial.OriginalPath));
        trial = store.Transition(trial, TrialPhase.Accepting, trial.Boot);
        Assert.False(File.Exists(trial.OriginalPath));
        trial = store.Transition(trial, TrialPhase.RollingBack, trial.Boot);
        Assert.True(store.OriginalRestored(trial));
        Assert.Equal(trial.CandidateHash, Archive.Hash(store.Staged(trial)));
    }

    [Fact]
    public void InterruptedArmFoundInANewBootBeforeTheMoveIsCancelled()
    {
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        var restarted = Guid.NewGuid();
        var resumed = store.Reconcile(trial with { Phase = TrialPhase.Arming }, restarted);
        Assert.Equal(TrialPhase.Cancelled, resumed.Phase);
        Assert.Equal(restarted, resumed.Boot);
        Assert.Equal(resumed, store.Read());
        Assert.True(store.OriginalRestored(resumed));
        Assert.Equal(trial.CandidateHash, Archive.Hash(store.Staged(resumed)));
    }

    [Fact]
    public void InterruptedArmFoundInANewBootAfterTheMoveIsWithdrawnAndNeedsARestart()
    {
        Assert.SkipUnless(Paths.CanMove, "Requires a host with supported ZIP moves.");
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        File.Move(store.Staged(trial), trial.CandidatePath);
        var restarted = Guid.NewGuid();
        var resumed = store.Reconcile(trial with { Phase = TrialPhase.Arming }, restarted);
        Assert.Equal(TrialPhase.RollbackAwaitingRestart, resumed.Phase);
        Assert.Equal(restarted, resumed.Boot);
        Assert.True(store.OriginalRestored(resumed));
        Assert.Equal(trial.CandidateHash, Archive.Hash(store.Staged(resumed)));
    }

    [Fact]
    public void ResumingAnInterruptedArmInTheSameBootWithdrawsIt()
    {
        Assert.SkipUnless(Paths.CanMove, "Requires a host with supported ZIP moves.");
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        File.Move(store.Staged(trial), trial.CandidatePath);
        var resumed = store.Reconcile(trial with { Phase = TrialPhase.Arming }, trial.Boot);
        Assert.Equal(TrialPhase.Cancelled, resumed.Phase);
        Assert.True(store.OriginalRestored(resumed));
        Assert.Equal(trial.CandidateHash, Archive.Hash(store.Staged(resumed)));
    }

    [Fact]
    public void WithdrawingAnInterruptedArmLeavesAChangedCandidateInPlace()
    {
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        File.Move(store.Staged(trial), trial.CandidatePath);
        File.WriteAllText(trial.CandidatePath, "replacement bytes");
        Assert.Throws<IOException>(() => store.Reconcile(trial with { Phase = TrialPhase.Arming }, Guid.NewGuid()));
        Assert.Equal(TrialPhase.Cancelling, store.Read()!.Phase);
        Assert.Equal("replacement bytes", File.ReadAllText(trial.CandidatePath));
        Assert.False(File.Exists(store.Staged(trial)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupObserveWithdrawsAnInterruptedArmInsteadOfCompletingIt(bool moved)
    {
        Assert.SkipUnless(Paths.CanMove, "Requires a host with supported ZIP moves.");
        var (journal, trial) = MakeTrial();
        journal.Begin(trial);
        File.WriteAllText(trial.CandidatePath, "external");
        Assert.Throws<IOException>(() => journal.Transition(trial, TrialPhase.Arming, trial.Boot));
        File.Delete(trial.CandidatePath);
        if (moved) File.Move(journal.Staged(trial), trial.CandidatePath);
        using var updater = new UpdaterService();

        var result = await updater.Execute(RuntimeInventory(trial, []), new UpdateRequest { Action = "observe" }, Guid.Empty, () => Task.FromResult(true));
        var after = journal.Read()!;
        Assert.Equal(moved ? TrialPhase.RollbackAwaitingRestart : TrialPhase.Cancelled, after.Phase);
        Assert.False(File.Exists(trial.CandidatePath));
        Assert.True(journal.OriginalRestored(after));
        Assert.DoesNotContain("arm", result.Actions ?? []);
    }

    [Fact]
    public void ResumeCancellationRequiresRestartIfCandidateWasStillActiveAtBoot()
    {
        Assert.SkipUnless(Paths.CanMove, "Requires a host with supported ZIP moves.");
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        var armed = store.Transition(trial, TrialPhase.Arming, trial.Boot);
        var restarted = Guid.NewGuid();
        var resumed = store.Reconcile(armed with { Phase = TrialPhase.Cancelling }, restarted);
        Assert.Equal(TrialPhase.RollbackAwaitingRestart, resumed.Phase);
        Assert.Equal(restarted, resumed.Boot);
        Assert.True(store.OriginalRestored(resumed));
    }

    [Theory]
    [InlineData("moddb-update", true)]
    [InlineData("moddb-trial", true)]
    [InlineData("moddb-other", false)]
    public void CurrentAndLegacyZipNamesMustMatchTheRecordedId(string prefix, bool validPrefix)
    {
        var (store, trial) = MakeTrial();
        var root = Path.GetDirectoryName(trial.OriginalPath)!;
        var mismatched = trial with { CandidatePath = Path.Combine(root, $"{prefix}-{Guid.NewGuid():N}.zip") };
        Assert.Throws<IOException>(() => store.Begin(mismatched));
        var exact = trial with { CandidatePath = Path.Combine(root, $"{prefix}-{trial.Id:N}.zip") };
        if (!validPrefix)
        {
            Assert.Throws<IOException>(() => store.Begin(exact));
            return;
        }

        store.Begin(exact);
        Assert.Equal(exact, store.Read());
        Assert.Equal(exact.CandidatePath, store.DiscardDownload(exact, exact.Boot).CandidatePath);
    }

    [Fact]
    public void RemovingACompletedTrialDirectoryDoesNotPreventAnotherTrial()
    {
        var (store, trial) = MakeTrial();
        store.Begin(trial);
        store.Transition(trial, TrialPhase.Cancelled, trial.Boot);
        Directory.Move(store.TrialDirectory(trial.Id), Path.Combine(folder, "outside"));
        var newId = Guid.NewGuid();
        var next = trial with
        {
            Id = newId,
            CandidatePath = Path.Combine(Path.GetDirectoryName(trial.CandidatePath)!, $"moddb-trial-{newId:N}.zip")
        };
        Directory.CreateDirectory(store.TrialDirectory(newId));
        File.Copy(Path.Combine(folder, "outside", "candidate.zip"), store.Staged(next));
        store.Begin(next);
        Assert.Equal(next, store.Read());
    }

    [Fact]
    public void AtomicRenameRefusesToOverwriteAnExistingFile()
    {
        Assert.SkipUnless(Paths.CanMove, "Requires a host with supported ZIP moves.");
        var source = Path.Combine(folder, "first");
        var target = Path.Combine(folder, "second");
        File.WriteAllText(source, "first");
        File.WriteAllText(target, "second");
        Assert.Throws<IOException>(() => Paths.MoveNoReplace(source, target));
        Assert.Equal("first", File.ReadAllText(source));
        Assert.Equal("second", File.ReadAllText(target));
    }

    [Fact]
    public void TrialStatusUsesTheOnlyRunningCopyAndWithholdsAcceptanceOnAmbiguity()
    {
        var (journal, trial) = MakeTrial();
        trial = trial with { Phase = TrialPhase.Armed };
        var old = InstalledCopy(trial, trial.OriginalVersion, trial.OriginalPath, false);
        var updated = InstalledCopy(trial, trial.CandidateVersion, trial.CandidatePath, true);
        var inventory = RuntimeInventory(trial, [old, updated]);
        using var updater = new UpdaterService();

        var confirmed = updater.Status(inventory, journal, trial);
        Assert.Equal("New version loaded", confirmed.Presentation!.Heading);
        Assert.Contains("expected ZIP loaded", confirmed.Text);
        Assert.Contains("duplicate ID warning for probe", confirmed.Presentation!.Summary);
        Assert.Contains("accept", confirmed.Actions!);

        var ambiguous = updater.Status(inventory with { Mods = [old with { Ready = true }, updated] }, journal, trial);
        Assert.Contains("did not confirm", ambiguous.Text);
        Assert.DoesNotContain("duplicate ID warning", ambiguous.Presentation!.Summary);
        Assert.Contains(trial.CandidatePath, ambiguous.Text);
        Assert.DoesNotContain("accept", ambiguous.Actions!);
    }

    [Theory]
    [InlineData(false, "1.0.0")]
    [InlineData(true, "Not installed")]
    public void RecoveryStepsAndRollbackDescribeTheDestination(bool install, string destination)
    {
        var (journal, trial) = MakeTrial(install);
        using var updater = new UpdaterService();
        var inventory = RuntimeInventory(trial, []);
        var status = updater.Status(inventory, journal, trial with { Phase = TrialPhase.Accepted });
        Assert.Contains("couldn’t confirm", status.Presentation!.Summary);
        var changes = status.Presentation.RollbackChanges;
        Assert.Contains($"2.0.0 → {destination}", changes);
        var recovery = status.RecoveryInstructions;
        Assert.Contains(trial.CandidatePath, recovery);
        Assert.Contains(journal.Staged(trial), recovery);
        Assert.Equal(!install, recovery.Contains(journal.Archived(trial), StringComparison.Ordinal));
        Assert.True(recovery.IndexOf("Restore the backup", StringComparison.Ordinal) <
            recovery.IndexOf("Then start the server", StringComparison.Ordinal));
        var restoring = updater.Status(inventory, journal, trial with { Phase = TrialPhase.RollbackAwaitingRestart });
        Assert.Equal(changes, restoring.Presentation!.Context);
        var restored = updater.Status(inventory, journal, trial with { Phase = TrialPhase.Restored });
        Assert.Contains($"2.0.0 → {destination}", restored.Text);
        Assert.DoesNotContain($"{destination} → 2.0.0", restored.Text);
        Assert.StartsWith(restored.Presentation!.Heading, restored.Text);
        var cancelled = updater.Status(inventory, journal, trial with { Phase = TrialPhase.Cancelled });
        Assert.DoesNotContain("→ 2.0.0", cancelled.Text);
    }

    [Theory]
    [InlineData(nameof(TrialPhase.Accepted), true)]
    [InlineData(nameof(TrialPhase.RollbackAwaitingRestart), true)]
    [InlineData(nameof(TrialPhase.Restored), false)]
    [InlineData(nameof(TrialPhase.RecoveryClosed), false)]
    public void TheRestoredVersionNoteEndsWithTheRollback(string phase, bool shown)
    {
        var (journal, trial) = MakeTrial();
        using var updater = new UpdaterService();
        var inventory = RuntimeInventory(trial, []) with { Disabled = ["probe@2.0.0"] };
        var status = updater.Status(inventory, journal, trial with { Phase = Enum.Parse<TrialPhase>(phase) });
        Assert.Equal(shown, status.Presentation!.RollbackChanges.Contains("The restored 1.0.0 will load.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifiedDownloadCanBeDiscardedWithoutAnAtomicMove()
    {
        var (journal, trial) = MakeTrial();
        journal.Begin(trial);
        var inventory = RuntimeInventory(trial, []);
        using var updater = new UpdaterService();
        var result = await updater.Execute(inventory, new UpdateRequest { Action = "discard" }, trial.Id, () => Task.FromResult(true));
        Assert.Contains("Changes cancelled", result.Text);
        Assert.Equal(TrialPhase.Cancelled, journal.Read()!.Phase);
        Assert.False(File.Exists(journal.Staged(trial)));
        Assert.True(File.Exists(trial.OriginalPath));
        Assert.DoesNotContain(trial.CandidatePath, result.Text);
    }

    [Fact]
    public async Task LinuxCanReadRecoveryStatusThroughLinkedDataParent()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux symbolic link setup.");
        var (journal, trial) = MakeTrial();
        journal.Begin(trial);
        var real = Directory.CreateDirectory(Path.Combine(folder, "real")).FullName;
        var alias = Path.Combine(folder, "alias");
        Directory.Move(Path.Combine(folder, "ModConfig"), Path.Combine(real, "ModConfig"));
        Directory.CreateSymbolicLink(alias, real);

        var inventory = RuntimeInventory(trial, []) with { DataPath = alias };
        using var updater = new UpdaterService();
        var info = await updater.Execute(inventory, new UpdateRequest { Action = "status" }, trial.Id, () => Task.FromResult(true));
        Assert.Contains(trial.CandidatePath, info.Text);
        await Assert.ThrowsAsync<IOException>(() =>
            updater.Execute(inventory, new UpdateRequest { Action = "discard" }, trial.Id, () => Task.FromResult(true)));
    }

    [Fact]
    public void UnreadableArchiveErrorNamesTheOffendingPath()
    {
        var path = Path.Combine(folder, "unrelated-backup.zip");
        File.WriteAllText(path, "invalid ZIP");
        var error = Assert.Throws<InvalidOperationException>(() => UpdaterService.ReadArchiveMetadata(path));
        Assert.Contains(path, error.Message);
    }

    [Fact]
    public void CandidateMustSatisfyDirectAndReverseDependencies()
    {
        var (_, trial) = MakeTrial();
        var installed = InstalledCopy(trial, trial.OriginalVersion, trial.OriginalPath, true);
        var dependent = new Installed("consumer", "Consumer", "1.0.0", "server", "",
            [new(trial.ModId, "3.0.0")], true);
        var inventory = RuntimeInventory(trial, [installed, dependent]);
        var direct = new Package(trial.ModId, trial.CandidateVersion, "server", new() { ["absent"] = "1.0.0" });
        UpdaterResult Check(Package manifest) => Assert.IsType<UpdaterResult>(UpdaterService.CheckPackage(inventory,
            new(trial.ModId, trial.CandidateVersion, trial.ReleaseId, trial.CandidateHash, manifest), false));
        var missing = Check(direct);
        Assert.Contains("absent  ·  Missing  ·  Needs 1.0.0 or newer", missing.Text);
        Assert.Equal("absent", missing.Presentation!.LookupId);
        var newerGame = direct with { Dependencies = new() { ["game"] = "1.23.0" } };
        Assert.Contains("Vintage Story  ·  Running 1.22.7  ·  Needs 1.23.0", Check(newerGame).Text);
        var reverse = direct with { Dependencies = new() { ["game"] = "1.22.7" } };
        Assert.Contains("Required by consumer", Check(reverse).Text);
    }

    [Fact]
    public void NewInstallRejectsAProviderZipThatDiffersFromTheRunningVersion()
    {
        var path = MakeZip("assets/probe/content.txt");
        var provider = new Installed("probe", "Probe", "2.0.0", "server", path, [], true);
        var inventory = new Inventory([provider], [folder], [], [], folder, "1.22.7", true, 0);
        var package = new Package("example", "1.0.0", "server", new() { ["probe"] = "2.0.0" });
        var candidate = new VerifiedCandidate("example", "1.0.0", 1, new string('B', 64), package);
        Assert.Null(UpdaterService.CheckPackage(inventory, candidate, true));

        var changed = inventory with { Mods = [provider with { Version = "3.0.0" }] };
        var error = Assert.Throws<InvalidOperationException>(() =>
            UpdaterService.CheckPackage(changed, candidate, true));
        Assert.Contains(path, error.Message);
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosingRecoveryRequiresTheExactRestoredOriginal(bool originalMatches)
    {
        var (journal, trial) = MakeTrial();
        journal.Begin(trial);
        trial = journal.Transition(trial, TrialPhase.RollbackAwaitingRestart, trial.Boot);
        if (!originalMatches) File.WriteAllText(trial.OriginalPath, "external change");
        using var updater = new UpdaterService();
        var inventory = RuntimeInventory(trial, []);
        Task<UpdaterResult> Close() => updater.Execute(inventory, new UpdateRequest { Action = "close-recovery" }, trial.Id, () => Task.FromResult(true));

        if (originalMatches)
        {
            Assert.Contains("Recovery closed", (await Close()).Text);
            Assert.Equal(TrialPhase.RecoveryClosed, journal.Read()!.Phase);
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(Close);
            Assert.Equal(TrialPhase.RollbackAwaitingRestart, journal.Read()!.Phase);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecreatesMissingTrialDirectoryDuringAcceptanceOrRollback(bool accept)
    {
        Assert.SkipUnless(Paths.CanMove, "Requires a host with supported ZIP moves.");
        var (journal, trial) = MakeTrial();
        journal.Begin(trial);
        var armed = journal.Transition(trial, TrialPhase.Arming, trial.Boot);
        Directory.Delete(journal.TrialDirectory(armed.Id));
        var result = journal.Transition(armed,
            accept ? TrialPhase.Accepting : TrialPhase.RollingBack, Guid.NewGuid());

        Assert.Equal(accept ? TrialPhase.Accepted : TrialPhase.RollbackAwaitingRestart, result.Phase);
        if (accept)
            Assert.Equal(armed.OriginalHash, Archive.Hash(journal.Archived(armed)));
        else
            Assert.True(journal.OriginalRestored(result));
    }

    [Fact]
    public async Task ChangedRootsPreserveReadableRecoveryPathsWithoutMovingFiles()
    {
        var (journal, trial) = MakeTrial();
        journal.Begin(trial);
        File.Move(journal.Staged(trial), trial.CandidatePath);
        var armed = journal.Transition(trial, TrialPhase.Arming, trial.Boot);
        var newRoot = Path.Combine(folder, "DifferentMods");
        var inventory = RuntimeInventory(trial, []) with { Roots = [newRoot] };
        using var updater = new UpdaterService();

        var status = await updater.Execute(inventory, new UpdateRequest { Action = "status" }, armed.Id, () => Task.FromResult(true));
        var rollback = await updater.Execute(inventory, new UpdateRequest { Action = "rollback" }, armed.Id, () => Task.FromResult(true));
        Assert.Contains(armed.OriginalPath, status.Text);
        Assert.Contains(armed.CandidatePath, status.Text);
        Assert.Contains(newRoot, status.Text);
        Assert.Null(status.Actions);
        Assert.Equal(status, rollback);
        Assert.Equal(TrialPhase.Armed, journal.Read()!.Phase);
        Assert.True(File.Exists(armed.CandidatePath));
    }

    private Inventory RuntimeInventory(Trial trial, Installed[] mods) =>
        new(mods, [Path.GetDirectoryName(trial.OriginalPath)!], [], [], folder, "1.22.7", true, 0);

    private static Installed InstalledCopy(Trial trial, string version, string path, bool ready) =>
        new(trial.ModId, "Probe", version, "server", path, [], ready);

    private string MakeZip(string entry)
    {
        var name = Path.Combine(folder, "fixture.zip");
        using var zip = ZipFile.Open(name, ZipArchiveMode.Create);
        using (var meta = new StreamWriter(zip.CreateEntry("modinfo.json").Open()))
            meta.Write("""{"modid":"probe","version":"2.0.0","side":"server","dependencies":{"game":"1.22.7"}}""");
        using var data = new StreamWriter(zip.CreateEntry(entry, CompressionLevel.NoCompression).Open());
        data.Write("unique archive fixture");
        return name;
    }

    private (TrialJournal, Trial) MakeTrial(bool isInstall = false)
    {
        var active = Directory.CreateDirectory(Path.Combine(folder, "Mods")).FullName;
        var store = new TrialJournal(Path.Combine(folder, "ModConfig", "basicmodmanager"),
            path => path == active || path.StartsWith(active + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        var id = Guid.NewGuid();
        var original = isInstall ? TrialJournal.InstallOriginalPath(active, id) : Path.Combine(active, "probe-old.zip");
        var candidate = TrialJournal.UpdatePath(active, id);
        var staged = Path.Combine(Directory.CreateDirectory(store.TrialDirectory(id)).FullName, "candidate.zip");
        if (!isInstall) File.WriteAllText(original, "original bytes");
        File.WriteAllText(staged, "candidate bytes");
        return (store, new Trial(id, "probe", isInstall ? "" : "1.0.0", "2.0.0", 1, original,
            isInstall ? "" : Archive.Hash(original), candidate, Archive.Hash(staged), TrialPhase.Verified,
            Guid.NewGuid(), IsInstall: isInstall));
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
