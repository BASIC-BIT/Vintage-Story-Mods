using System.Collections.Generic;
using ProtoBuf;

namespace thebasics.Models;

[ProtoContract]
public class CharacterSheetSaveRequest
{
    [ProtoMember(1)]
    public string TargetPlayerUid { get; set; } = string.Empty;

    [ProtoMember(2)]
    public bool IsAdminAction { get; set; }

    [ProtoMember(3)]
    public IList<CharacterSheetFieldValueMessage> Fields { get; set; } = new List<CharacterSheetFieldValueMessage>();
    [ProtoMember(4)]
    public long RequestId { get; set; }

    [ProtoMember(5)]
    public string ExpectedRevision { get; set; } = string.Empty;
}
