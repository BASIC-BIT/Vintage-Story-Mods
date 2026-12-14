using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ModDbUpdater;

internal sealed record ModSetCandidate(string Path, string Hash);

internal sealed record ModSetIdentity(uint DeviceMajor, uint DeviceMinor, ulong Inode);

internal sealed record ModSetTree(ModSetIdentity Identity, string Hash);

internal sealed record ModSetEvidence(string ActiveRoot, string ReplacementRoot,
    ModSetIdentity ActiveParent, ModSetIdentity ReplacementParent, ModSetTree Original, ModSetTree Replacement);

internal enum ModSetState { Original, Activated }

internal static class ModSetActivation
{
    internal static ModSetEvidence Prepare(string activeRoot, string replacementRoot,
        IReadOnlyCollection<string> effectiveRoots, IReadOnlyDictionary<string, ModSetCandidate> replacements,
        IReadOnlyDictionary<string, string> removals)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Atomic mod-set exchange requires the supported Linux server.");
        var parents = CheckRoots(activeRoot, replacementRoot, effectiveRoots);
        if (replacements.Count == 0 && removals.Count == 0)
            throw new IOException("The mod set has no changes.");

        var original = ReadTree(activeRoot, parents.Active.Mount);
        foreach (var (name, hash) in removals)
        {
            CheckZipName(name);
            if (!original.Entries.TryGetValue(name, out var entry) || entry.Hash is null || entry.Hash != hash)
                throw new IOException($"Approved original ZIP is missing or changed. Check {Path.Combine(activeRoot, name)}");
        }

        var expected = new Dictionary<string, Entry>(original.Entries, StringComparer.Ordinal);
        foreach (var name in removals.Keys)
            expected.Remove(name);
        foreach (var (name, candidate) in replacements)
        {
            CheckZipName(name);
            RequireCanonicalPath(candidate.Path);
            if (effectiveRoots.Any(root => AtOrUnder(candidate.Path, root)) || AtOrUnder(candidate.Path, replacementRoot))
                throw new IOException($"Candidate ZIP must be outside the mod search roots and replacement tree. Check {candidate.Path}");
            var candidateEntry = ReadCandidate(candidate.Path);
            if (candidateEntry.Hash != candidate.Hash || !expected.TryAdd(name, candidateEntry))
                throw new IOException($"Candidate ZIP changed or conflicts with a retained entry. Check {candidate.Path}");
        }

