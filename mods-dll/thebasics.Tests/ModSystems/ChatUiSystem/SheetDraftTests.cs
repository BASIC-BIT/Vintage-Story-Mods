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
        WorldKey = "world",
        CharacterId = "one",
        TargetPlayerUid = "target",
        CanEdit = true,
        Revision = "v1",
        Fields = { new() { FieldId = "bio", CanEdit = true, Value = "saved" }, new() { FieldId = "hidden" } }
    };

    private SheetDraft Open(string server = "host", string account = "me") => new(_root, server, account, _view);

    private SheetDraft Persist(string text)
    {
        var draft = Open();
        draft.Stage([text]);
        draft.Flush();
        return draft;
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Revision\":\"v1\",\"Ids\":[\"bio\"],\"Values\":[]}")]
    [InlineData("{\"Revision\":\"v1\",\"Ids\":[\"bio\"],\"Values\":[null]}")]
    public void MalformedDraftIsKeptAsideAndNewEditsCanBeRecovered(string broken)
    {
        Persist("previous");
        File.WriteAllText(Assert.Single(Directory.GetFiles(_root, "*.json")), broken);
        Assert.Null(Open().Values);
        Assert.Equal(broken, File.ReadAllText(Assert.Single(Directory.GetFiles(_root, "*.invalid"))));
        Persist("replacement");
        Assert.Equal("replacement", Assert.Single(Open().Values));
    }

    [Fact]
    public void OpeningADraftPrunesOnlyOldRecoveryDebris()
    {
        Persist("still needed");
        var saved = Assert.Single(Directory.GetFiles(_root, "*.json"));
        var old = DateTime.UtcNow.AddDays(-31);
        File.SetLastWriteTimeUtc(saved, old);
        var stale = new[] { ".tmp", ".invalid" }.Select(ext => saved + "." + Guid.NewGuid().ToString("N") + ext).ToArray();
        var unrelated = Path.Combine(_root, "other.json." + Guid.NewGuid().ToString("N") + ".tmp");
        foreach (var path in stale.Append(unrelated))
        {
            File.WriteAllText(path, "old");
            File.SetLastWriteTimeUtc(path, old);
        }
        var recent = saved + "." + Guid.NewGuid().ToString("N") + ".invalid";
        File.WriteAllText(recent, "new");

        Assert.Equal("still needed", Assert.Single(Open().Values));
        Assert.All(stale, path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void DiscardBeforeFirstFlushCannotRecreateTheDraft()
    {
        var draft = new SheetDraft(Path.Combine(_root, "new"), "host", "me", _view);
        draft.Stage(["temporary"]);
        draft.Discard();
        draft.Flush();
        Assert.False(draft.Pending);
        Assert.Null(draft.Values);
        Assert.False(Directory.Exists(Path.Combine(_root, "new")));
    }

    [Fact]
    public void DisconnectWithoutCloseRecoversOnlyEditableValuesAndNeverChangesServerView()
    {
        Persist("line one\nline two");
        var reopened = Open();
        Assert.True(reopened.CanRestore);
        Assert.Equal("line one\nline two", Assert.Single(reopened.Values));
        Assert.Equal("saved", _view.Fields[0].Value);
        Assert.True(Open().CanRestore);
    }

    [Fact]
    public void ScopeIncludesEndpointWorldAccountTargetModeAndCharacter()
    {
        Persist("private");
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
        Persist("private");
        _view.Revision = "v2";
        var stale = Open();
        Assert.False(stale.CanRestore);
        Assert.Contains("private", stale.CopyText());
        stale.Discard();
        Assert.Null(Open().Values);
    }

    [Fact]
    public void MatchingServerAnswersOnlyClearTheResolvedVersion()
    {
        Persist("earlier");
        _view.Revision = "v2";
        var draft = Open();
        draft.KeepForLater();
        draft.Stage(["accepted"]);
        draft.Flush();

        _view.Revision = "v3";
        _view.Fields[0].Value = "accepted";
        _view.Fields[1].Value = "read-only change";
        var reopened = Open();
        reopened.RemoveAlreadySaved(_view);
        Assert.Equal("earlier", Assert.Single(reopened.Values));
        Assert.False(reopened.HasEarlierDrafts);
        Assert.Equal("earlier", Assert.Single(Open().Values));
    }

    [Theory]
    [InlineData("bio", "different", false)]
    [InlineData("bio", "answer ", false)]
    [InlineData("other", "answer", false)]
    [InlineData("bio", "answer", true)]
    public void ReconciliationRequiresEveryEditableIdAndAnswerToMatch(string id, string value, bool extraField)
    {
        Persist("answer");
        _view.Revision = "v2";
        _view.Fields[0].FieldId = id;
        _view.Fields[0].Value = value;
        _view.Fields[1].CanEdit = extraField;
        var reopened = Open();
        reopened.RemoveAlreadySaved(_view);
        Assert.Equal("answer", Assert.Single(reopened.Values));
        Assert.Equal("answer", Assert.Single(Open().Values));
    }

    [Fact]
    public void DiscardAndRevertOnlyRemoveTheNewestEdit()
    {
        Persist("first");
        _view.Revision = "v2";
        var second = Open();
        second.KeepForLater();
        second.Stage(["second"]);
        second.Flush();
        _view.Revision = "v3";
        var third = Open();
        third.KeepForLater();
        third.Stage(["third"]);
        third.Flush();

        Assert.Equal("third", Assert.Single(Open().Values));
        third.Stage(null);
        third.Flush();
        var previous = Open();
        Assert.False(previous.CanRestore);
        Assert.Equal("second", Assert.Single(previous.Values));
        previous.Discard();
        var first = Open();
        Assert.False(first.CanRestore);
        Assert.Equal("first", Assert.Single(first.Values));
        first.Discard();
        Assert.Empty(Directory.GetFiles(_root));
    }

    [Fact]
    public void FailureRetainsDraftAndAcknowledgementOnlyClearsSubmittedVersion()
    {
        var draft = Persist("submitted");
        draft.Complete(false, ["submitted"], "v1");
        Assert.True(Open().CanRestore);
        draft.Stage(["later"]);
        draft.Complete(true, ["submitted"], "v2");
        _view.Revision = "v2";
        Assert.True(Open().CanRestore);
        Assert.Equal("later", Assert.Single(Open().Values));
        draft.Complete(true, ["later"], "v3");
        Assert.Null(Open().Values);
    }

    public void Dispose() => Directory.Delete(_root, true);
}
