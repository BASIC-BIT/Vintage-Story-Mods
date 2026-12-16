using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace ModDbUpdater.Tests;

public sealed class ModSetActivationTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("modset-files-").FullName;
    private readonly Guid boot = Guid.NewGuid();
    private string Active => Path.Combine(folder, "Mods");
    private string State => Path.Combine(folder, "ModConfig", UpdaterService.ModId);
    private ModSetJournal Journal => new(State, [Active]);

    private ModSetTrial Prepare(int count = 2, bool downgrade = false)
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Active);
        Directory.CreateDirectory(Journal.TrialDirectory(id));
        var members = new List<ModSetMember>();
        for (var i = 0; i < count; i++)
        {
            var name = $"example{i}";
            var original = Path.Combine(Active, name + ".zip");
            var staged = Journal.Staged(id, name);
            File.WriteAllText(original, "existing " + i);
            File.WriteAllText(staged, "download " + i);
            members.Add(new ModSetMember(name, "2.0.0", original, Archive.Hash(original),
                downgrade ? "1.0.0" : "3.0.0", ModSetJournal.CandidatePath(Active, id, name), Archive.Hash(staged), i + 1));
        }
        return Journal.Begin(id, members, Active, boot);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(OperatorView.PlanLimit)]
    public void OnlySelectedZipsMoveAndUpgradesRetainOriginalsUntilKept(int count)
    {
        var subdir = Directory.CreateDirectory(Path.Combine(Active, "operator")).FullName;
        var unrelated = Path.Combine(subdir, "unrelated.bin");
        File.WriteAllText(unrelated, "not part of this update");
        // No access to unrelated bytes is needed, even with the file held exclusively on Windows.
        using var locked = new FileStream(unrelated, FileMode.Open, FileAccess.Read, FileShare.None);
        var selected = Prepare(count);
        var work = Journal.TrialDirectory(selected.Id);
        Assert.Empty(Directory.GetDirectories(work));
        Assert.Equal(count, Directory.GetFiles(work).Length);
        Assert.Equal(count, Directory.GetFiles(Active).Length);
        var armed = Journal.Transition(selected, TrialPhase.Arming, boot);
        Assert.Empty(Directory.GetFileSystemEntries(work));
        Assert.Equal(count * 2, Directory.GetFiles(Active).Length);
        foreach (var item in armed.Members)
        {
            Assert.Equal(item.CandidateHash, Archive.Hash(item.CandidatePath));
            Assert.Equal(item.OriginalHash, Archive.Hash(item.OriginalPath!));
        }
        var activeBoot = Guid.NewGuid();
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, activeBoot);
        Assert.Equal(count, Directory.GetFiles(Active).Length);
        foreach (var item in accepted.Members)
            Assert.Equal(item.OriginalHash, Archive.Hash(Journal.Archived(selected.Id, item.ModId)));
        var pending = Journal.Transition(accepted, TrialPhase.RollingBack, activeBoot);
        Assert.True(Journal.OriginalRestored(pending));
        Assert.Equal(count, Directory.GetFiles(Active).Length);
        Assert.True(File.Exists(unrelated));
        Assert.Empty(Directory.GetDirectories(work));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InterruptedKeepResumesWithoutRearchivingOrChangingUnrelatedFiles(int saved)
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var record = JsonNode.Parse(File.ReadAllText(Journal.JournalPath))!.AsObject();
        record["Phase"] = "Accepting";
        File.WriteAllText(Journal.JournalPath, record.ToJsonString());
        foreach (var item in armed.Members.Take(saved))
            File.Move(item.OriginalPath!, Journal.Archived(armed.Id, item.ModId));
        var extra = Path.Combine(Active, "extra.zip");
        File.WriteAllText(extra, "different mod");
        var kept = Journal.Reconcile(Journal.Read()!, Guid.NewGuid());
        Assert.Equal(TrialPhase.Accepted, kept.Phase);
        foreach (var item in kept.Members)
        {
            Assert.Equal(item.OriginalHash, Archive.Hash(Journal.Archived(armed.Id, item.ModId)));
            Assert.Equal(item.CandidateHash, Archive.Hash(item.CandidatePath));
        }
        Assert.Equal("different mod", File.ReadAllText(extra));
    }

    [Theory]
    [InlineData("original")]
    [InlineData("new")]
    [InlineData("destination")]
    [InlineData("archive")]
    public void AConflictOnTheLastSelectionLeavesTheFirstUntouched(string changed)
    {
        var selected = Prepare();
        var last = selected.Members.Last();
        var conflict = changed switch
        {
            "new" => Journal.Staged(selected.Id, last.ModId),
            "original" => last.OriginalPath!,
            "destination" => last.CandidatePath,
            _ => Journal.Archived(selected.Id, last.ModId)
        };
        File.WriteAllText(conflict, "different content");
        Assert.Throws<IOException>(() => Journal.Transition(selected, TrialPhase.Arming, boot));
        Assert.Equal(TrialPhase.Verified, Journal.Read()!.Phase);
        Assert.Equal("different content", File.ReadAllText(conflict));
        Assert.False(File.Exists(selected.Members[0].CandidatePath));
        Assert.True(File.Exists(selected.Members[0].OriginalPath));
        Assert.True(File.Exists(Journal.Staged(selected.Id, selected.Members[0].ModId)));
    }

    [Fact]
    public void RollbackRefusesAnOperatorReplacementBeforeMovingAnyZip()
    {
        var armed = Journal.Transition(Prepare(), TrialPhase.Arming, boot);
        var next = Guid.NewGuid();
        var accepted = Journal.Transition(armed, TrialPhase.Accepted, next);
        var changed = accepted.Members[0].CandidatePath;
        File.WriteAllText(changed, "manual edit");
        Assert.Throws<IOException>(() => Journal.Transition(accepted, TrialPhase.RollingBack, next));
        Assert.Equal(TrialPhase.Accepted, Journal.Read()!.Phase);
        Assert.Equal("manual edit", File.ReadAllText(changed));
        Assert.All(accepted.Members, item => Assert.False(File.Exists(item.OriginalPath)));
        Assert.All(accepted.Members, item => Assert.True(File.Exists(item.CandidatePath)));
    }

    [Fact]
    public void AChangedArchiveDoesNotAllowCancelToOverwriteTheOriginal()
    {
        var armed = Journal.Transition(Prepare(downgrade: true), TrialPhase.Arming, boot);
        File.WriteAllText(armed.Members[0].OriginalPath!, "operator restored file");
        Assert.Throws<IOException>(() => Journal.Transition(armed, TrialPhase.Cancelling, boot));
        Assert.Equal("operator restored file", File.ReadAllText(armed.Members[0].OriginalPath!));
        Assert.Equal(TrialPhase.Armed, Journal.Read()!.Phase);
        Assert.All(armed.Members, item => Assert.True(File.Exists(item.CandidatePath)));
    }

    [Fact]
    public void AFolderBackupFromSchemaOneCanRestoreOnlySelectedZips()
    {
        var trial = Prepare();
        var old = Directory.CreateDirectory(Path.Combine(Journal.TrialDirectory(trial.Id), "replacement")).FullName;
        var extra = Path.Combine(Active, "later.zip");
        File.WriteAllText(extra, "new mod");
        foreach (var member in trial.Members)
        {
            File.Move(member.OriginalPath!, Path.Combine(old, Path.GetFileName(member.OriginalPath!)));
            File.Copy(Journal.Staged(trial.Id, member.ModId), member.CandidatePath);
        }
        WriteLegacy(trial with { Phase = TrialPhase.Armed }, old);
        var restored = Journal.Transition(Journal.Read()!, TrialPhase.RollingBack, Guid.NewGuid());
        Assert.True(Journal.OriginalRestored(restored));
        Assert.Equal("new mod", File.ReadAllText(extra));
        Assert.True(File.Exists(Path.Combine(Journal.TrialDirectory(trial.Id), "legacy.json")));
        foreach (var item in trial.Members)
        {
            Assert.Equal(item.OriginalHash, Archive.Hash(Path.Combine(old, Path.GetFileName(item.OriginalPath!))));
            Assert.Equal(item.CandidateHash, Archive.Hash(Journal.Withdrawn(restored, item.ModId)));
            Assert.Equal(item.CandidateHash, Archive.Hash(Journal.Staged(trial.Id, item.ModId)));
        }
    }

    [Fact]
    public void CannotSubstituteAnotherModsPathInTheRecord()
    {
        var selected = Prepare();
        var edited = JsonNode.Parse(File.ReadAllText(Journal.JournalPath))!.AsObject();
        edited["Members"]![1]!["CandidatePath"] = Path.Combine(Active, "another.zip");
        File.WriteAllText(Journal.JournalPath, edited.ToJsonString());
        Assert.Throws<IOException>(() => Journal.Read());
        Assert.Throws<IOException>(() => Journal.Transition(selected, TrialPhase.Arming, boot));
        Assert.All(selected.Members, m => Assert.True(File.Exists(m.OriginalPath)));
    }

    [Fact]
    public void CapacityRefusesAnOversizedOutputWithoutWriting()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux filesystem capacity check.");
        Assert.Throws<IOException>(() => Paths.RequireCapacity(folder, [ulong.MaxValue]));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    [Fact]
    public void WindowsLockOnSecondDowngradeReversesTheFirstMoves()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows file sharing lock.");
        var trial = Prepare(downgrade: true);
        using var locked = File.OpenRead(trial.Members[^1].OriginalPath!);
        var error = Assert.Throws<IOException>(() => Journal.Transition(trial, TrialPhase.Arming, boot));
        Assert.Contains("original ZIPs are in place", error.Message);
        Assert.Equal(TrialPhase.Cancelled, Journal.Read()!.Phase);
        Assert.True(Journal.OriginalRestored(trial));
        foreach (var member in trial.Members)
        {
            Assert.Equal(member.CandidateHash, Archive.Hash(Journal.Staged(trial.Id, member.ModId)));
            Assert.Equal(member.OriginalHash, Archive.Hash(member.OriginalPath!));
        }
    }

    [Fact]
    public async Task LegacyVerifiedDownloadsUseTheNewPathsWithoutTouchingTheFolderBackup()
    {
        var trial = Prepare();
        var old = Directory.CreateDirectory(Path.Combine(Journal.TrialDirectory(trial.Id), "replacement")).FullName;
        var unrelated = Path.Combine(old, "private.txt");
        File.WriteAllText(unrelated, "keep this");
        WriteLegacy(trial, old);
        var fromOldBuild = Journal.Read()!;
        using var server = new UpdaterService();
        var inventory = new Inventory([], [Active], [], [], folder, "1.22.7", true, 0);
        var result = await server.Execute(inventory, new UpdateRequest { Action = "status" }, trial.Id, () => Task.FromResult(true));
        Assert.Contains(Journal.Archived(trial.Id, "example0"), result.RecoveryInstructions);
        Assert.DoesNotContain(old, result.RecoveryInstructions);
        var armed = Journal.Transition(fromOldBuild, TrialPhase.Arming, boot);
        Assert.Equal(2, armed.SchemaVersion);
        Assert.True(File.Exists(armed.Members[0].OriginalPath));
        Assert.True(File.Exists(armed.Members[0].CandidatePath));
        Assert.Equal("keep this", File.ReadAllText(unrelated));
        Journal.Transition(armed, TrialPhase.Cancelling, boot);
        Assert.Equal("keep this", File.ReadAllText(unrelated));
    }

    private void WriteLegacy(ModSetTrial trial, string old)
    {
        var legacy = trial with
        {
            SchemaVersion = 1,
            Evidence = new(Active, old, new(1, 2, 3), new(1, 2, 4), new(new(1, 2, 5), new string('A', 64)),
                new(new(1, 2, 6), new string('B', 64)))
        };
        var record = JsonSerializer.SerializeToNode(legacy, new JsonSerializerOptions
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        })!.AsObject();
        record.Remove("Imported");
        File.WriteAllText(Journal.JournalPath, record.ToJsonString());
    }

    [Fact]
    public void LinkedOriginalBlocksActivationWithoutMovingAnyDownloads()
    {
        var trial = Prepare();
        var original = trial.Members[1].OriginalPath!;
        var link = Path.Combine(folder, "linked.zip");
        if (OperatingSystem.IsWindows()) Assert.True(CreateHardLink(link, original, IntPtr.Zero));
        else if (OperatingSystem.IsLinux()) Assert.Equal(0, Link(original, link));
        else return;
        Assert.Throws<IOException>(() => Journal.Transition(trial, TrialPhase.Arming, boot));
        Assert.Equal(TrialPhase.Verified, Journal.Read()!.Phase);
        Assert.All(trial.Members, m => Assert.False(File.Exists(m.CandidatePath)));
        Assert.Equal(Archive.Hash(original), Archive.Hash(link));
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string original, IntPtr attributes);

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link(string original, string link);

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