        RequireCapacity(Path.GetDirectoryName(replacementRoot)!,
            expected.Values.Select(entry => entry.Hash is null ? (ulong?)null : entry.Size));
        ProbeExchange(activeRoot, replacementRoot);
        var created = new List<CreatedEntry>();
        try
        {
            CreateTrackedDirectory(activeRoot, replacementRoot, expected[""], created);
            foreach (var (relative, entry) in expected.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (relative.Length == 0) continue;
                var destination = Path.Combine(replacementRoot, relative);
                if (entry.Hash is null)
                {
                    CreateTrackedDirectory(Path.Combine(activeRoot, relative), destination, entry, created);
                    continue;
                }

                var source = replacements.TryGetValue(relative, out var candidate)
                    ? candidate.Path : Path.Combine(activeRoot, relative);
                CopyFile(source, destination, entry, created);
            }

            foreach (var (relative, entry) in expected.OrderByDescending(pair => pair.Key, StringComparer.Ordinal))
            {
                if (entry.Hash is not null) continue;
                var destination = Path.Combine(replacementRoot, relative);
                File.SetUnixFileMode(destination, entry.Mode);
                Directory.SetLastWriteTimeUtc(destination, entry.ModifiedUtc);
                Paths.SyncDirectory(destination);
            }
            Paths.SyncDirectory(Path.GetDirectoryName(replacementRoot)!);

            var replacement = ReadTree(replacementRoot, parents.Replacement.Mount);
            if (replacement.Tree.Hash != Fingerprint(expected))
                throw new IOException($"The replacement tree differs from the approved files. Check {replacementRoot}");

            var evidence = new ModSetEvidence(activeRoot, replacementRoot, parents.Active.Identity,
                parents.Replacement.Identity, original.Tree, replacement.Tree);
            if (Inspect(evidence, effectiveRoots) != ModSetState.Original)
                throw new IOException("The mod set changed while its replacement was being prepared.");
            return evidence;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (created.Count == 0) throw;
            try
            {
                DeleteCreatedEntries(created);
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Preparation failed and could not safely remove its staging files. Check {replacementRoot}",
                    new AggregateException(error, cleanupError));
            }
            throw;
        }
    }

    internal static void DiscardPrepared(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots)
    {
        if (Inspect(evidence, effectiveRoots) != ModSetState.Original)
            throw new IOException($"Only an unpublished replacement can be discarded. Check {evidence.ReplacementRoot}");
        DiscardUnexchanged(evidence, effectiveRoots);
    }

    internal static void DiscardUnexchanged(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Atomic mod-set exchange requires the supported Linux server.");
        var replacementParent = CheckOriginalActive(evidence, effectiveRoots);
        var (tree, entries) = ReadTree(evidence.ReplacementRoot, replacementParent.Mount);
        if (tree != evidence.Replacement)
            throw new IOException($"The prepared replacement changed. Check {evidence.ReplacementRoot}");
        var created = entries.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new CreatedEntry(Path.Combine(evidence.ReplacementRoot, pair.Key),
                pair.Value.Identity, pair.Value.Hash is null)).ToList();
        DeleteCreatedEntries(created);
    }

    internal static ModSetState Inspect(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots)
    {
        var parents = CheckRecordedParents(evidence, effectiveRoots);
        var active = ReadTree(evidence.ActiveRoot, parents.Active.Mount).Tree;
        var other = ReadTree(evidence.ReplacementRoot, parents.Replacement.Mount).Tree;
        if (active == evidence.Original && other == evidence.Replacement)
            return ModSetState.Original;
        if (active == evidence.Replacement && other == evidence.Original)
            return ModSetState.Activated;
        throw new IOException($"The recorded mod sets cannot be reconciled. Check {evidence.ActiveRoot} and {evidence.ReplacementRoot}");
    }

    internal static (ModSetEvidence Evidence, ModSetState State) SnapshotRollback(
        ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots)
    {
        var parents = CheckRecordedParents(evidence, effectiveRoots);
        var active = ReadTree(evidence.ActiveRoot, parents.Active.Mount).Tree;
        var retained = ReadTree(evidence.ReplacementRoot, parents.Replacement.Mount).Tree;
        if (retained == evidence.Original && active.Identity == evidence.Replacement.Identity)
            return (evidence with { Replacement = active }, ModSetState.Activated);
        if (active == evidence.Original && retained.Identity == evidence.Replacement.Identity)
            return (evidence with { Replacement = retained }, ModSetState.Original);
        throw new IOException($"The original mod set or recorded root identities changed. Check {evidence.ActiveRoot} and {evidence.ReplacementRoot}");
    }

    // Cheap status check. The actual rollback still verifies the retained bytes under the journal lock.
    internal static bool HasActivatedRoots(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots)
    {
        try
        {
            var parents = CheckRecordedParents(evidence, effectiveRoots);
            var active = ReadStat(evidence.ActiveRoot, isDirectory: true);
            var retained = ReadStat(evidence.ReplacementRoot, isDirectory: true);
            return active.SameMount(parents.Active) && active.Identity == evidence.Replacement.Identity
                && retained.SameMount(parents.Replacement) && retained.Identity == evidence.Original.Identity;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    internal static bool IsOriginalActive(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots) =>
        IsOriginalActive(evidence, CheckRecordedParents(evidence, effectiveRoots).Active);

    internal static void RequireOriginalActive(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots) =>
        _ = CheckOriginalActive(evidence, effectiveRoots);

    internal static ModSetState Activate(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots) =>
        ExchangeTo(evidence, effectiveRoots, ModSetState.Activated);

    internal static ModSetState Rollback(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots) =>
        ExchangeTo(evidence, effectiveRoots, ModSetState.Original);

    private static ModSetState ExchangeTo(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots, ModSetState desired)
    {
        var state = Inspect(evidence, effectiveRoots);
        if (state != desired)
            Paths.ExchangeDirectories(evidence.ActiveRoot, evidence.ReplacementRoot);
        // A retry after the exchange may be the first attempt to sync both parents.
        Paths.SyncMove(evidence.ActiveRoot, evidence.ReplacementRoot);
        if (state != desired && Inspect(evidence, effectiveRoots) != desired)
            throw new IOException($"The mod sets changed during the exchange. Check {evidence.ActiveRoot} and {evidence.ReplacementRoot}");
        return desired;
    }

    private static LinuxStat CheckOriginalActive(ModSetEvidence evidence, IReadOnlyCollection<string> effectiveRoots)
    {
        var parents = CheckRecordedParents(evidence, effectiveRoots);
        if (!IsOriginalActive(evidence, parents.Active))
            throw new IOException($"The original active root moved. Check {evidence.ActiveRoot}");
        return parents.Replacement;
    }

    private static bool IsOriginalActive(ModSetEvidence evidence, LinuxStat activeParent)
    {
        var active = ReadStat(evidence.ActiveRoot, isDirectory: true);
        return active.SameMount(activeParent) && active.Identity == evidence.Original.Identity;
    }

    private static (LinuxStat Active, LinuxStat Replacement) CheckRecordedParents(ModSetEvidence evidence,
        IReadOnlyCollection<string> effectiveRoots)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Atomic mod-set exchange requires the supported Linux server.");
        var parents = CheckRoots(evidence.ActiveRoot, evidence.ReplacementRoot, effectiveRoots);
        if (parents.Active.Identity != evidence.ActiveParent || parents.Replacement.Identity != evidence.ReplacementParent)
            throw new IOException($"A recorded parent directory changed. Check {evidence.ActiveRoot} and {evidence.ReplacementRoot}");
        return parents;
    }

    private static (LinuxStat Active, LinuxStat Replacement) CheckRoots(string active, string replacement,
        IReadOnlyCollection<string> effectiveRoots)
    {
        RequireCanonicalPath(active);
        RequireCanonicalPath(replacement);
        foreach (var root in effectiveRoots)
            RequireCanonicalPath(root);

        if (!effectiveRoots.Contains(active, StringComparer.Ordinal)
            || effectiveRoots.Any(root => root != active && (AtOrUnder(root, active) || AtOrUnder(active, root)))
            || effectiveRoots.Any(root => AtOrUnder(root, replacement) || AtOrUnder(replacement, root)))
            throw new IOException($"Mod search paths overlap or no longer include the active root. Check {active} and {replacement}");

        var activeParent = ReadStat(Path.GetDirectoryName(active)!, isDirectory: true);
        var replacementParent = ReadStat(Path.GetDirectoryName(replacement)!, isDirectory: true);
        if (!activeParent.SameMount(replacementParent))
            throw new IOException($"Atomic exchange requires one Linux mount. Check {active} and {replacement}");
        return (activeParent, replacementParent);
    }

    internal static void RequireCapacity(string parent, IEnumerable<ulong?> sizes)
    {
        const ulong journalReserveBytes = 1024 * 1024;
        const uint journalReserveEntries = 4;
        if (IntPtr.Size != 8)
            throw new IOException("Mod-set capacity checks require a 64-bit Linux server.");
        if (StatVfs(parent, out var space) != 0)
            throw NativeError($"Could not check staging capacity at {parent}");
        var unit = space.FragmentSize == 0 ? space.BlockSize : space.FragmentSize;
        if (unit == 0)
            throw new IOException($"Linux reported no allocation unit for staging at {parent}");

        UInt128 requiredBlocks = ((UInt128)journalReserveBytes + unit - 1) / unit;
        ulong requiredEntries = journalReserveEntries;
        foreach (var size in sizes)
        {
            requiredEntries++;
            requiredBlocks += size.HasValue ? ((UInt128)size.Value + unit - 1) / unit : 1;
        }

        if (requiredBlocks > space.AvailableBlocks)
            throw new IOException($"Insufficient staging space at {parent}. Need at least {requiredBlocks * unit:N0} bytes, "
                + $"but {((UInt128)space.AvailableBlocks * unit):N0} bytes are available. Free space on this mount and retry.");
        if (space.TotalEntries != 0 && requiredEntries > space.AvailableEntries)
            throw new IOException($"Insufficient filesystem entries at {parent}. Need {requiredEntries:N0} free inodes, "
                + $"but {space.AvailableEntries:N0} are available. Free inodes on this mount and retry.");
    }

    [SupportedOSPlatform("linux")]
    private static void DeleteCreatedEntries(List<CreatedEntry> created)
    {
        foreach (var entry in created)
        {
            Paths.RequireUnlinked(entry.Path);
            if (ReadStat(entry.Path, isDirectory: entry.Directory).Identity != entry.Identity)
                throw new IOException($"A staging entry changed and was preserved. Check {entry.Path}");
            if (entry.Directory)
                File.SetUnixFileMode(entry.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        for (var index = created.Count - 1; index >= 0; index--)
        {
            var entry = created[index];
            Paths.RequireUnlinked(entry.Path);
            if (ReadStat(entry.Path, isDirectory: entry.Directory).Identity != entry.Identity)
                throw new IOException($"A staging entry changed and was preserved. Check {entry.Path}");
            if (entry.Directory)
                Directory.Delete(entry.Path);
            else
                File.Delete(entry.Path);
        }
        Paths.SyncDirectory(Path.GetDirectoryName(created[0].Path)!);
    }

    private static void CreateTrackedDirectory(string source, string destination, Entry expected, List<CreatedEntry> created)
    {
        CreateDirectory(destination);
        var staged = ReadStat(destination, isDirectory: true);
        created.Add(new CreatedEntry(destination, staged.Identity, true));
        CheckStagedOwnership(source, destination, expected, staged);
    }

    private static void CheckStagedOwnership(string source, string destination, Entry expected, LinuxStat staged)
    {
        if (expected.User != staged.User || expected.Group != staged.Group)
            throw new IOException($"Staging cannot preserve ownership of {source}. Its UID:GID is {expected.User}:{expected.Group}. "
                + $"The staging filesystem created {destination} with UID:GID {staged.User}:{staged.Group}.");
    }

    private static void ProbeExchange(string active, string replacement)
    {
        var name = $".moddbupdater-exchange-{Guid.NewGuid():N}";
        var first = Path.Combine(Path.GetDirectoryName(active)!, name + "-a");
        var second = Path.Combine(Path.GetDirectoryName(replacement)!, name + "-b");
        try
        {
            CreateDirectory(first);
            try
            {
                CreateDirectory(second);
                try
                {
                    var firstIdentity = ReadStat(first, isDirectory: true).Identity;
                    var secondIdentity = ReadStat(second, isDirectory: true).Identity;
                    Paths.ExchangeDirectories(first, second);
                    if (ReadStat(first, isDirectory: true).Identity != secondIdentity
                        || ReadStat(second, isDirectory: true).Identity != firstIdentity)
                        throw new IOException("Linux did not exchange both probe directories.");
                }
                finally
                {
                    Directory.Delete(second);
                }
            }
            finally
            {
                Directory.Delete(first);
            }
            Paths.SyncMove(first, second);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Atomic mod-set probe failed for {active} and {replacement}. {error.Message}", error);
        }
    }

    private static void RequireCanonicalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path != Path.GetFullPath(path)
            || Path.GetDirectoryName(path) is null || Path.EndsInDirectorySeparator(path))
            throw new IOException($"Expected a canonical absolute path. Check {path}");
        Paths.RequireUnlinked(path);
    }

    private static bool AtOrUnder(string path, string root) =>
        path == root || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static void CheckZipName(string name)
    {
        if (name != Path.GetFileName(name) || name.IndexOfAny(['\\', '\0']) >= 0
            || name.Length <= 4 || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Expected a root-level ZIP filename. Check {name}");
    }

    private static Entry ReadCandidate(string path)
    {
        var stat = ReadStat(path, isDirectory: false);
        return stat.Entry(HashFile(path, stat));
    }

    private static (ModSetTree Tree, Dictionary<string, Entry> Entries) ReadTree(string root, ulong mount)
    {
        var stat = ReadStat(root, isDirectory: true);
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        Scan(root, "", stat, mount, entries);
        return (new ModSetTree(stat.Identity, Fingerprint(entries)), entries);
    }

    private static void Scan(string root, string relative, LinuxStat stat, ulong mount, Dictionary<string, Entry> entries)
    {
        var path = Path.Combine(root, relative);
        if (stat.Mount != mount)
            throw new IOException($"Nested and separately mounted mod paths are ineligible. Check {path}");

        RequireNoExtendedAttributes(path);
        if (!stat.IsDirectory)
        {
            entries.Add(relative, stat.Entry(HashFile(path, stat)));
            return;
        }

        entries.Add(relative, stat.Entry(null));
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
            Scan(root, Path.GetRelativePath(root, child), ReadStat(child), mount, entries);
        if (!stat.SameSnapshot(ReadStat(path, isDirectory: true)))
            throw new IOException($"Directory changed while reading the mod set. Check {path}");
    }

    private static string Fingerprint(Dictionary<string, Entry> entries)
    {
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        foreach (var (path, entry) in entries.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            writer.Write(path);
            writer.Write((int)entry.Mode);
            writer.Write(entry.User);
            writer.Write(entry.Group);
            writer.Write(entry.ModifiedUtc.Ticks);
            writer.Write(entry.Hash ?? "");
        }
        writer.Flush();
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }

    private static string HashFile(string path, LinuxStat expected)
    {
        using var file = OpenRegular(path, expected);
        var hash = Convert.ToHexString(SHA256.HashData(file));
        CheckOpenedFile(path, file.SafeFileHandle, expected);
        return hash;
    }

    [SupportedOSPlatform("linux")]
    private static void CopyFile(string source, string destination, Entry expected, List<CreatedEntry> created)
    {
        var stat = ReadStat(source, isDirectory: false);
        if (stat.Size != expected.Size)
            throw new IOException($"File length changed before staging. Check {source}");
        using var input = OpenRegular(source, stat);
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var outputStat = ReadStat("", isDirectory: false, directory: output.SafeFileHandle.DangerousGetHandle().ToInt32());
            created.Add(new CreatedEntry(destination, outputStat.Identity, false));
            CheckStagedOwnership(source, destination, expected, outputStat);
            Span<byte> buffer = stackalloc byte[8192];
            for (var remaining = expected.Size; remaining != 0;)
            {
                var count = (int)Math.Min(remaining, (ulong)buffer.Length);
                input.ReadExactly(buffer[..count]);
                output.Write(buffer[..count]);
                remaining -= (uint)count;
            }
            output.Flush();
            File.SetUnixFileMode(destination, expected.Mode);
            File.SetLastWriteTimeUtc(destination, expected.ModifiedUtc);
            output.Flush(flushToDisk: true);
        }
        CheckOpenedFile(source, input.SafeFileHandle, stat);
    }

    private static FileStream OpenRegular(string path, LinuxStat expected)
    {
        const int noFollow = 0x20000, nonBlock = 0x800, closeOnExec = 0x80000;
        var descriptor = Open(path, noFollow | nonBlock | closeOnExec);
        if (descriptor < 0)
            throw NativeError($"Could not open {path}");
        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            CheckOpenedFile(path, handle, expected);
            return new FileStream(handle, FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void CheckOpenedFile(string path, SafeFileHandle handle, LinuxStat expected)
    {
        var snapshot = ReadStat("", isDirectory: false, directory: handle.DangerousGetHandle().ToInt32());
        if (!expected.SameSnapshot(snapshot))
            throw new IOException($"File changed while reading the mod set. Check {path}");
    }

    private static LinuxStat ReadStat(string path, bool? isDirectory = null, int directory = -100)
    {
        const int symlinkNoFollow = 0x100, emptyPath = 0x1000;
        const uint typeModeNlinkUidGidCtimeMtimeInodeSizeMount = 0x13df;
        LinuxStat result;
        try
        {
            if (StatX(directory, path, symlinkNoFollow | emptyPath, typeModeNlinkUidGidCtimeMtimeInodeSizeMount, out result) != 0)
                throw NativeError($"Could not inspect mod-set filesystem entry {path}");
        }
        catch (EntryPointNotFoundException error)
        {
            throw new IOException("This Linux runtime does not expose statx for mod-set verification.", error);
        }
        if ((result.Mask & typeModeNlinkUidGidCtimeMtimeInodeSizeMount) != typeModeNlinkUidGidCtimeMtimeInodeSizeMount
            || (!result.IsDirectory && !result.IsRegular) || (result.IsRegular && result.Links != 1)
            || (isDirectory.HasValue && result.IsDirectory != isDirectory.Value)
            || (result.Mode & 0xe00) != 0 || (result.Attributes & 0x30) != 0)
            throw new IOException($"Expected a regular unlinked file or ordinary directory with Linux filesystem identity. Check {path}");
        return result;
    }

    private static void RequireNoExtendedAttributes(string path)
    {
        var length = ListExtendedAttributes(path, IntPtr.Zero, 0);
        if (length < 0)
            throw NativeError($"Could not inspect extended attributes on {path}");
        if (length > 0)
            throw new IOException($"Mod-set exchange requires files and directories without extended attributes. Check {path}");
    }

    private static void CreateDirectory(string path)
    {
        if (Mkdir(path, 0x1c0) != 0)
            throw NativeError($"Could not exclusively create replacement directory {path}");
    }

    private static IOException NativeError(string message) =>
        new(message, new Win32Exception(Marshal.GetLastPInvokeError()));

    private sealed record Entry(UnixFileMode Mode, uint User, uint Group, DateTime ModifiedUtc,
        string? Hash, ulong Size, ModSetIdentity Identity);

    private sealed record CreatedEntry(string Path, ModSetIdentity Identity, bool Directory);

    // Offsets of the unsigned long fields in 64-bit Linux statvfs.
    [StructLayout(LayoutKind.Explicit, Size = 128)]
    private struct LinuxCapacity
    {
        [FieldOffset(0)] internal ulong BlockSize;
        [FieldOffset(8)] internal ulong FragmentSize;
        [FieldOffset(32)] internal ulong AvailableBlocks;
        [FieldOffset(40)] internal ulong TotalEntries;
        [FieldOffset(56)] internal ulong AvailableEntries;
    }

    [DllImport("libc", EntryPoint = "statvfs", SetLastError = true)]
    private static extern int StatVfs([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out LinuxCapacity space);

    // Linux statx has a fixed 256-byte layout across the supported architectures.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStat
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(8)] internal ulong Attributes;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint User;
        [FieldOffset(24)] internal uint Group;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(40)] internal ulong Size;
        [FieldOffset(96)] internal long ChangeSeconds;
        [FieldOffset(104)] internal uint ChangeNanoseconds;
        [FieldOffset(112)] internal long ModifySeconds;
        [FieldOffset(120)] internal uint ModifyNanoseconds;
        [FieldOffset(136)] internal uint DeviceMajor;
        [FieldOffset(140)] internal uint DeviceMinor;
        [FieldOffset(144)] internal ulong Mount;

        internal bool IsDirectory => (Mode & 0xf000) == 0x4000;
        internal bool IsRegular => (Mode & 0xf000) == 0x8000;
        internal ModSetIdentity Identity => new(DeviceMajor, DeviceMinor, Inode);
        internal Entry Entry(string? hash) => new((UnixFileMode)(Mode & 0xfff), User, Group,
            DateTime.UnixEpoch.AddSeconds(ModifySeconds).AddTicks(ModifyNanoseconds / 100), hash, Size, Identity);
        internal bool SameMount(LinuxStat other) =>
            Mount == other.Mount && DeviceMajor == other.DeviceMajor && DeviceMinor == other.DeviceMinor;
        internal bool SameSnapshot(LinuxStat other) =>
            Identity == other.Identity && SameMount(other) && Mode == other.Mode && Size == other.Size
            && ChangeSeconds == other.ChangeSeconds && ChangeNanoseconds == other.ChangeNanoseconds
            && ModifySeconds == other.ModifySeconds && ModifyNanoseconds == other.ModifyNanoseconds;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int StatX(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out LinuxStat result);

    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static extern int Mkdir([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libc", EntryPoint = "llistxattr", SetLastError = true)]
    private static extern nint ListExtendedAttributes([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr list, nuint size);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
}

internal static partial class Paths
{
    internal static void ExchangeDirectories(string first, string second)
    {
        const int currentDirectory = -100;
        const uint exchange = 2;
        RequireUnlinked(first);
        RequireUnlinked(second);
        try
        {
            if (RenameAt2(currentDirectory, first, currentDirectory, second, exchange) != 0)
                throw new IOException($"Linux could not atomically exchange {first} and {second}.",
                    new Win32Exception(Marshal.GetLastPInvokeError()));
        }
        catch (EntryPointNotFoundException error)
        {
            throw new IOException("This Linux runtime does not expose renameat2 for atomic mod-set exchange.", error);
        }
    }
}
