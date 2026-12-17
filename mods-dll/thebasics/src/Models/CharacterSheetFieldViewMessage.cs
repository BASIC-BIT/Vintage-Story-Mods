using System.Collections.Generic;
using ProtoBuf;

namespace thebasics.Models;

[ProtoContract]
public class CharacterSheetFieldViewMessage
{
    [ProtoMember(1)]
    public string FieldId { get; set; } = string.Empty;

    // Only the server needs the destination to check a save. It is not part of the wire format.
    [ProtoIgnore]
    internal string RevisionBinding { get; set; } = string.Empty;

    [ProtoMember(2)]
    public string Label { get; set; } = string.Empty;

    [ProtoMember(3)]
    public string Type { get; set; } = string.Empty;

    [ProtoMember(4)]
    public string Value { get; set; } = string.Empty;

    [ProtoMember(5)]
    public bool Optional { get; set; }

    [ProtoMember(6)]
    public int MaxLength { get; set; }

    [ProtoMember(7)]
    public IList<string> Options { get; set; } = new List<string>();

    [ProtoMember(8)]
    public bool CanEdit { get; set; }

    [ProtoMember(9)]
    public string Visibility { get; set; } = string.Empty;

    [ProtoMember(10)]
    public int EditorRows { get; set; }

    /// <summary>
    /// Layout placement for this field. See <c>CharacterSheetLayoutSections</c>.
    /// Lets admins put any field next to the headshot (HeaderSide) or in the scrollable body (Body, the default).
    /// </summary>
    [ProtoMember(13)]
    public string LayoutSection { get; set; } = string.Empty;

    /// <summary>
    /// Horizontal width hint in the body section. See <c>CharacterSheetFieldWidths</c>.
    /// Two consecutive Half fields share a row; everything else takes the full row width.
    /// </summary>
    [ProtoMember(14)]
    public string Width { get; set; } = string.Empty;
}
