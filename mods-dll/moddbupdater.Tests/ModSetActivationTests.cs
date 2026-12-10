using System.Runtime.InteropServices;
using Xunit;

namespace ModDbUpdater.Tests;

public sealed class ModSetActivationTests : IDisposable
{
    public static bool IsLinux => OperatingSystem.IsLinux();
    public static bool IsUnprivilegedLinux => IsLinux && GetEffectiveUserId() != 0;

    private readonly string folder = Directory.CreateTempSubdirectory("modset-activation-").FullName;
    private string Active => Path.Combine(folder, "live", "Mods");
    private string Other => Path.Combine(folder, "updater", "other");
    private string[] Roots => [Active];
    private string Current => Path.Combine(Active, "existing.zip");

    [Fact(SkipWhen = nameof(IsLinux), Skip = "This test checks the unsupported-host path.")]
    public void UnsupportedHostRefusesPreparationBeforeCreatingAReplacement()
    {
        Assert.Throws<PlatformNotSupportedException>(() => ModSetActivation.Prepare(
            Active, Other, Roots, new Dictionary<string, ModSetCandidate>(), new Dictionary<string, string>()));
        Assert.False(Directory.Exists(Other));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void InterruptedExchangeAndRollbackReconcileWholeTrees()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(Path.Combine(Active, "unrelated", "empty"));
        File.WriteAllText(Path.Combine(Active, "unrelated", "notes.txt"), "retain me");
        var retainedMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(Path.Combine(Active, "unrelated", "notes.txt"), retainedMode);
        var retainedTime = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(Active, "unrelated", "notes.txt"), retainedTime);
        Directory.SetLastWriteTimeUtc(Path.Combine(Active, "unrelated"), retainedTime);
        var evidence = Prepare(retainedTime);
        Assert.Equal(new[] { Active }, Directory.GetFileSystemEntries(Path.GetDirectoryName(Active)!));
        Assert.Equal(new[] { Other }, Directory.GetFileSystemEntries(Path.GetDirectoryName(Other)!));
        Assert.Equal(ModSetState.Original, ModSetActivation.Inspect(evidence, Roots));
        Assert.Equal("old", File.ReadAllText(Current));
        Assert.False(File.Exists(Path.Combine(Active, "installed.zip")));

