using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BasicModManager;

// Each ZIP has exactly two allowed locations. The journal records the intent before any
// move. On recovery we can tell which moves completed from the locations and hashes.
internal sealed record ZipMove(string Before, string After, string Hash, bool OnKeep = false)
{
    internal bool Moved()
    {
        Paths.RequireUnlinked(Before);
        Paths.RequireUnlinked(After);
        var moved = Paths.Exists(After);
        TrialJournal.ExpectAbsent(moved ? Before : After);
        TrialJournal.Expect(moved ? After : Before, Hash);
        return moved;
    }

    internal void Apply(bool reverse) =>
        TrialJournal.MoveOnce(reverse ? After : Before, reverse ? Before : After, Hash);
}

internal sealed class ModSetActivation
{
    private readonly ZipMove[] moves;

    internal ModSetActivation(ModSetJournal journal, ModSetTrial trial)
    {
        // Put downloads in place before moving any originals. In reverse, restore
        // originals before withdrawing downloads, even when a rollback is interrupted.
        // A removal has only an original. Like a downgrade's, it leaves Mods at arm time.
        var candidates = trial.Members.Where(item => !item.Removal).Select(item => new ZipMove(
            journal.Withdrawn(trial, item.ModId), item.CandidatePath!, item.CandidateHash!));
        var originals = trial.Members.Where(item => item.OriginalPath is not null)
            .Select(item => new ZipMove(item.OriginalPath!, journal.Archived(trial.Id, item.ModId),
                item.OriginalHash!, OnKeep: !trial.Imported && !item.Downgrade && !item.Removal));
        moves = candidates.Concat(originals).ToArray();
    }

    internal void RequireReady()
    {
        foreach (var move in moves)
            if (move.Moved()) throw new IOException($"The file is already in use. Check {move.After}");
    }

    // Validate the *entire* selection before writing. A changed backup for the last
    // mod must leave the first mod alone. Unselected files are outside this operation.
    internal ZipMove[] Remaining(TrialPhase phase)
    {
        var reverse = phase is TrialPhase.Cancelling or TrialPhase.RollingBack;
        var pending = new List<ZipMove>();
        foreach (var move in moves)
        {
            var moved = move.Moved();
            if (reverse)
            {
                if (moved) pending.Add(move);
            }
            else if (phase == TrialPhase.Arming && move.OnKeep)
            {
                if (moved) throw new IOException($"The current ZIP was archived early. Check {move.Before}");
            }
            else if (phase == TrialPhase.Accepting && !move.OnKeep)
            {
                if (!moved) throw new IOException($"The selected ZIP moved. Check {move.After}");
            }
            else if (!moved) pending.Add(move);
        }
        if (reverse) pending.Reverse();
        return pending.ToArray();
    }

    internal void Apply(TrialPhase phase, ZipMove[] pending)
    {
        var reverse = phase is TrialPhase.Cancelling or TrialPhase.RollingBack;
        foreach (var move in pending) move.Apply(reverse);
        // Recheck every pair, including files already moved on a previous attempt.
        if (Remaining(phase).Length != 0)
            throw new IOException("A selected ZIP changed during the move. Check the recovery instructions.");
    }
}

internal static partial class Paths
{
    internal static void RequireCapacity(string parent, IEnumerable<ulong?> sizes)
    {
        const ulong journalReserveBytes = 1024 * 1024;
        const uint journalReserveEntries = 4;
        if (IntPtr.Size != 8)
            throw new IOException("Download capacity checks require 64-bit Linux.");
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

    private static IOException NativeError(string message) =>
        new(message, new Win32Exception(Marshal.GetLastPInvokeError()));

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
}
