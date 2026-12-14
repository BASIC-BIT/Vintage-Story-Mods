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
        if (File.Exists(_path))
        {
            _entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(_path));
            if (_entry?.Values == null || _entry.Ids == null || _entry.Values.Length != _entry.Ids.Length)
                throw new JsonException();
        }
    }

    public string[] Values => _entry?.Values;
    public bool CanRestore => _entry != null && _entry.Revision == _revision && _entry.Ids.SequenceEqual(_ids);
    public string CopyText() => string.Join(Environment.NewLine, _entry.Ids.Zip(Values, (id, value) => $"{id}: {value}"));

    public void Complete(bool success, string[] submitted, string revision)
    {
        if (!success || submitted == null) return;
        _revision = revision;
        if (_entry == null) return;
        if (Values.SequenceEqual(submitted)) Discard();
        else Write(Values); // Edits made while waiting now build on the accepted save.
    }

    public void Discard()
    {
        File.Delete(_path);
        _entry = null;
    }

    public void Write(string[] values)
    {
        var entry = new Entry(_revision, _ids, values);
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(entry));
            File.Move(temp, _path, overwrite: true);
            _entry = entry;
        }
        finally { File.Delete(temp); }
    }
}
