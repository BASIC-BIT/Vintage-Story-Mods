using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using thebasics.Models;

namespace thebasics.ModSystems.ChatUiSystem;

internal sealed class SheetDraft
{
    internal const int MaxVersions = 3;
    internal const int RetentionDays = 90;
    internal const int QuarantineDays = 30;
    private sealed record Entry(string Revision, string[] Ids, string[] Values, Entry[] Earlier = null);
    private Entry[] _earlier = [];
    private readonly string _path;
    private string[] _ids;
    private string _revision;
    private Entry _entry;
    private sealed record Write(Entry Active, Entry Document);
    private Task<Write> _writer;

    public SheetDraft(string root, string server, string account, CharacterSheetViewMessage view)
    {
        var key = JsonSerializer.SerializeToUtf8Bytes(new { server, view.WorldKey, account, view.TargetPlayerUid, view.CharacterId, view.IsAdminView });
        _path = Path.Combine(root, Convert.ToHexString(SHA256.HashData(key)) + ".json");
        _ids = EditableIds(view);
        _revision = view.Revision;
        // Client startup prunes the whole directory. A refresh reads only this sheet.
        if (!File.Exists(_path)) return;

        try
        {
            var saved = ReadEntry(_path);
            _earlier = saved.Earlier ?? [];
            _entry = saved with { Earlier = null };
        }
        catch (JsonException)
        {
            // Preserve any recoverable text, but allow new drafts for this character.
            var invalid = _path + "." + Guid.NewGuid().ToString("N") + ".invalid";
            File.Move(_path, invalid);
            File.SetLastWriteTimeUtc(invalid, DateTime.UtcNow);
            Quarantined = true;
        }
    }

    private static string[] EditableIds(CharacterSheetViewMessage view) =>
        view.Fields.Where(field => field.CanEdit).Select(field => field.FieldId).ToArray();

    private static bool Valid(Entry entry) =>
        !string.IsNullOrWhiteSpace(entry?.Revision) && entry.Ids != null && entry.Values != null &&
        entry.Ids.Length == entry.Values.Length && !entry.Ids.Any(string.IsNullOrWhiteSpace) &&
        !entry.Values.Any(value => value == null);

