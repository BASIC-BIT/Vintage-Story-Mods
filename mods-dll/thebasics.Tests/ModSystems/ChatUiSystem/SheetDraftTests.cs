using System;
using System.IO;
using thebasics.Models;
using thebasics.ModSystems.ChatUiSystem;

namespace thebasics.Tests.ModSystems.ChatUiSystem;

public class SheetDraftTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly CharacterSheetViewMessage _view = new()
    {
        WorldKey = "world", CharacterId = "one", TargetPlayerUid = "target", CanEdit = true, Revision = "v1",
        Fields = { new() { FieldId = "bio", CanEdit = true, Value = "saved" }, new() { FieldId = "hidden" } }
    };

    private SheetDraft Open(string server = "host", string account = "me") => new(_root, server, account, _view);

    [Fact]
    public void DisconnectWithoutCloseRecoversOnlyEditableValuesAndNeverChangesServerView()
    {
        Open().Write(["line one\nline two"]);
        var reopened = Open();
        Assert.True(reopened.CanRestore);
        Assert.Equal("line one\nline two", Assert.Single(reopened.Values));
        Assert.Equal("saved", _view.Fields[0].Value);
        Assert.True(Open().CanRestore);
    }

    [Fact]
    public void ScopeIncludesEndpointWorldAccountTargetModeAndCharacter()
    {
        Open().Write(["private"]);
        Assert.Null(Open("other").Values);
        Assert.Null(Open(account: "other").Values);
        _view.WorldKey = "second";
        Assert.Null(Open().Values);
        _view.WorldKey = "world";
        _view.CharacterId = "two";
        Assert.Null(Open().Values);
        _view.CharacterId = "one";
        _view.IsAdminView = true;
        Assert.Null(Open().Values);
        _view.IsAdminView = false;
        _view.TargetPlayerUid = "someone else";
        Assert.Null(Open().Values);
    }

    [Fact]
    public void StaleDraftAllowsCopyAndExplicitDiscardButNotRestore()
    {
        Open().Write(["private"]);
        _view.Revision = "v2";
        var stale = Open();
        Assert.False(stale.CanRestore);
        Assert.Contains("private", stale.CopyText());
        stale.Discard();
        Assert.Null(Open().Values);
    }

    [Fact]
    public void FailureRetainsDraftAndAcknowledgementOnlyClearsSubmittedVersion()
    {
        var draft = Open();
        draft.Write(["submitted"]);
        draft.Complete(false, ["submitted"], "v1");
        Assert.True(Open().CanRestore);
        draft.Write(["later"]);
        draft.Complete(true, ["submitted"], "v2");
        _view.Revision = "v2";
        Assert.True(Open().CanRestore);
        Assert.Equal("later", Assert.Single(Open().Values));
        draft.Complete(true, ["later"], "v3");
        Assert.Null(Open().Values);
    }

    public void Dispose() => Directory.Delete(_root, true);
}
