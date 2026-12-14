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

    [Theory]
    [InlineData(" ")]
    [InlineData("")]
    public void InvalidFieldIdCannotReplaceAnEarlierDraft(string id)
    {
        Persist("original");
        var file = Assert.Single(Directory.GetFiles(_root));
        var original = File.ReadAllBytes(file);
        _view.Fields[0].FieldId = id;
        var draft = Open();
        draft.KeepForLater();
        draft.Stage(["unrecoverable"]);
        draft.Flush();
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Null(draft.Values);
        Assert.False(draft.Pending);
    }

    [Theory]
    [InlineData("v1", -1)]
    [InlineData("v1", 0)]
    [InlineData("v1", 2)]
    [InlineData(" ", 1)]
    public void InvalidInputCannotReplaceTheLastPendingEdit(string revision, int count)
    {
        _view.Revision = revision;
        var draft = Open();
        if (revision == "v1") draft.Stage(["good"]);
        draft.Stage(count < 0 ? [null!] : Enumerable.Repeat("bad", count).ToArray());
        draft.Flush();
        if (revision == "v1") Assert.Equal("good", Assert.Single(Open().Values));
        else Assert.Empty(Directory.GetFiles(_root));
        Assert.Empty(Directory.GetFiles(_root, "*.invalid"));
    }

    [Fact]
    public void OpeningOneSheetLeavesUnrelatedCleanupForStartup()
    {
        Persist("old scope");
        var original = Assert.Single(Directory.GetFiles(_root));
        File.SetLastWriteTimeUtc(original, DateTime.UtcNow.AddDays(-91));
        Assert.Null(Open(account: "new account").Values);
        Assert.True(File.Exists(original));
        SheetDraft.PruneExpired(_root);
        Assert.False(File.Exists(original));
    }

    [Fact]
    public void StartupPrunesOnlyOldRecoveryDebris()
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

        SheetDraft.PruneExpired(_root);
        Assert.Equal("still needed", Assert.Single(Open().Values));
        Assert.All(stale, path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(recent));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpiredHistoryIsCleanedUpWithoutReopeningTheOriginalScope(bool admin)
    {
        _view.IsAdminView = admin;
        Persist("first");
        _view.Revision = "v2";
        var next = Open();
        next.KeepForLater();
        next.Stage(["second"]);
        next.Flush();
        var abandoned = Assert.Single(Directory.GetFiles(_root));
        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(abandoned, now.AddDays(-89));
        _view.IsAdminView = false;
        _view.CharacterId = "new character";
        var fresh = Open("new-address");
        Assert.Null(fresh.Values);
        fresh.Stage(["recent"]);
        fresh.Flush();
        Assert.True(File.Exists(abandoned));

        File.SetLastWriteTimeUtc(abandoned, now.AddDays(-91));
        var unrelated = Path.Combine(_root, new string('A', 64) + ".json");
        File.WriteAllText(unrelated, "{}");
        File.SetLastWriteTimeUtc(unrelated, now.AddDays(-91));

        SheetDraft.PruneExpired(_root);
        Assert.Equal("recent", Assert.Single(Open("new-address").Values));
        Assert.False(File.Exists(abandoned));
        Assert.True(File.Exists(unrelated));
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
    public void RepeatedConflictsRetainTheNewestThreeDraftsInOrder()
    {
        Persist("answer 1");
        for (var index = 2; index <= 10; index++)
        {
            _view.Revision = "v" + index;
            var draft = Open();
            draft.KeepForLater();
            draft.Stage(["answer " + index]);
            draft.Flush();
        }

        foreach (var index in new[] { 10, 9, 8 })
        {
            var next = Open();
            Assert.Equal("answer " + index, Assert.Single(next.Values));
            next.Discard();
        }
        Assert.Null(Open().Values);
    }

    [Fact]
    public void AFullHistorySurvivesAnAbandonedEditAndAFailedWrite()
    {
        Persist("oldest");
        foreach (var value in new[] { "middle", "newest" })
        {
            _view.Revision = value;
            var next = Open();
            next.KeepForLater();
            next.Stage([value]);
            next.Flush();
        }

        var path = Assert.Single(Directory.GetFiles(_root));
        var original = File.ReadAllBytes(path);
        var editor = Open();
        editor.KeepForLater();
        editor.Stage(["typed"]);
        editor.Stage(null);
        editor.Flush();
        Assert.Equal(original, File.ReadAllBytes(path));

        editor.Stage(["retry"]);
        File.Move(path, path + ".original");
        Directory.CreateDirectory(path);
        var error = Record.Exception(editor.Flush);
        Assert.True(error is IOException or UnauthorizedAccessException);
        Directory.Move(path, path + ".blocker");
        File.Move(path + ".original", path);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.True(editor.Pending);
        editor.Discard();
        Assert.Equal(original, File.ReadAllBytes(path));

        editor.Stage(["fourth"]);
        editor.Flush();
        Assert.Equal(3, editor.Count);
        editor.Discard();
        Assert.Equal(2, Open().Count);
        Assert.Equal("newest", Assert.Single(Open().Values));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyDiscardAllRemovesThisSheetsQuarantinedAndTemporaryCopies(bool all)
    {
        Persist("broken");
        var path = Assert.Single(Directory.GetFiles(_root));
        File.AppendAllText(path, "{");
        var draft = Open();
        Assert.True(draft.Quarantined);
        var invalid = Assert.Single(Directory.GetFiles(_root, "*.invalid"));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, "unfinished edit");
        draft.Stage(["first"]);
        draft.Flush();
        Assert.True(draft.KeepForLater());
        draft.Stage(["second"]);
        draft.BeginWrite();

        draft.Discard(all);

        Assert.False(draft.Writing);
        Assert.Equal(all ? 0 : 1, Open().Count);
        Assert.Equal(!all, File.Exists(invalid));
        Assert.Equal(!all, File.Exists(temp));
    }

    [Fact]
    public void DiscardAllLeavesOtherScopesAndUnrecognizedFilesAlone()
    {
        var draft = Persist("this sheet");
        var path = Assert.Single(Directory.GetFiles(_root));
        var other = Open(account: "other");
        other.Stage(["other sheet"]);
        other.Flush();
        var otherPath = Assert.Single(Directory.GetFiles(_root).Except([path]));
        var suffix = "." + Guid.NewGuid().ToString("N");
        string[] keep = [otherPath + suffix + ".tmp", otherPath + suffix + ".invalid",
            path + ".manual.tmp", path + suffix + ".invalid.backup", path + suffix + ".other", path + ".tmp"];
        foreach (var file in keep) File.WriteAllText(file, "keep");

        draft.Discard(all: true);

        Assert.False(File.Exists(path));
        Assert.All(keep, file => Assert.Equal("keep", File.ReadAllText(file)));
        Assert.Equal("other sheet", Assert.Single(Open(account: "other").Values));
    }

    [Fact]
    public void DiscardAllReportsALockedCopyAndTriesTheRemainingFiles()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows denies deletion while this handle is open.
        var draft = Persist("this sheet");
        var path = Assert.Single(Directory.GetFiles(_root));
        var locked = path + "." + Guid.NewGuid().ToString("N") + ".invalid";
        var other = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (File.Create(locked))
        {
            File.WriteAllText(other, "other");
            Assert.ThrowsAny<IOException>(() => draft.Discard(all: true));
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(other));
        }

        draft.Discard(all: true);
        Assert.False(File.Exists(locked));
    }

    [Fact]
    public void DiscardAllBeforeFirstFlushNeedsNoDirectory()
    {
        var draft = Open();
        draft.Stage(["new"]);
        Directory.Delete(_root);
        try
        {
            draft.Discard(all: true);
            Assert.False(Directory.Exists(_root));
            Assert.False(draft.Pending);
        }
        finally { Directory.CreateDirectory(_root); }
    }

    [Fact]
    public void DiscardAllOnlyClearsTheSelectedAccountAndCharacter()
    {
        Persist("first");
        var other = Open(account: "other");
        other.Stage(["other account"]);
        other.Flush();
        _view.CharacterId = "two";
        Persist("other character");
        _view.CharacterId = "one";
        _view.Revision = "v2";
        var editor = Open();
        editor.KeepForLater();
        editor.Stage(["second"]);
        editor.Flush();
        editor.Stage(["in progress"]);
        editor.Discard(all: true);
        editor.Flush();
        Assert.Equal(0, Open().Count);
        Assert.Equal("other account", Assert.Single(Open(account: "other").Values));
        _view.CharacterId = "two";
        Assert.Equal("other character", Assert.Single(Open().Values));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteInFlightCannotOverwriteAnAcknowledgementOrALaterEdit(bool typedMore)
    {
        var draft = Open();
        draft.Stage(["sent"]);
        draft.BeginWrite();
        if (typedMore) draft.Stage(["newer"]);
        draft.BeginWrite();
        Assert.True(draft.Writing);
        _view.Revision = "v2";
        draft.Complete(_view, ["sent"]);
        Assert.False(draft.Writing);
        Assert.False(draft.Pending);
        if (typedMore)
        {
            var stored = Open();
            Assert.True(stored.CanRestore);
            Assert.Equal("newer", Assert.Single(stored.Values));
        }
        else Assert.Empty(Directory.GetFiles(_root));
    }

    [Fact]
    public void ABackgroundWriteAcknowledgesOnlyItsSnapshot()
    {
        var draft = Open();
        draft.Stage(["first"]);
        draft.BeginWrite();
        draft.Stage(["next"]);
        draft.BeginWrite();
        draft.FinishWrite();
        Assert.Equal("first", Assert.Single(Open().Values));
        Assert.True(draft.Pending);
        Assert.False(draft.Writing);
        draft.Flush();
        Assert.Equal("next", Assert.Single(Open().Values));
    }

    [Fact]
    public void AFailedBackgroundWriteDoesNotPreventSavingNewerTextOnClose()
    {
        var folder = Path.Combine(_root, "blocked");
        File.WriteAllText(folder, "blocked");
        var draft = new SheetDraft(folder, "host", "me", _view);
        draft.Stage(["earlier"]);
        draft.BeginWrite();
        Assert.True(SpinWait.SpinUntil(() => draft.WriteCompleted, TimeSpan.FromSeconds(15)));
        File.Delete(folder);
        draft.Stage(["latest"]);
        draft.Flush();
        Assert.False(draft.Writing);
        Assert.False(draft.Pending);
        Assert.Equal("latest", Assert.Single(new SheetDraft(folder, "host", "me", _view).Values));
    }

    [Fact]
    public void KeepingAnEmptyOrUnwrittenDraftLeavesThePendingEditAlone()
    {
        var draft = Open();
        draft.KeepForLater();
        Assert.Equal(0, draft.Count);
        draft.Stage(["unsent"]);
        draft.KeepForLater();
        Assert.True(draft.Pending);
        Assert.False(draft.HasEarlierDrafts);
        draft.Flush();
        Assert.Equal("unsent", Assert.Single(Open().Values));
    }

    [Fact]
    public void FailureRetainsDraftAndAcknowledgementOnlyClearsSubmittedVersion()
    {
        var draft = Persist("submitted");
        _view.Success = false;
        draft.Complete(_view, ["submitted"]);
        Assert.True(Open().CanRestore);
        draft.Stage(["later"]);
        _view.Success = true;
        _view.Revision = "v2";
        draft.Complete(_view, ["submitted"]);
        Assert.True(Open().CanRestore);
        Assert.Equal("later", Assert.Single(Open().Values));
        _view.Revision = "v3";
        draft.Complete(_view, ["later"]);
        Assert.Null(Open().Values);
    }

    public void Dispose() => Directory.Delete(_root, true);
}
