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
            File.Move(_path, _path + "." + Guid.NewGuid().ToString("N") + ".invalid");
        }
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
        try { File.Delete(_path); }
        catch (DirectoryNotFoundException) { } // A quick discard can precede the first flush.
        _entry = null;
        Pending = false;
    }

    public void Flush()
    {
        if (!Pending) return;
        if (_entry == null)
        {
            Discard();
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
