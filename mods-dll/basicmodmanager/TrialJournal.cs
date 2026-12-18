using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BasicModManager;

internal enum TrialPhase
{
    Verified,
    Arming,
    Armed,
    Cancelling,
    Cancelled,
    Accepting,
    Accepted,
    RollingBack,
    RollbackAwaitingRestart,
    Restored,
    RecoveryClosed
}

internal sealed record Trial(
    Guid Id, string ModId, string OriginalVersion, string CandidateVersion, int ReleaseId,
    string OriginalPath, string OriginalHash, string CandidatePath, string CandidateHash,
    TrialPhase Phase, Guid Boot,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsInstall = false, int FileId = 0);

internal sealed class TrialJournal(string directory, Func<string, bool> inModRoots)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private string JournalPath => Path.Combine(directory, "pending.json");
    internal string TrialDirectory(Guid id) => Path.Combine(directory, id.ToString("N"));
    internal string Staged(Trial trial) => Path.Combine(TrialDirectory(trial.Id), "candidate.zip");
    internal string Archived(Trial trial) => Path.Combine(TrialDirectory(trial.Id), "original.zip");
    internal static string UpdatePath(string root, Guid id) => Path.Combine(root, $"moddb-update-{id:N}.zip");
    internal static string InstallOriginalPath(string root, Guid id) => Path.Combine(root, $"moddb-absent-{id:N}");

    internal Trial? Read()
    {
        Paths.RequireUnlinked(JournalPath, directory);
        if (!File.Exists(JournalPath)) return null;
        using var input = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (input.Length > 32768) throw new IOException("Pending record exceeds the size limit.");
        var trial = JsonSerializer.Deserialize<Trial>(input, Json)
            ?? throw new IOException("Unreadable pending record.");
        ValidateStructure(trial);
        return trial;
    }

    internal bool HasExpectedRoots(Trial trial) =>
        inModRoots(trial.OriginalPath) && inModRoots(trial.CandidatePath)
        && !inModRoots(directory) && !inModRoots(Staged(trial)) && !inModRoots(Archived(trial));

    internal void Begin(Trial trial)
    {
        var previous = Read();
        if (previous is not null && previous.Phase is not (
            TrialPhase.Accepted or TrialPhase.Cancelled or TrialPhase.Restored or TrialPhase.RecoveryClosed))
            throw new InvalidOperationException("Finish the pending changes before starting another download.");

        Expect(Staged(trial), trial.CandidateHash);
        ExpectOriginal(trial);
        ExpectAbsent(trial.CandidatePath);
        if (previous is not null && Directory.Exists(TrialDirectory(previous.Id)))
            SaveTo(previous, Path.Combine(TrialDirectory(previous.Id), "history.json"));
        Save(trial);
    }

    internal Trial DiscardDownload(Trial trial, Guid boot)
    {
        if (trial.Phase != TrialPhase.Verified)
            throw new InvalidOperationException("Only a verified download can be discarded.");
        var staged = Staged(trial);
        Expect(staged, trial.CandidateHash);
        ExpectAbsent(trial.CandidatePath);
        if (trial.IsInstall) ExpectOriginal(trial);
        var cancelled = Transition(trial, TrialPhase.Cancelled, boot);
        File.Delete(staged);
        Paths.SyncDirectory(TrialDirectory(trial.Id));
        return cancelled;
    }

    internal Trial Transition(Trial trial, TrialPhase phase, Guid boot)
    {
        var pending = trial with { Phase = phase, Boot = boot };
        Save(pending);
        if (phase != TrialPhase.Arming) return Reconcile(pending, boot);
        ExpectOriginal(pending);
        MoveOnce(Staged(pending), pending.CandidatePath, pending.CandidateHash);
        return Record(pending, TrialPhase.Armed);
    }

    internal Trial Reconcile(Trial trial, Guid boot)
    {
        if (trial.Phase is not (TrialPhase.Arming or TrialPhase.Cancelling or TrialPhase.Accepting or TrialPhase.RollingBack))
            return trial;
        Validate(trial);
        GuardTrialPaths(trial);
        switch (trial.Phase)
        {
            case TrialPhase.Arming:
                // Never finish an interrupted change without the pre-arm checks; withdraw it as a selection is.
                // A ZIP already in Mods when this boot started may have loaded, so that withdrawal needs a restart.
                var mayHaveLoaded = trial.Boot != boot && Paths.Exists(trial.CandidatePath);
                return Reconcile(Record(mayHaveLoaded ? trial : trial with { Boot = boot }, TrialPhase.Cancelling), boot);
            case TrialPhase.Cancelling:
                ExpectOriginal(trial);
                var withdrewDuringThisBoot = Paths.Exists(trial.CandidatePath);
                EnsureTrialDirectory(trial);
                MoveOnce(trial.CandidatePath, Staged(trial), trial.CandidateHash);
                if (trial.Boot == boot) return Record(trial, TrialPhase.Cancelled);
                return Record(withdrewDuringThisBoot ? trial with { Boot = boot } : trial, TrialPhase.RollbackAwaitingRestart);
            case TrialPhase.Accepting:
                Expect(trial.CandidatePath, trial.CandidateHash);
                if (trial.IsInstall)
                    ExpectOriginal(trial);
                else
                {
                    EnsureTrialDirectory(trial);
                    MoveOnce(trial.OriginalPath, Archived(trial), trial.OriginalHash);
                }
                return Record(trial, TrialPhase.Accepted);
            case TrialPhase.RollingBack:
                var hasArchive = !trial.IsInstall && Paths.Exists(Archived(trial));
                if (hasArchive)
                {
                    ExpectAbsent(trial.OriginalPath);
                    Expect(Archived(trial), trial.OriginalHash);
                }
                else
                    ExpectOriginal(trial);
                var download = new ZipMove(Staged(trial), trial.CandidatePath, trial.CandidateHash);
                var published = download.Moved();
                EnsureTrialDirectory(trial);
                if (hasArchive) MoveOnce(Archived(trial), trial.OriginalPath, trial.OriginalHash);
                download.Apply(reverse: true);
                var changedDuringThisBoot = hasArchive || published;
                return Record(changedDuringThisBoot ? trial with { Boot = boot } : trial, TrialPhase.RollbackAwaitingRestart);
            default:
                return trial;
        }
    }

    internal bool OriginalRestored(Trial trial)
    {
        ExpectOriginal(trial);
        ExpectAbsent(trial.CandidatePath);
        if (!trial.IsInstall) ExpectAbsent(Archived(trial));
        return true;
    }

    internal void ExpectOriginal(Trial trial)
    {
        if (trial.IsInstall)
        {
            Paths.RequireUnlinked(trial.OriginalPath);
            Paths.RequireUnlinked(Archived(trial));
            ExpectAbsent(trial.OriginalPath);
            ExpectAbsent(Archived(trial));
        }
        else
            Expect(trial.OriginalPath, trial.OriginalHash);
    }

    private Trial Record(Trial trial, TrialPhase phase)
    {
        var updated = trial with { Phase = phase };
        Save(updated);
        return updated;
    }

    private void Save(Trial trial)
    {
        Validate(trial);
        GuardTrialPaths(trial);
        SaveTo(trial, JournalPath);
    }

    private static void SaveTo(Trial trial, string path)
    {
        Paths.RequireUnlinked(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(output, trial, Json);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            Paths.SyncDirectory(Path.GetDirectoryName(path)!);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private void Validate(Trial trial)
    {
        ValidateStructure(trial);
        if (!HasExpectedRoots(trial))
            throw new IOException("Mod search paths changed. Inspect the recorded file locations before resuming.");
    }

    private static void ValidateStructure(Trial trial)
    {
        if (trial.Id == Guid.Empty || !Enum.IsDefined(trial.Phase)
            || !Path.IsPathFullyQualified(trial.OriginalPath) || !Path.IsPathFullyQualified(trial.CandidatePath)
            || trial.OriginalPath != Path.GetFullPath(trial.OriginalPath)
            || trial.CandidatePath != Path.GetFullPath(trial.CandidatePath)
            || !Paths.Comparer.Equals(Path.GetDirectoryName(trial.OriginalPath), Path.GetDirectoryName(trial.CandidatePath))
            || !IsUpdatePath(trial)
            || Paths.Comparer.Equals(trial.OriginalPath, trial.CandidatePath)
            || (trial.IsInstall && (trial.OriginalVersion != "" || trial.OriginalHash != ""
                || trial.OriginalPath != InstallOriginalPath(Path.GetDirectoryName(trial.CandidatePath)!, trial.Id))))
            throw new IOException("Pending record has unexpected paths or state. Inspect pending.json.");
    }

    private static bool IsUpdatePath(Trial trial)
    {
        var root = Path.GetDirectoryName(trial.OriginalPath)!;
        // Existing recovery records must continue to identify their exact original filenames.
        return trial.CandidatePath == UpdatePath(root, trial.Id)
            || trial.CandidatePath == Path.Combine(root, $"moddb-trial-{trial.Id:N}.zip");
    }

    private void EnsureTrialDirectory(Trial trial)
    {
        var work = TrialDirectory(trial.Id);
        if (Directory.Exists(work)) return;
        Directory.CreateDirectory(work);
        Paths.SyncDirectory(directory);
    }

    private void GuardTrialPaths(Trial trial)
    {
        Paths.RequireUnlinked(trial.OriginalPath);
        Paths.RequireUnlinked(trial.CandidatePath);
        Paths.RequireUnlinked(Staged(trial));
        Paths.RequireUnlinked(Archived(trial));
    }

    internal static void MoveOnce(string from, string to, string hash)
    {
        if (Paths.Exists(to))
        {
            ExpectAbsent(from);
            Expect(to, hash);
            Paths.SyncMove(from, to);
            return;
        }
        Expect(from, hash);
        Paths.MoveNoReplace(from, to);
    }

    internal static void Expect(string path, string hash)
    {
        Paths.RequireUnlinked(path);
        if (!File.Exists(path) || !Paths.IsSingleRegularFile(path)
            || !string.Equals(Archive.Hash(path), hash, StringComparison.Ordinal))
            throw new IOException($"File missing, linked or changed. Check {path}");
    }

    internal static void ExpectAbsent(string path)
    {
        if (Paths.Exists(path)) throw new IOException($"Found an unexpected file. Check {path}");
    }
}

internal static partial class Paths
{
    internal static bool CanMove => OperatingSystem.IsLinux() || OperatingSystem.IsWindows();
    internal static StringComparer Comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    internal static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path)
        || new FileInfo(path).LinkTarget is not null;

    internal static void RequireUnlinked(string path, string? through = null)
    {
        for (var ancestor = Path.GetFullPath(path); ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
        {
            if (new FileInfo(ancestor).LinkTarget is not null
                || (File.Exists(ancestor) || Directory.Exists(ancestor)) &&
                File.GetAttributes(ancestor).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Linked paths are ineligible. Check {ancestor}");
            if (ancestor == through) break;
        }
    }

    // A second hard link could silently change the retained backup after verification.
    internal static bool IsSingleRegularFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var file = File.OpenHandle(path);
            if (!GetFileInformationByHandle(file, out var info))
                throw NativeError($"Could not check ZIP links at {path}");
            return info.Links == 1;
        }
        if (!OperatingSystem.IsLinux()) return true;
        const int noFollow = 0x100;
        const uint typeAndLinks = 0x5;
        try
        {
            if (StatX(-100, path, noFollow, typeAndLinks, out var stat) != 0)
                throw NativeError($"Could not check ZIP type at {path}");
            return (stat.Mask & typeAndLinks) == typeAndLinks && (stat.Mode & 0xf000) == 0x8000 && stat.Links == 1;
        }
        catch (EntryPointNotFoundException error)
        {
            throw new IOException("This host cannot check whether a selected ZIP has hard links.", error);
        }
    }

    // Only the link count in BY_HANDLE_FILE_INFORMATION and three fields in statx are used.
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct WindowsFileInfo
    {
        [FieldOffset(40)] internal uint Links;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFileInfo
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(28)] internal ushort Mode;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out WindowsFileInfo info);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int StatX(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags,
        uint mask, out LinuxFileInfo result);

    internal static void MoveNoReplace(string from, string to)
    {
        RequireUnlinked(from);
        RequireUnlinked(to);
        // Neither operation can overwrite a destination or fall back to copy/delete across volumes.
        if (OperatingSystem.IsWindows())
        {
            const uint writeThrough = 8;
            if (!MoveFileEx(WindowsPath(from), WindowsPath(to), writeThrough))
                throw MoveError(from, to);
        }
        else if (OperatingSystem.IsLinux())
        {
            const uint noReplace = 1;
            try
            {
                if (RenameAt2(-100, from, -100, to, noReplace) != 0)
                    throw MoveError(from, to);
            }
            catch (EntryPointNotFoundException error)
            {
                throw new IOException("This host cannot move ZIPs without overwriting existing files.", error);
            }
        }
        else throw new PlatformNotSupportedException("Moving verified ZIPs requires Windows or Linux.");
        SyncMove(from, to);
    }

    // Native MoveFileExW needs an extended path for long profile and recovery directories.
    private static string WindowsPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length < 260 || full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    private static IOException MoveError(string from, string to)
    {
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        return new IOException($"Could not move {from} to {to}. {error.Message}", error);
    }

    internal static void VerifyMove(string work, string root)
    {
        var name = Guid.NewGuid().ToString("N") + ".tmp";
        var source = Path.Combine(work, name);
        var target = Path.Combine(root, name);
        RequireUnlinked(source);
        RequireUnlinked(target);
        using (new FileStream(source, FileMode.CreateNew)) { }
        try
        {
            MoveNoReplace(source, target);
            MoveNoReplace(target, source);
        }
        finally
        {
            // A failed return move leaves the empty probe in the Mods folder.
            File.Delete(source);
            File.Delete(target);
        }
    }

    internal static void SyncMove(string from, string to)
    {
        SyncDirectory(Path.GetDirectoryName(to)!);
        SyncDirectory(Path.GetDirectoryName(from)!);
    }

    internal static void SyncDirectory(string path)
    {
        if (!OperatingSystem.IsLinux()) return;
        // O_RDONLY suffices to fsync a directory. O_DIRECTORY's value differs by architecture (O_DIRECT on arm64).
        var fd = Open(path, 0);
        if (fd < 0) throw new IOException($"Could not open directory {path}.", new Win32Exception(Marshal.GetLastPInvokeError()));
        try
        {
            if (Sync(fd) != 0) throw new IOException($"Could not sync directory {path}.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
        finally
        {
            Close(fd);
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string from, string to, uint flags);

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameAt2(int oldDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        int newDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, uint flags);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Sync(int fd);

    [DllImport("libc", EntryPoint = "close")]
    private static extern int Close(int fd);
}
