using System.IO.Compression;
using Xunit;

namespace ModDbUpdater.Tests;

public sealed class ArchiveAndJournalTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("moddbupdater-tests-").FullName;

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
        Assert.Equal(rollback, store.Reconcile(store.Read()!));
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
    public void LinuxArmsAndRollsBackThroughAtomicMoves()
    {
        if (!OperatingSystem.IsLinux()) return;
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

    private (TrialJournal, Trial) MakeTrial()
    {
        var active = Directory.CreateDirectory(Path.Combine(folder, "Mods")).FullName;
        var store = new TrialJournal(Path.Combine(folder, "trials"),
            path => path == active || path.StartsWith(active + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        var id = Guid.NewGuid();
        var original = Path.Combine(active, "probe-old.zip");
        var candidate = Path.Combine(active, $"moddb-trial-{id:N}.zip");
        var staged = Path.Combine(Directory.CreateDirectory(store.TrialDirectory(id)).FullName, "candidate.zip");
        File.WriteAllText(original, "original bytes");
        File.WriteAllText(staged, "candidate bytes");
        return (store, new Trial(id, "probe", "1.0.0", "2.0.0", 1, original, Archive.Hash(original),
            candidate, Archive.Hash(staged), TrialPhase.Verified, Guid.NewGuid()));
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