    private static Entry ReadEntry(string path)
    {
        var saved = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path));
        if (!Valid(saved) || saved.Earlier?.Any(item => !Valid(item) || item.Earlier != null) == true)
            throw new JsonException();
        return saved;
    }

    // A player can lose access to the original scope after a move, a character switch or a role change.
    // Age out the whole inactive file, including earlier answers, even when that sheet never opens again.
    internal static void PruneExpired(string root)
    {
        if (!Directory.Exists(root)) return;
        var now = DateTime.UtcNow;
        try
        {
            var directory = new DirectoryInfo(root);
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var file in directory.EnumerateFiles("*.json*"))
            {
                try { PruneFile(file, now); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void PruneFile(FileInfo file, DateTime now)
    {
        var modified = file.LastWriteTimeUtc;
        if (modified >= now.AddDays(-QuarantineDays) || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        var parts = file.Name.Split('.');
        if (parts.Length < 2 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit) || parts[1] != "json") return;
        if (parts.Length == 2)
        {
            if (modified >= now.AddDays(-RetentionDays)) return;
            _ = ReadEntry(file.FullName); // Unknown files are never candidates for automatic deletion.
        }
        else if (!IsRecoveryCopy(parts))
        {
            return;
        }

        file.Refresh();
        if (file.Exists && file.LastWriteTimeUtc == modified && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)) file.Delete();
    }

    private static bool IsRecoveryCopy(string[] parts) =>
        parts.Length == 4 && parts[2].Length == 32 && Guid.TryParseExact(parts[2], "N", out _) &&
        parts[3] is "tmp" or "invalid";

    public bool Quarantined { get; }
    public string[] Values => _entry?.Values;
    public bool CanRestore => _entry != null && _entry.Revision == _revision && _entry.Ids.SequenceEqual(_ids);
    public string CopyText() => string.Join(Environment.NewLine, _entry.Ids.Zip(Values, (id, value) => $"{id}: {value}"));

    public bool Pending { get; private set; }
    public bool HasEarlierDrafts => _earlier.Length != 0;
    public int Count => _earlier.Length + (_entry == null ? 0 : 1);

    // The server may have committed a save just before its reply was lost.
    // Only an authoritative sheet with all the same editable answers can settle it.
    public void RemoveAlreadySaved(CharacterSheetViewMessage view)
    {
        WaitForWriter();
        if (_entry == null) return;
        var fields = view.Fields.Where(field => field.CanEdit).ToArray();
        var ids = fields.Select(field => field.FieldId).ToArray();
        var answers = fields.Select(field => field.Value ?? string.Empty).ToArray();
        var remaining = _earlier.Prepend(_entry)
            .Where(item => !item.Ids.SequenceEqual(ids) || !item.Values.SequenceEqual(answers)).ToArray();
        if (remaining.Length == _earlier.Length + 1) return;

        _entry = remaining.FirstOrDefault();
        _earlier = remaining.Skip(1).ToArray();
        Persist();
    }

    // Editing the saved sheet must not overwrite an earlier, conflicted draft.
    // Leave the file untouched until there are new edits to record.
    public bool KeepForLater()
    {
        if (_entry == null || Pending) return false;
        _earlier = [_entry, .. _earlier];
        _entry = null;
        return true;
    }

    public bool Stage(string[] values)
    {
        // Apply the reader's rules before replacing even an unflushed edit.
        var next = values == null ? null : new Entry(_revision, _ids, values);
        if (next != null && !Valid(next)) return false;
        _entry = next;
        Pending = true;
        return true;
    }

    public void Complete(CharacterSheetViewMessage response, string[] submitted, bool conflict = false)
    {
        if (!response.Success) return;
        _ids = EditableIds(response);
        _revision = response.Revision;
        if (_entry != null && submitted != null)
        {
            // Never relabel text typed during a save if the reply changed the editable fields.
            // Keep the original entry for copying and use the new IDs for subsequent edits.
            if (Values.SequenceEqual(submitted)) Stage(null);
            else if (!conflict && _entry.Ids.SequenceEqual(_ids)) Stage(Values);
        }
        Flush();
    }

    public void Discard(bool all = false)
    {
        // A completed discard must never race a rename from the previous autosave.
        WaitForWriter();
        _entry = null;
        if (all) _earlier = [];
        Pending = false;
        try { Persist(); }
        finally
        {
            if (all) DiscardRecoveryCopies();
        }
    }

    private void DiscardRecoveryCopies()
    {
        // A crash or a damaged file can leave plain-text answers outside the version list.
        var directory = new DirectoryInfo(Path.GetDirectoryName(_path));
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        var prefix = Path.GetFileName(_path) + ".";
        Exception failure = null;
        foreach (var file in directory.EnumerateFiles(prefix + "*"))
        {
            if (!file.Name.StartsWith(prefix, StringComparison.Ordinal) || !IsRecoveryCopy(file.Name.Split('.'))) continue;
            try
            {
                if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint)) file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failure ??= ex;
            }
        }
        if (failure != null) throw new IOException("Could not remove all character sheet draft copies.", failure);
    }

    public void Flush()
    {
        WaitForWriter();
        if (Pending) Persist();
    }

    // Only the UI thread changes draft state. The worker gets a fixed snapshot and a path.
    public bool Writing => _writer != null;
    public bool WriteCompleted => _writer?.IsCompleted == true;

    public void BeginWrite()
    {
        if (!Pending || Writing) return;
        var write = Snapshot();
        var path = _path;
        _writer = Task.Run(() => WriteFile(path, write));
    }

    public void FinishWrite()
    {
        var writer = _writer;
        if (writer == null) return;
        _writer = null;
        Accept(writer.GetAwaiter().GetResult());
    }

    private void WaitForWriter()
    {
        // Save, discard, switching sheets and disconnect must settle any previous write first.
        // On failure the current edit is still pending, so the explicit operation can retry it.
        try { FinishWrite(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void Persist() => Accept(WriteFile(_path, Snapshot()));

    private Write Snapshot()
    {
        var next = _entry ?? _earlier.FirstOrDefault();
        if (next == null) return new Write(null, null);
        var earlier = _entry == null ? _earlier[1..] : _earlier;
        if (Pending && _entry != null && earlier.Length >= MaxVersions) earlier = earlier[..(MaxVersions - 1)];
        return new Write(_entry, earlier.Length == 0 ? next : next with { Earlier = earlier });
    }

    private void Accept(Write write)
    {
        // Only a successful write can evict an older version. Typing during it stays pending.
        if (write.Active != null) _earlier = write.Document.Earlier ?? [];
        Pending = !ReferenceEquals(write.Active, _entry);
    }

    private static Write WriteFile(string path, Write write)
    {
        if (write.Document == null)
        {
            try { File.Delete(path); }
            catch (DirectoryNotFoundException) { } // A quick discard can precede the first flush.
            return write;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(write.Document));
            File.Move(temp, path, overwrite: true);
            return write;
        }
        finally { File.Delete(temp); }
    }
}