        // The exchange completed, but the process stopped before the journal recorded it.
        Paths.ExchangeDirectories(Active, Other);
        Assert.Equal(ModSetState.Activated, ModSetActivation.Activate(evidence, Roots));
        Assert.Equal("updated", File.ReadAllText(Current));
        Assert.Equal("added", File.ReadAllText(Path.Combine(Active, "installed.zip")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Other, "existing.zip")));
        Assert.Equal("retain me", File.ReadAllText(Path.Combine(Active, "unrelated", "notes.txt")));
        Assert.True(Directory.Exists(Path.Combine(Active, "unrelated", "empty")));
        Assert.Equal(retainedMode, File.GetUnixFileMode(Path.Combine(Active, "unrelated", "notes.txt")));
        Assert.Equal(retainedTime, File.GetLastWriteTimeUtc(Path.Combine(Active, "unrelated", "notes.txt")));
        Assert.Equal(retainedTime, Directory.GetLastWriteTimeUtc(Path.Combine(Active, "unrelated")));
        Assert.Equal(retainedTime, Directory.GetLastWriteTimeUtc(Active));

        Paths.ExchangeDirectories(Active, Other);
        Assert.Equal(ModSetState.Original, ModSetActivation.Rollback(evidence, Roots));
        Assert.Equal("old", File.ReadAllText(Current));
        Assert.False(File.Exists(Path.Combine(Active, "installed.zip")));

        Assert.Equal(ModSetState.Activated, ModSetActivation.Activate(evidence, Roots));
        Assert.Equal(ModSetState.Original, ModSetActivation.Rollback(evidence, Roots));
        Assert.Equal("old", File.ReadAllText(Current));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void ChangedTreesAreLeftInPlace()
    {
        var evidence = Prepare();
        Assert.Equal(ModSetState.Activated, ModSetActivation.Activate(evidence, Roots));
        File.WriteAllText(Path.Combine(Other, "existing.zip"), "external change");

        Assert.Throws<IOException>(() => ModSetActivation.Rollback(evidence, Roots));

        Assert.Equal("updated", File.ReadAllText(Current));
        Assert.Equal("external change", File.ReadAllText(Path.Combine(Other, "existing.zip")));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void SameFilesUnderAReplacedRootAreInsufficientEvidence()
    {
        var evidence = Prepare();
        Directory.Move(Active, Active + "-moved");
        Directory.CreateDirectory(Active);
        File.Copy(Path.Combine(Active + "-moved", "existing.zip"), Current);

        Assert.Throws<IOException>(() => ModSetActivation.Activate(evidence, Roots));
        Assert.Equal("old", File.ReadAllText(Current));
        Assert.Equal("updated", File.ReadAllText(Path.Combine(Other, "existing.zip")));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void ChangedSearchRootsBlockExchange()
    {
        var evidence = Prepare();

        Assert.Throws<IOException>(() => ModSetActivation.Activate(evidence, [Active, Other]));
        Assert.Throws<IOException>(() => ModSetActivation.Activate(evidence, [Active, Path.Combine(Active, "nested")]));
        Assert.Equal(ModSetState.Original, ModSetActivation.Inspect(evidence, Roots));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void SymlinksAndHardLinksAreIneligible()
    {
        Directory.CreateDirectory(Active);
        File.WriteAllText(Current, "old");
        var extra = Path.Combine(Active, "unsafe");
        File.CreateSymbolicLink(extra, Current);
        Assert.Throws<IOException>(() => Prepare());
        File.Delete(extra);

        Assert.Equal(0, Link(Current, extra));
        Assert.Throws<IOException>(() => Prepare());
        Assert.False(Directory.Exists(Other));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void UnreviewedOriginalOrCandidateBytesBlockPreparation()
    {
        Directory.CreateDirectory(Active);
        File.WriteAllText(Current, "old");
        Directory.CreateDirectory(Path.GetDirectoryName(Other)!);
        var candidate = Path.Combine(folder, "updated.zip");
        File.WriteAllText(candidate, "updated");
        var replacements = new Dictionary<string, ModSetCandidate> { ["existing.zip"] = new(candidate, Archive.Hash(candidate)) };
        var removals = new Dictionary<string, string> { ["existing.zip"] = Archive.Hash(Current) };
        File.WriteAllText(candidate, "changed");
        Assert.Throws<IOException>(() => ModSetActivation.Prepare(Active, Other, Roots, replacements, removals));
        Assert.False(Directory.Exists(Other));

        replacements["existing.zip"] = new(candidate, Archive.Hash(candidate));
        File.WriteAllText(Current, "different original");
        Assert.Throws<IOException>(() => ModSetActivation.Prepare(Active, Other, Roots, replacements, removals));
        Assert.False(Directory.Exists(Other));
    }

    [Fact(SkipUnless = nameof(IsUnprivilegedLinux), Skip = "This test requires unprivileged Linux directory permissions.")]
    public void ProbeFailureLeavesNoReplacementOrScratchDirectories()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var parent = Path.GetDirectoryName(Other)!;
        Directory.CreateDirectory(parent);
        var savedMode = File.GetUnixFileMode(parent);
        File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var error = Assert.Throws<IOException>(() => Prepare());
            Assert.Contains("probe failed", error.Message);
            Assert.Equal(new[] { Active }, Directory.GetFileSystemEntries(Path.GetDirectoryName(Active)!));
            Assert.Empty(Directory.GetFileSystemEntries(parent));
            Assert.Equal("old", File.ReadAllText(Current));
        }
        finally
        {
            File.SetUnixFileMode(parent, savedMode);
        }
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Capacity uses the Linux staging filesystem.")]
    public void CapacityRefusesAnOversizedOutputWithoutWriting()
    {
        var error = Assert.Throws<IOException>(() => ModSetActivation.RequireCapacity(folder, [1, ulong.MaxValue]));
        Assert.Contains("Insufficient staging space", error.Message);
        Assert.Contains(folder, error.Message);
        Assert.Contains("bytes are available", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(folder));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void FailedCopyRemovesOnlyTheUnpublishedReplacement()
    {
        Directory.CreateDirectory(Active);
        File.WriteAllText(Current, "old");
        var replacementParent = Path.GetDirectoryName(Other)!;
        Directory.CreateDirectory(replacementParent);
        var unrelated = Path.Combine(replacementParent, "retain.txt");
        File.WriteAllText(unrelated, "retain");
        var candidate = Path.Combine(folder, "updated.zip");
        File.WriteAllText(candidate, "updated");
        var selected = new ModSetCandidate(candidate, Archive.Hash(candidate));
        var oversizedName = new string('z', 512) + ".zip";

        Assert.ThrowsAny<IOException>(() => ModSetActivation.Prepare(Active, Other, Roots,
            new Dictionary<string, ModSetCandidate> { ["existing.zip"] = selected, [oversizedName] = selected },
            new Dictionary<string, string> { ["existing.zip"] = Archive.Hash(Current) }));

        Assert.False(Directory.Exists(Other));
        Assert.Equal(new[] { unrelated }, Directory.GetFileSystemEntries(replacementParent));
        Assert.Equal("retain", File.ReadAllText(unrelated));
        Assert.Equal("old", File.ReadAllText(Current));
        Assert.Equal("updated", File.ReadAllText(candidate));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void DiscardPreparedRemovesAnIntactUnpublishedReplacementOnly()
    {
        var evidence = Prepare();

        ModSetActivation.DiscardPrepared(evidence, Roots);

        Assert.False(Directory.Exists(Other));
        Assert.Equal("old", File.ReadAllText(Current));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void DiscardPreparedPreservesReplacementWithUnexpectedFiles()
    {
        var evidence = Prepare();
        File.WriteAllText(Path.Combine(Other, "unrelated.txt"), "preserve");

        Assert.Throws<IOException>(() => ModSetActivation.DiscardPrepared(evidence, Roots));

        Assert.Equal("preserve", File.ReadAllText(Path.Combine(Other, "unrelated.txt")));
        Assert.Equal("updated", File.ReadAllText(Path.Combine(Other, "existing.zip")));
        Assert.Equal("old", File.ReadAllText(Current));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void DiscardUnexchangedAllowsUnrelatedChangesUnderTheOriginalRoot()
    {
        var evidence = Prepare();
        var change = Path.Combine(Active, "added-after-preparation.txt");
        File.WriteAllText(change, "keep me");

        ModSetActivation.DiscardUnexchanged(evidence, Roots);

        Assert.False(Directory.Exists(Other));
        Assert.Equal("keep me", File.ReadAllText(change));
        Assert.Equal("old", File.ReadAllText(Current));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void DiscardUnexchangedPreservesBothTreesIfTheActiveRootMoved()
    {
        var evidence = Prepare();
        Directory.Move(Active, Active + "-saved");
        Directory.CreateDirectory(Active);
        File.WriteAllText(Current, "new active root");

        Assert.Throws<IOException>(() => ModSetActivation.DiscardUnexchanged(evidence, Roots));

        Assert.Equal("new active root", File.ReadAllText(Current));
        Assert.Equal("updated", File.ReadAllText(Path.Combine(Other, "existing.zip")));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void DiscardUnexchangedPreservesTheChangedReplacement()
    {
        var evidence = Prepare();
        var change = Path.Combine(Other, "added-after-preparation.txt");
        File.WriteAllText(change, "keep me");

        Assert.Throws<IOException>(() => ModSetActivation.DiscardUnexchanged(evidence, Roots));

        Assert.Equal("keep me", File.ReadAllText(change));
        Assert.Equal("old", File.ReadAllText(Current));
    }

    [Theory(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    [InlineData(false)]
    [InlineData(true)]
    public void RollbackPreservesAnUnrelatedFileFromTheCandidateTree(bool alreadyRestored)
    {
        var evidence = Prepare();
        Assert.Equal(ModSetState.Activated, ModSetActivation.Activate(evidence, Roots));
        const string unrelated = "notes-from-the-trial.txt";
        File.WriteAllText(Path.Combine(Active, unrelated), "keep me");
        if (alreadyRestored)
            Paths.ExchangeDirectories(Active, Other);

        var (rollback, state) = ModSetActivation.SnapshotRollback(evidence, Roots);

        Assert.Equal(alreadyRestored ? ModSetState.Original : ModSetState.Activated, state);
        Assert.Equal(alreadyRestored, ModSetActivation.IsOriginalActive(evidence, Roots));
        Assert.Equal(evidence.Original, rollback.Original);
        Assert.Equal(evidence.Replacement.Identity, rollback.Replacement.Identity);
        Assert.NotEqual(evidence.Replacement.Hash, rollback.Replacement.Hash);
        Assert.Equal(alreadyRestored ? ModSetState.Original : ModSetState.Activated, ModSetActivation.Inspect(rollback, Roots));
        Assert.Equal(ModSetState.Original, ModSetActivation.Rollback(rollback, Roots));
        Assert.Equal("old", File.ReadAllText(Current));
        Assert.False(File.Exists(Path.Combine(Active, unrelated)));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(Other, unrelated)));
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Mod-set exchange uses Linux filesystem calls.")]
    public void RollbackSnapshotRejectsAChangedOriginal()
    {
        var evidence = Prepare();
        Assert.Equal(ModSetState.Activated, ModSetActivation.Activate(evidence, Roots));
        File.WriteAllText(Path.Combine(Other, "existing.zip"), "changed original");

        Assert.Throws<IOException>(() => ModSetActivation.SnapshotRollback(evidence, Roots));

        Assert.Equal("updated", File.ReadAllText(Current));
        Assert.Equal("changed original", File.ReadAllText(Path.Combine(Other, "existing.zip")));
    }

    private ModSetEvidence Prepare(DateTime? rootModifiedUtc = null)
    {
        Directory.CreateDirectory(Active);
        Directory.CreateDirectory(Path.GetDirectoryName(Other)!);
        File.WriteAllText(Current, "old");
        if (rootModifiedUtc.HasValue)
            Directory.SetLastWriteTimeUtc(Active, rootModifiedUtc.Value);
        var candidate = Path.Combine(folder, "updated.zip");
        var install = Path.Combine(folder, "install.zip");
        File.WriteAllText(candidate, "updated");
        File.WriteAllText(install, "added");
        return ModSetActivation.Prepare(Active, Other, Roots,
            new Dictionary<string, ModSetCandidate>
            {
                ["existing.zip"] = new(candidate, Archive.Hash(candidate)),
                ["installed.zip"] = new(install, Archive.Hash(install))
            },
            new Dictionary<string, string> { ["existing.zip"] = Archive.Hash(Current) });
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string target,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string link);

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
