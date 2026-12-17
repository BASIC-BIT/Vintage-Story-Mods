using ProtoBuf;

namespace thebasics.Models;

[ProtoContract]
public class CharacterSheetFieldValueMessage
{
    [ProtoMember(1)]
    public string FieldId { get; set; } = string.Empty;

    [ProtoMember(2)]
    public string Value { get; set; } = string.Empty;

    // The server can leave this answer alone if it has changed since the editor opened.
    [ProtoMember(3)]
    public bool Unchanged { get; set; }
}
