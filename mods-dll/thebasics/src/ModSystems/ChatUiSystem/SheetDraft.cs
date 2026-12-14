using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using thebasics.Models;

namespace thebasics.ModSystems.ChatUiSystem;

internal sealed class SheetDraft
{
    private sealed record Entry(string Revision, string[] Ids, string[] Values);
    private readonly string _path;
    private readonly string[] _ids;
    private string _revision;
    private Entry _entry;

    public SheetDraft(string root, string server, string account, CharacterSheetViewMessage view)
    {
        var key = JsonSerializer.SerializeToUtf8Bytes(new { server, view.WorldKey, account, view.TargetPlayerUid, view.CharacterId, view.IsAdminView });
        _path = Path.Combine(root, Convert.ToHexString(SHA256.HashData(key)) + ".json");
        _ids = view.Fields.Where(field => field.CanEdit).Select(field => field.FieldId).ToArray();
        _revision = view.Revision;
        PruneLeftovers(root);
        if (!File.Exists(_path)) return;

        try
        {
            var saved = JsonSerializer.Deserialize<Entry>(File.ReadAllText(_path));
            if (string.IsNullOrWhiteSpace(saved?.Revision) || saved.Ids == null || saved.Values == null ||
                saved.Ids.Length != saved.Values.Length || saved.Ids.Any(string.IsNullOrWhiteSpace) ||
                saved.Values.Any(value => value == null))
                throw new JsonException();
            _entry = saved;
        }
        catch (JsonException)
        {
            // Preserve any recoverable text, but allow new drafts for this character.
            var invalid = _path + "." + Guid.NewGuid().ToString("N") + ".invalid";
            File.Move(_path, invalid);
            File.SetLastWriteTimeUtc(invalid, DateTime.UtcNow);
        }
    }

    // Never expire a player's usable draft. Only remove old files created by failed writes or parsing.
    private static void PruneLeftovers(string root)
    {
        if (!Directory.Exists(root)) return;
        var cutoff = DateTime.UtcNow.AddDays(-30);
        try
        {
            foreach (var file in new DirectoryInfo(root).EnumerateFiles("*.json.*"))
            {
                if (file.LastWriteTimeUtc >= cutoff || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var parts = file.Name.Split('.');
                if (parts.Length != 4 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit) ||
                    parts[1] != "json" || !Guid.TryParseExact(parts[2], "N", out _) || parts[3] is not ("tmp" or "invalid")) continue;
                try { file.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public string[] Values => _entry?.Values;
    public bool CanRestore => _entry != null && _entry.Revision == _revision && _entry.Ids.SequenceEqual(_ids);
    public string CopyText() => string.Join(Environment.NewLine, _entry.Ids.Zip(Values, (id, value) => $"{id}: {value}"));

    public bool Pending { get; private set; }

    public void Stage(string[] values)
    {
        _entry = values == null ? null : new Entry(_revision, _ids, values);
        Pending = true;
    }

    public void Complete(bool success, string[] submitted, string revision)
    {
        if (!success || submitted == null) return;
        _revision = revision;
        // Edits made while waiting now build on the accepted save.
        if (_entry != null) Stage(Values.SequenceEqual(submitted) ? null : Values);
        Flush();
    }

    public void Discard()
    {
        // A failed explicit discard must not write the abandoned edit back on close.
        _entry = null;
        Pending = false;
        DeleteFile();
    }

    private void DeleteFile()
    {
        try { File.Delete(_path); }
        catch (DirectoryNotFoundException) { } // A quick discard can precede the first flush.
    }

    public void Flush()
    {
        if (!Pending) return;
        if (_entry == null)
        {
            DeleteFile();
            Pending = false;
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(_entry));
            File.Move(temp, _path, overwrite: true);
            Pending = false;
        }
        finally { File.Delete(temp); }
    }
}
