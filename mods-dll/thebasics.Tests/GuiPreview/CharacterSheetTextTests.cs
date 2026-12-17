using System.Reflection;
using TheBasics.GuiPreview;
using thebasics.Gui;
using thebasics.Models;
using thebasics.ModSystems.ChatUiSystem;
using thebasics.ModSystems.CharacterSheets.Models;
using Vintagestory.API.Client;
using Xunit;

namespace thebasics.Tests.GuiPreview;

[Collection("Standalone GUI")]
public class CharacterSheetTextTests
{
    private static CharacterSheetViewMessage EditableSheet() => new()
    {
        CanEdit = true,
        WorldKey = "world",
        TargetPlayerUid = "alice",
        Revision = "v1",
        Fields = { new() { FieldId = "bio", Label = "Background", Type = CharacterSheetFieldTypes.LongString, CanEdit = true } }
    };

    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static GuiElementTextArea Area(CharacterSheetDialog dialog) => ((Dictionary<int, GuiElementTextArea>)typeof(CharacterSheetDialog)
        .GetField("_textAreas", PrivateInstance)!.GetValue(dialog)!)[0];

    private static void Invoke(CharacterSheetDialog dialog, string method) =>
        typeof(CharacterSheetDialog).GetMethod(method, PrivateInstance)!.Invoke(dialog, null);

    private static void FinishAutosave(PreviewHost host, CharacterSheetDialog dialog, SheetDraft draft)
    {
        Assert.True(draft.Writing);
        Assert.True(SpinWait.SpinUntil(() => draft.WriteCompleted, TimeSpan.FromSeconds(15)));
        host.RenderGuiDialog(dialog, 0);
        Assert.False(draft.Writing);
    }

    private static void AnswerDiscard(PreviewHost host, bool confirm)
    {
        var dialog = Assert.Single(host.Api.Gui.OpenedGuis.OfType<GuiDialogConfirm>());
        var answer = (Action<bool>)typeof(GuiDialogConfirm).GetField("DidPressButton", PrivateInstance)!.GetValue(dialog)!;
        answer(confirm);
        dialog.TryClose();
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void Typing_survives_disconnect_and_restore_waits_for_explicit_save(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        var view = EditableSheet();
        CharacterSheetSaveRequest? sent = null;
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        CharacterSheetDialog Dialog() => new(host.Api, view, request => sent = request, draftFactory: Open);
        try
        {
            using (var first = Dialog())
            {
                Assert.Null(Open(view).Values);
                Area(first).OnFocusGained();
                Area(first).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'Z' });
                Assert.Null(Open(view).Values);
            }
            Assert.Equal("Z", Assert.Single(Open(view).Values));
            using var next = Dialog();
            host.RenderGuiDialog(next, 0);
            var commandCount = host.Canvas.Commands.Count;
            next.SetView(EditableSheet()); // The server refresh follows the cached preview.
            Assert.Contains(host.Canvas.Commands.Skip(commandCount), command => command.ToString()!.Contains("op = delete"));
            Invoke(next, "RecoverDraft");
            Assert.Equal("Z", Area(next).GetText());
            Assert.Null(sent);
            Invoke(next, "OnSave");
            Assert.Equal("v1", sent!.ExpectedRevision);
            next.OnRequestFailed();
            Assert.True(Open(view).CanRestore);
            Invoke(next, "OnSave");
            view.IsSaveResponse = true;
            view.Fields[0].Value = "Z";
            next.SetView(view);
            Assert.Null(Open(view).Values);
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Returning_to_saved_text_only_keeps_a_draft_if_a_save_is_pending(bool saving)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        var view = EditableSheet();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var draft = Open(view);
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => { }, draftFactory: _ => draft);
            var area = Area(dialog);
            area.OnFocusGained();
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'Z' });
            host.SetClock(450);
            host.RenderGuiDialog(dialog, 0);
            FinishAutosave(host, dialog, draft);
            Assert.Equal("Z", Assert.Single(Open(view).Values));
            if (saving) Invoke(dialog, "OnSave");
            area.OnKeyDown(host.Api, new KeyEvent { KeyCode = (int)GlKeys.BackSpace });
            Assert.Equal("", area.GetText());
            if (!saving)
            {
                host.SetClock(900);
                host.RenderGuiDialog(dialog, 0);
                FinishAutosave(host, dialog, draft);
                Assert.Null(Open(view).Values);
                return;
            }

            view.Fields[0].Value = "Z";
            view.Revision = "v2";
            view.IsSaveResponse = true;
            dialog.SetView(view);
            Assert.True(Open(view).CanRestore);
            Assert.Equal("", Assert.Single(Open(view).Values));
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unreadable_draft_warns_once_and_new_typing_still_recovers(bool cached)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var view = EditableSheet();
            var draft = Open(view);
            draft.Stage(["old"]);
            draft.Flush();
            var file = Assert.Single(root.GetFiles("*.json"));
            File.WriteAllText(file.FullName, "{truncated");
            using (var dialog = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("No automatic save"), draftFactory: Open, cached: cached))
            {
                Assert.True(dialog.TryOpen());
                var notice = Assert.Single(host.Api.Gui.OpenedGuis.OfType<CharacterSheetMessageDialog>());
                Assert.True(notice.DrawOrder > dialog.DrawOrder);
                notice.TryClose();
                dialog.SetView(EditableSheet());
                Assert.Empty(host.Api.Gui.OpenedGuis.OfType<CharacterSheetMessageDialog>());
                Area(dialog).OnFocusGained();
                Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
            }
            Assert.Equal("{truncated", File.ReadAllText(Assert.Single(root.GetFiles("*.invalid")).FullName));
            Assert.Equal("X", Assert.Single(Open(view).Values));
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void Invalid_field_warns_once_without_losing_typed_text(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var view = EditableSheet();
            view.Fields[0].FieldId = "";
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("No automatic save"),
                draftFactory: message => new SheetDraft(root.FullName, "host", "alice", message));
            Assert.True(dialog.TryOpen());
            var area = Area(dialog);
            area.OnFocusGained();
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
            Assert.Single(host.Api.Gui.OpenedGuis.OfType<CharacterSheetMessageDialog>()).TryClose();
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
            Assert.Equal("AB", area.GetText());
            Assert.Empty(host.Api.Gui.OpenedGuis.OfType<CharacterSheetMessageDialog>());
            host.SetClock(450);
            host.RenderGuiDialog(dialog, 0);
            Assert.Empty(root.GetFiles());
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("readonly")]
    [InlineData("rename")]
    [InlineData("rename-while-typing")]
    public void Save_reply_with_changed_fields_keeps_answers_under_their_own_ids(string change)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var view = EditableSheet();
            var reply = EditableSheet();
            reply.IsSaveResponse = true;
            reply.Revision = "v2";
            reply.Fields[0].Value = "A";
            var extra = new CharacterSheetFieldViewMessage { FieldId = "extra", Label = "Extra", CanEdit = true, Value = "server" };
            if (change == "add") reply.Fields.Add(extra);
            else if (change == "remove") view.Fields.Add(extra);
            else if (change == "readonly")
            {
                view.Fields.Add(extra);
                reply.Fields.Add(new CharacterSheetFieldViewMessage { FieldId = "extra", Label = "Extra", Value = "server" });
            }
            else reply.Fields[0].FieldId = "renamed";

            string next;
            using (var dialog = new CharacterSheetDialog(host.Api, view, _ => { }, draftFactory: Open))
            {
                Area(dialog).OnFocusGained();
                Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
                Invoke(dialog, "OnSave");
                if (change == "rename-while-typing")
                    Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
                dialog.SetView(reply);
                if (change == "rename-while-typing")
                {
                    Assert.Null(dialog.SingleComposer.GetElement("saveButton"));
                    Assert.False(Open(reply).CanRestore);
                    Invoke(dialog, "RecoverDraft");
                    Assert.Equal("bio: AB", host.Api.Input.ClipboardText);
                    Invoke(dialog, "OpenSavedSheet");
                }
                else Assert.Null(Open(reply).Values);

                Area(dialog).OnFocusGained();
                Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'C' });
                next = Area(dialog).GetText();
                Assert.Contains("C", next);
            }

            var stored = Open(reply);
            Assert.True(stored.CanRestore);
            Assert.Equal(change == "add" ? new[] { next, "server" } : new[] { next }, stored.Values);
            Assert.Empty(root.GetFiles("*.invalid"));
            if (change == "rename-while-typing")
            {
                stored.Discard();
                Assert.Equal("bio: AB", Open(reply).CopyText());
            }
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void Stale_save_keeps_the_last_keystroke_on_normal_close_and_opens_the_copy_prompt(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        var newer = EditableSheet();
        newer.Revision = "v2";
        newer.Fields[0].Value = "newer";
        CharacterSheetSaveRequest? sent = null;
        try
        {
            using (var dialog = new CharacterSheetDialog(host.Api, EditableSheet(), request => sent = request, draftFactory: Open))
            {
                Assert.True(dialog.TryOpen());
                var area = Area(dialog);
                area.OnFocusGained();
                area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
                dialog.SetView(newer);
                Assert.Equal("X", Area(dialog).GetText());
                Invoke(dialog, "OnSave");
                Assert.Equal("v1", sent!.ExpectedRevision);
                Assert.Equal("X", Assert.Single(Open(newer).Values));
                area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'Y' });
                Assert.True(dialog.OnSaveRejected(CharacterSheetViewMessage.ErrorCodeStale));
                Assert.False(dialog.SingleComposer.GetButton("saveButton").Enabled);
                area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'Z' });
                Assert.True(dialog.TryClose());
            }

            Assert.False(Open(newer).CanRestore);
            using var next = new CharacterSheetDialog(host.Api, newer, _ => Assert.Fail("No automatic save"), draftFactory: Open);
            Invoke(next, "RecoverDraft");
            Assert.Equal("bio: XYZ", host.Api.Input.ClipboardText);
            Invoke(next, "DiscardDraft");
            Assert.Equal("XYZ", Assert.Single(Open(newer).Values));
            AnswerDiscard(host, false);
            Assert.Equal("XYZ", Assert.Single(Open(newer).Values));
            Invoke(next, "DiscardDraft");
            AnswerDiscard(host, true);
            Assert.Equal("newer", Area(next).GetText());
            Assert.Null(Open(newer).Values);
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parent_close_survives_a_character_switch_without_discarding_either_draft(bool confirm)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var first = EditableSheet();
            var next = EditableSheet();
            next.CharacterId = "second";
            var saved = Open(next);
            saved.Stage(["other"]);
            saved.Flush();
            using var dialog = new CharacterSheetDialog(host.Api, first, _ => Assert.Fail("Unexpected save"), draftFactory: Open);
            Assert.True(dialog.TryOpen());
            Area(dialog).OnFocusGained();
            Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
            var closed = 0;
            Assert.False(dialog.TryCloseFromParent(() => closed++));
            var original = Assert.Single(host.Api.Gui.OpenedGuis.OfType<GuiDialogConfirm>());
            var staleClick = (Action<bool>)typeof(GuiDialogConfirm).GetField("DidPressButton", PrivateInstance)!.GetValue(original)!;
            dialog.SetView(next);
            Assert.False(original.IsOpened());
            staleClick(true);
            Assert.Equal(0, closed);
            Assert.True(dialog.IsOpened());
            Assert.Equal("other", Assert.Single(Open(next).Values));
            AnswerDiscard(host, confirm);
            Assert.Equal(confirm ? 1 : 0, closed);
            Assert.Equal(!confirm, dialog.IsOpened());
            Assert.Equal("A", Assert.Single(Open(first).Values));
            Assert.Equal("other", Assert.Single(Open(next).Values));
            if (!confirm)
            {
                Invoke(dialog, "RecoverDraft");
                Assert.Equal("other", Area(dialog).GetText());
                Assert.False(dialog.TryClose());
                AnswerDiscard(host, true);
                Assert.Equal(0, closed);
            }
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pending_close_keeps_unsaved_text_when_a_switch_cannot_back_it_up(bool admin)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var first = EditableSheet();
            first.IsAdminView = admin;
            var next = EditableSheet();
            next.CharacterId = "second";
            var folder = Path.Combine(root.FullName, "blocked");
            File.WriteAllText(folder, "blocked");
            SheetDraft Open(CharacterSheetViewMessage view) => new(folder, "host", "alice", view);
            using var dialog = new CharacterSheetDialog(host.Api, first, _ => Assert.Fail("Unexpected save"), draftFactory: Open);
            Assert.True(dialog.TryOpen());
            Area(dialog).OnFocusGained();
            Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
            Assert.False(dialog.TryCloseFromParent(() => Assert.Fail("Canceled close")));
            var prompt = Assert.Single(host.Api.Gui.OpenedGuis.OfType<GuiDialogConfirm>());
            dialog.SetView(next);
            Assert.Same(prompt, Assert.Single(host.Api.Gui.OpenedGuis.OfType<GuiDialogConfirm>()));
            AnswerDiscard(host, false);
            Assert.Equal("A", Area(dialog).GetText());
            Assert.True(dialog.IsOpened());
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_draft_writes_warn_on_explicit_retry_and_after_recovery(bool save)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        var folder = Path.Combine(root.FullName, "drafts");
        var view = EditableSheet();
        int Warnings() => host.RecordedEffects.Count(effect => effect == "ingame-error:sheetdraft");
        try
        {
            var draft = new SheetDraft(folder, "host", "alice", view);
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => { }, draftFactory: _ => draft);
            Assert.True(dialog.TryOpen());
            var area = Area(dialog);
            area.OnFocusGained();
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
            File.WriteAllText(folder, "blocked");
            void Render(long time)
            {
                host.SetClock(time);
                host.RenderGuiDialog(dialog, 0);
                FinishAutosave(host, dialog, draft);
            }
            Render(500);
            Render(6000);
            Assert.Equal(1, Warnings());
            if (save)
            {
                Invoke(dialog, "OnSave");
                Assert.Equal(2, Warnings());
                dialog.OnRequestFailed();
            }
            File.Delete(folder);
            Render(12000);
            Assert.False(draft.Pending);
            Directory.Move(folder, folder + ".original");
            File.WriteAllText(folder, "blocked again");
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
            Render(13000);
            Assert.Equal(save ? 3 : 2, Warnings());
            Assert.Equal("AB", area.GetText());
            File.Delete(folder);
            Render(19000);
            var reopened = new SheetDraft(folder, "host", "alice", view);
            Assert.Equal("AB", Assert.Single(reopened.Values));
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void Open_saved_sheet_explains_a_blocked_write_and_works_on_retry(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        var folder = Path.Combine(root.FullName, "drafts");
        try
        {
            var view = EditableSheet();
            var draft = new SheetDraft(folder, "host", "alice", view);
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => { }, draftFactory: _ => draft);
            Assert.True(dialog.TryOpen());
            File.WriteAllText(folder, "blocked");
            Area(dialog).OnFocusGained();
            Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
            Invoke(dialog, "OnSave");
            Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
            var changed = EditableSheet();
            changed.IsSaveResponse = true;
            changed.Revision = "v2";
            changed.Fields[0].FieldId = "renamed";
            dialog.SetView(changed);
            Invoke(dialog, "OpenSavedSheet");
            Assert.True(draft.Pending);
            Assert.Single(host.Api.Gui.OpenedGuis.OfType<CharacterSheetMessageDialog>()).TryClose();
            File.Delete(folder);
            Invoke(dialog, "OpenSavedSheet");
            Assert.Equal("", Area(dialog).GetText());
            Assert.False(draft.Pending);
            Assert.Equal("AB", Assert.Single(new SheetDraft(folder, "host", "alice", changed).Values));
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void Typing_groups_writes_and_switching_character_flushes_the_previous_scope(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        var view = EditableSheet();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var draft = Open(view);
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("No automatic save"),
                draftFactory: message => ReferenceEquals(message, view) ? draft : Open(message));
            var area = Area(dialog);
            area.OnFocusGained();
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
            host.SetClock(200);
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
            host.RenderGuiDialog(dialog, 0);
            Assert.Null(Open(view).Values);
            host.SetClock(410);
            host.RenderGuiDialog(dialog, 0);
            FinishAutosave(host, dialog, draft);
            Assert.Equal("AB", Assert.Single(Open(view).Values));
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'C' });
            Assert.Equal("AB", Assert.Single(Open(view).Values));
            var other = EditableSheet();
            other.CharacterId = "second";
            dialog.SetView(other);
            Assert.Equal("ABC", Assert.Single(Open(view).Values));
            Assert.Null(Open(other).Values);
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Locked_draft_warns_but_still_allows_opening_the_saved_sheet_or_closing(bool closing)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var view = EditableSheet();
            var saved = Open(view);
            saved.Stage(["pending"]);
            saved.Flush();
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("Discard must not save"), draftFactory: Open);
            Assert.True(dialog.TryOpen());
            // A directory at the original file path makes deletion fail on all platforms.
            var path = Assert.Single(Directory.GetFiles(root.FullName));
            File.Move(path, path + ".original");
            Directory.CreateDirectory(path);
            if (closing)
            {
                Invoke(dialog, "RecoverDraft");
                Assert.False(dialog.TryClose());
                AnswerDiscard(host, true);
                Assert.False(dialog.IsOpened());
            }
            else
            {
                Invoke(dialog, "DiscardDraft");
                AnswerDiscard(host, true);
                Assert.True(dialog.IsOpened());
                Assert.Equal("", Area(dialog).GetText());
            }
            Assert.Single(host.Api.Gui.OpenedGuis.OfType<CharacterSheetMessageDialog>()).TryClose();
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void Copying_a_conflicted_draft_keeps_both_versions_and_sends_nothing(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        var view = EditableSheet();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            const string text = "first line\nsecond line";
            var saved = Open(view);
            saved.Stage([text]);
            saved.Flush();
            view.Revision = "v2";
            view.Fields[0].Value = "newer";
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("Copy must not save"), draftFactory: Open);
            host.RenderGuiDialog(dialog, 0);
            host.ClipboardReadOnly = true;
            Invoke(dialog, "RecoverDraft");
            Assert.Equal("", host.Api.Input.ClipboardText);
            Assert.Equal(text, Assert.Single(Open(view).Values));
            host.ClipboardReadOnly = false;
            Invoke(dialog, "RecoverDraft");
            Assert.Equal("bio: " + text, host.Api.Input.ClipboardText);
            Assert.Equal("newer", view.Fields[0].Value);
            Assert.Equal(text, Assert.Single(Open(view).Values));
            Assert.False(Open(view).CanRestore);
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0, false)]
    [InlineData(1.0, true)]
    public void Failed_last_write_after_a_conflict_never_discards_the_recoverable_text(double scale, bool blockedThroughClose)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var view = EditableSheet();
            var current = EditableSheet();
            current.Revision = "v2";
            using (var dialog = new CharacterSheetDialog(host.Api, view, _ => { }, draftFactory: Open))
            {
                Assert.True(dialog.TryOpen());
                var area = Area(dialog);
                area.OnFocusGained();
                area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
                Invoke(dialog, "OnSave");
                Assert.True(dialog.OnSaveRejected(CharacterSheetViewMessage.ErrorCodeStale));
                area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
                // Block the atomic rename until the close prompt is visible.
                var path = Assert.Single(Directory.GetFiles(root.FullName));
                File.Move(path, path + ".original");
                Directory.CreateDirectory(path);
                Assert.False(dialog.TryClose());
                if (blockedThroughClose) AnswerDiscard(host, true);
                Directory.Move(path, path + ".blocker");
                File.Move(path + ".original", path);
                if (!blockedThroughClose) AnswerDiscard(host, true);

                Assert.False(dialog.IsOpened());
                var next = Open(current);
                Assert.Equal(blockedThroughClose ? "A" : "AB", Assert.Single(next.Values));
                next.KeepForLater();
                next.Stage(["new edit"]);
                next.Flush();
                // A closed dialog can be disposed after a later editor disconnects.
            }

            var reopened = Open(current);
            Assert.True(reopened.CanRestore);
            Assert.Equal("new edit", Assert.Single(reopened.Values));
            reopened.Discard();
            Assert.Equal(blockedThroughClose ? "A" : "AB", Assert.Single(Open(view).Values));
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public void Opening_the_saved_sheet_keeps_the_conflict_through_another_disconnect_and_save(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var view = EditableSheet();
            var draft = Open(view);
            draft.Stage(["keep me"]);
            draft.Flush();
            view.Revision = "v2";
            view.Fields[0].Value = "server";
            var path = Assert.Single(Directory.GetFiles(root.FullName));
            var original = File.ReadAllBytes(path);
            using (var dialog = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("No automatic save"), draftFactory: Open))
            {
                host.RenderGuiDialog(dialog, 0);
                host.ClipboardReadOnly = true;
                Invoke(dialog, "RecoverDraft");
                Invoke(dialog, "OpenSavedSheet");
                var refresh = EditableSheet();
                refresh.Revision = view.Revision;
                refresh.Fields[0].Value = "server";
                dialog.SetView(refresh); // A delayed refresh must not reopen the prompt.
                Assert.Equal("server", Area(dialog).GetText());
                Assert.Equal(original, File.ReadAllBytes(path));
                Area(dialog).OnFocusGained();
                Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
            }
            var active = Open(view);
            Assert.True(active.CanRestore);
            Assert.Contains("X", Assert.Single(active.Values));
            view.Revision = "v3";
            active.Complete(view, active.Values);
            var kept = Open(view);
            Assert.False(kept.CanRestore);
            Assert.Equal("keep me", Assert.Single(kept.Values));
            kept.Discard();
            Assert.Null(Open(view).Values);
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public void Refreshing_the_saved_sheet_updates_the_editor_without_repeating_the_conflict(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var view = EditableSheet();
            var draft = Open(view);
            draft.Stage(["keep me"]);
            draft.Flush();
            var path = Assert.Single(Directory.GetFiles(root.FullName));
            var original = File.ReadAllBytes(path);
            view.Revision = "v2";
            view.Fields[0].Value = "server";
            var fresh = EditableSheet();
            fresh.Revision = "v3";
            fresh.Fields[0].FieldId = "newfield";
            fresh.Fields[0].Value = "latest";
            CharacterSheetSaveRequest? sent = null;
            using (var dialog = new CharacterSheetDialog(host.Api, view, request => sent = request, draftFactory: Open))
            {
                Invoke(dialog, "OpenSavedSheet");
                dialog.SetView(fresh);
                Assert.Equal("latest", Area(dialog).GetText());
                Assert.Equal(original, File.ReadAllBytes(path));
                Assert.Null(sent);
                Area(dialog).OnFocusGained();
                Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
                Invoke(dialog, "OnSave");
                Assert.Equal("v3", sent!.ExpectedRevision);
                Assert.Equal("newfield", Assert.Single(sent.Fields).FieldId);
            }

            var active = Open(fresh);
            Assert.True(active.CanRestore);
            Assert.Contains("X", Assert.Single(active.Values));
            active.Discard();
            Assert.Equal(original, File.ReadAllBytes(path));
            using var reopened = new CharacterSheetDialog(host.Api, fresh, _ => Assert.Fail("No automatic save"), draftFactory: Open);
            Invoke(reopened, "RecoverDraft");
            Assert.Contains("keep me", host.Api.Input.ClipboardText);
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Admin_edits_never_open_local_storage_and_still_check_the_server_revision(bool self)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var view = EditableSheet();
        view.TargetPlayerUid = self ? "alice" : "bob";
        view.IsAdminView = true;
        view.Fields[0].Visibility = "admin";
        CharacterSheetSaveRequest? request = null;
        using var editor = new CharacterSheetDialog(host.Api, view, save => request = save,
            draftFactory: _ => throw new InvalidOperationException("Admin sheets must not access draft storage."));
        editor.SetView(view);
        Area(editor).OnFocusGained();
        Area(editor).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
        host.SetClock(450);
        host.RenderGuiDialog(editor, 0);
        Invoke(editor, "OnSave");
        Assert.True(request!.IsAdminAction);
        Assert.Equal(view.TargetPlayerUid, request.TargetPlayerUid);
        Assert.Equal("v1", request.ExpectedRevision);
        Assert.Equal("A", Assert.Single(request.Fields).Value);
        Assert.False(editor.OnSaveRejected(CharacterSheetViewMessage.ErrorCodeStale));
        Assert.Equal("A", Area(editor).GetText());
        Assert.Equal("", host.Api.Input.ClipboardText);
    }

    [VisualTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void Dirty_refresh_warns_without_interrupting_input_or_changing_the_revision(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        CharacterSheetSaveRequest? sent = null;
        using var dialog = new CharacterSheetDialog(host.Api, EditableSheet(), save => sent = save, draftFactory: _ => null!);
        var area = Area(dialog);
        area.OnFocusGained();
        area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
        var update = EditableSheet();
        update.Revision = "v2";
        update.Fields[0].Value = "server";
        dialog.SetView(update);
        Assert.Same(area, Area(dialog));
        Assert.Equal("Sheet changed", dialog.SingleComposer.GetDynamicText("sheetChanged")?.GetText());
        area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'Y' });
        Assert.Equal("XY", area.GetText());
        Invoke(dialog, "OnSave");
        Assert.Equal("v1", sent!.ExpectedRevision);
        Assert.Equal("XY", Assert.Single(sent.Fields).Value);
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_queued_refresh_cannot_replace_a_save_reply_or_another_character(bool switchCharacter)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var view = EditableSheet();
        var sent = new List<CharacterSheetSaveRequest>();
        using var editor = new CharacterSheetDialog(host.Api, view, sent.Add, draftFactory: _ => null!);
        Area(editor).OnFocusGained();
        Area(editor).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'Z' });
        if (!switchCharacter) Invoke(editor, "OnSave");
        var update = EditableSheet();
        update.Revision = "v2";
        update.Fields[0].Value = "stale";
        editor.SetView(update);
        var next = EditableSheet();
        next.Revision = "v3";
        if (switchCharacter) next.CharacterId = "other";
        else
        {
            next.Fields[0].Value = "Z";
            next.IsSaveResponse = true;
        }
        editor.SetView(next);
        var area = Area(editor);
        area.OnFocusGained();
        area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
        area.OnKeyDown(host.Api, new KeyEvent { KeyCode = (int)GlKeys.BackSpace });
        host.RenderGuiDialog(editor);
        Assert.Equal(next.Fields[0].Value, Area(editor).GetText());
        Invoke(editor, "OnSave");
        Assert.Equal("v3", sent.Last().ExpectedRevision);
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Admin_typing_during_a_save_does_not_overwrite_a_concurrent_answer(bool overlap)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var view = EditableSheet();
        view.IsAdminView = true;
        view.Fields.Add(new() { FieldId = "other", Label = "Other", CanEdit = true });
        var sent = new List<CharacterSheetSaveRequest>();
        using var editor = new CharacterSheetDialog(host.Api, view, sent.Add, draftFactory: _ => throw new Exception("Unexpected staff storage"));
        Invoke(editor, "OnSave");
        Area(editor).OnFocusGained();
        Area(editor).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'T' });
        var reply = EditableSheet();
        reply.IsAdminView = true;
        reply.Revision = "v2";
        reply.IsSaveResponse = true;
        reply.Fields.Add(new() { FieldId = "other", Label = "Other", CanEdit = true, Value = "fresh" });
        if (overlap) reply.Fields[0].Value = "server";
        editor.SetView(reply);
        Assert.Equal("T", Area(editor).GetText());
        Invoke(editor, "OnSave");
        if (overlap)
        {
            Assert.Single(sent);
            Assert.False(editor.SingleComposer.GetButton("saveButton").Enabled);
            Invoke(editor, "CopyEdits");
            Assert.Equal("bio: T", host.Api.Input.ClipboardText);
        }
        else
        {
            Assert.Equal("v2", sent[1].ExpectedRevision);
            Assert.Equal("fresh", sent[1].Fields[1].Value);
        }
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Undoing_the_last_edit_applies_only_the_newest_deferred_sheet(bool admin)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var view = EditableSheet();
        view.IsAdminView = admin;
        CharacterSheetSaveRequest? sent = null;
        using var editor = new CharacterSheetDialog(host.Api, view, request => sent = request, draftFactory: _ => null!);
        var area = Area(editor);
        area.OnFocusGained();
        area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
        foreach (var revision in new[] { "v2", "v3" })
        {
            var fresh = EditableSheet();
            fresh.IsAdminView = admin;
            fresh.Revision = revision;
            fresh.Fields[0].Value = revision;
            editor.SetView(fresh);
        }
        host.RenderGuiDialog(editor);
        Assert.Same(area, Area(editor));
        Assert.Equal("X", area.GetText());
        area.OnKeyDown(host.Api, new KeyEvent { KeyCode = (int)GlKeys.BackSpace });
        host.RenderGuiDialog(editor);
        Assert.Equal("v3", Area(editor).GetText());
        Assert.Empty(editor.SingleComposer.GetDynamicText("sheetChanged").GetText());
        Assert.Null(sent);
        Area(editor).OnFocusGained();
        Area(editor).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'Z' });
        Invoke(editor, "OnSave");
        Assert.Equal("v3", sent!.ExpectedRevision);
        Assert.False(Assert.Single(sent.Fields).Unchanged);
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saving_while_another_field_changes_preserves_the_latest_values(bool overlap)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage v) => new(root.FullName, "host", "alice", v);
        try
        {
            var view = EditableSheet();
            view.Fields.Add(new() { FieldId = "other", Label = "Other", Type = CharacterSheetFieldTypes.LongString, CanEdit = true });
            var fresh = EditableSheet();
            fresh.Fields[0].Value = "A";
            fresh.Fields.Add(new() { FieldId = "other", Label = "Other", Type = CharacterSheetFieldTypes.LongString, CanEdit = true, Value = "server" });
            fresh.IsSaveResponse = true;
            fresh.Revision = "v2";
            var sent = new List<CharacterSheetSaveRequest>();
            using var editor = new CharacterSheetDialog(host.Api, view, sent.Add, draftFactory: Open);
            Area(editor).OnFocusGained();
            Area(editor).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
            Invoke(editor, "OnSave");
            var request = Assert.Single(sent);
            Assert.False(request.Fields[0].Unchanged);
            Assert.True(request.Fields[1].Unchanged);
            var controls = (Dictionary<int, GuiElementTextArea>)typeof(CharacterSheetDialog).GetField("_textAreas", PrivateInstance)!.GetValue(editor)!;
            var edited = controls[overlap ? 1 : 0];
            edited.OnFocusGained();
            edited.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
            editor.SetView(fresh);
            var draft = Open(fresh);
            if (overlap)
            {
                Assert.False(draft.CanRestore);
                Assert.Equal("B", draft.Values[1]);
                Assert.Null(editor.SingleComposer.GetElement("saveButton"));
                Invoke(editor, "RecoverDraft");
                Assert.Contains("other: B", host.Api.Input.ClipboardText);
                Invoke(editor, "OpenSavedSheet");
                Assert.True(editor.SingleComposer.GetButton("saveButton").Enabled);
                Invoke(editor, "OnSave");
                Assert.Equal("v2", sent[1].ExpectedRevision);
                Assert.Equal("server", sent[1].Fields[1].Value);
            }
            else
            {
                Assert.True(draft.CanRestore);
                Assert.Equal(new[] { "AB", "server" }, draft.Values);
                Assert.Equal("AB", Area(editor).GetText());
                Invoke(editor, "OnSave");
                Assert.Equal("server", sent[1].Fields[1].Value);
                Assert.True(sent[1].Fields[1].Unchanged);
            }
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stale_edits_without_a_backup_only_copy_changed_fields_on_request(bool admin)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var view = EditableSheet();
        view.IsAdminView = admin;
        view.Fields.Add(new() { FieldId = "other", Label = "Other", CanEdit = true, Value = "unchanged" });
        view.Fields.Add(new() { FieldId = "hidden", Label = "Hidden", CanEdit = false, Value = "private" });
        var saves = 0;
        using var dialog = new CharacterSheetDialog(host.Api, view, _ => saves++, draftFactory: _ => null!);
        host.Api.Input.ClipboardText = "untouched";
        Assert.Null(dialog.SingleComposer.GetElement("copyEdits"));
        Area(dialog).OnFocusGained();
        Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
        Invoke(dialog, "OnSave");
        Assert.False(dialog.OnSaveRejected(CharacterSheetViewMessage.ErrorCodeStale));
        Assert.Equal("untouched", host.Api.Input.ClipboardText);
        Assert.NotNull(dialog.SingleComposer.GetElement("copyEdits"));
        var changed = EditableSheet();
        changed.IsAdminView = admin;
        changed.Revision = "v2";
        dialog.SetView(changed);
        var area = Area(dialog);
        area.OnFocusGained();
        area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
        Invoke(dialog, "CopyEdits");
        Assert.Equal("bio: AB", host.Api.Input.ClipboardText);
        Assert.Single(host.Api.Gui.OpenedGuis.OfType<CharacterSheetMessageDialog>()).TryClose();
        Assert.Equal("AB", Area(dialog).GetText());
        Assert.False(dialog.SingleComposer.GetButton("saveButton").Enabled);
        Invoke(dialog, "OnSave");
        Assert.Equal(1, saves);
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Autosave_leaves_the_render_loop_before_completing_and_respects_the_latest_edit(bool discard)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        var view = EditableSheet();
        SheetDraft Open() => new(root.FullName, "host", "alice", view);
        try
        {
            var draft = Open();
            using (var dialog = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("Unexpected save"), draftFactory: _ => draft))
            {
                Assert.True(dialog.TryOpen());
                var area = Area(dialog);
                area.OnFocusGained();
                area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
                host.SetClock(410);
                host.RenderGuiDialog(dialog, 0);
                Assert.True(draft.Pending);
                area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'B' });
                if (discard)
                {
                    Assert.False(dialog.TryClose());
                    AnswerDiscard(host, true);
                }
            }
            Assert.False(draft.Pending);
            if (discard) Assert.Empty(root.GetFiles());
            else Assert.Equal("AB", Assert.Single(Open().Values));
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void A_stale_editor_without_storage_blocks_repeat_saves_but_still_confirms_close(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var requests = 0;
        using var dialog = new CharacterSheetDialog(host.Api, EditableSheet(), _ => requests++, draftFactory: _ => null!);
        Assert.True(dialog.TryOpen());
        Area(dialog).OnFocusGained();
        Area(dialog).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
        Invoke(dialog, "OnSave");
        Assert.False(dialog.OnSaveRejected(CharacterSheetViewMessage.ErrorCodeStale));
        Assert.False(dialog.SingleComposer.GetButton("saveButton").Enabled);
        Invoke(dialog, "OnSave");
        Assert.Equal(1, requests);
        Assert.False(dialog.TryClose());
        AnswerDiscard(host, false);
        Assert.Equal("X", Area(dialog).GetText());
    }

    [VisualTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_lost_save_reply_does_not_prompt_for_identical_server_answers(bool admin)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, 1);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var view = EditableSheet();
            view.IsAdminView = admin;
            CharacterSheetSaveRequest? request = null;
            using (var editor = new CharacterSheetDialog(host.Api, view, value => request = value, draftFactory: Open))
            {
                Area(editor).OnFocusGained();
                Area(editor).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'A' });
                Invoke(editor, "OnSave");
                // Leave before the server can acknowledge the save.
            }
            if (admin) Assert.Empty(root.GetFiles());
            else Assert.Equal("A", Assert.Single(Open(view).Values));
            view.Revision = "v2";
            view.Fields[0].Value = Assert.Single(request!.Fields).Value;
            using var reopened = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("No repeat save"), draftFactory: Open);
            Assert.Null(Open(view).Values);
            Assert.Equal("A", Area(reopened).GetText());
            Assert.Equal("", host.Api.Input.ClipboardText);
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void A_cached_preview_cannot_resolve_a_draft_before_the_server_replies(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        try
        {
            var view = EditableSheet();
            var draft = Open(view);
            draft.Stage(["mine"]);
            draft.Flush();
            view.Revision = "cached";
            view.Fields[0].Value = "mine";
            using var editor = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("No automatic save"), draftFactory: Open, cached: true);
            Assert.Equal("mine", Assert.Single(Open(view).Values));

            var fresh = EditableSheet();
            fresh.Revision = "v2";
            fresh.Fields[0].Value = "different";
            editor.SetView(fresh);
            Assert.Equal("mine", Assert.Single(Open(fresh).Values));
            var accepted = EditableSheet();
            accepted.Revision = "v3";
            accepted.Fields[0].Value = "mine";
            editor.SetView(accepted);
            Assert.Null(Open(accepted).Values);
            Assert.Equal("mine", Area(editor).GetText());
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public void A_full_history_requires_confirmation_before_replacement_or_discarding_all(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        var root = Directory.CreateTempSubdirectory();
        SheetDraft Open(CharacterSheetViewMessage message) => new(root.FullName, "host", "alice", message);
        var view = EditableSheet();
        CharacterSheetDialog Dialog() => new(host.Api, view, _ => Assert.Fail("No automatic save"), draftFactory: Open);
        try
        {
            foreach (var value in new[] { "first", "second", "third" })
            {
                view.Revision = value;
                var draft = Open(view);
                if (draft.Values != null) draft.KeepForLater();
                draft.Stage([value]);
                draft.Flush();
            }
            var path = Assert.Single(Directory.GetFiles(root.FullName));
            var bytes = File.ReadAllBytes(path);
            view.Revision = "v4";
            using (var editor = Dialog())
            {
                host.RenderGuiDialog(editor, 0);
                Assert.NotNull(editor.SingleComposer.GetButton("discardAllDrafts"));
                Invoke(editor, "OpenSavedSheet");
                AnswerDiscard(host, false);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                Invoke(editor, "OpenSavedSheet");
                AnswerDiscard(host, true);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                Area(editor).OnFocusGained();
                Area(editor).OnKeyPress(host.Api, new KeyEvent { KeyChar = 'X' });
            }
            Assert.Equal(3, Open(view).Count);
            Assert.Equal("X", Assert.Single(Open(view).Values));
            using var recovery = Dialog();
            host.RenderGuiDialog(recovery, 0);
            Invoke(recovery, "DiscardAllDrafts");
            AnswerDiscard(host, false);
            Assert.Equal(3, Open(view).Count);
            Invoke(recovery, "DiscardAllDrafts");
            AnswerDiscard(host, true);
            Assert.False(File.Exists(path));
            Assert.Equal("", Area(recovery).GetText());
        }
        finally { root.Delete(true); }
    }

    [VisualTheory]
    [InlineData(1.0)]
    public void Closing_settings_unregisters_dialog_and_releases_textures(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        for (var i = 0; i < 3; i++)
        {
            using var dialog = new CharacterSheetSettingsDialog(host.Api, true, 0, _ => { });
            Assert.True(dialog.TryOpen());
            Assert.Contains(dialog, host.Api.Gui.LoadedGuis);
            var commandCount = host.Canvas.Commands.Count;
            Assert.True(dialog.TryClose());
            Assert.DoesNotContain(dialog, host.Api.Gui.LoadedGuis);
            Assert.Contains(host.Canvas.Commands.Skip(commandCount), command => command.ToString()!.Contains("op = delete"));
        }
    }

    [VisualTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public void Long_fields_accept_more_than_visible_rows_and_scroll_to_caret(double scale)
    {
        using var host = new PreviewHost(Environment.GetEnvironmentVariable("VINTAGE_STORY")!, Environment.GetEnvironmentVariable("THEBASICS_GUI_ASSETS")!, 1600, 1000, scale);
        CharacterSheetSaveRequest? saved = null;
        using var dialog = new CharacterSheetDialog(host.Api, new CharacterSheetViewMessage
        {
            CanEdit = true,
            Fields = new[] { "Appearance", "Background" }.Select(id => new CharacterSheetFieldViewMessage
            {
                FieldId = id,
                Label = id,
                Type = CharacterSheetFieldTypes.LongString,
                CanEdit = true,
                EditorRows = 6,
                MaxLength = 2000
            }).ToList()
        }, request => saved = request);
        var areas = (Dictionary<int, GuiElementTextArea>)typeof(CharacterSheetDialog)
            .GetField("_textAreas", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
        foreach (var area in areas.Values)
        {
            var visibleHeight = area.Bounds.ParentBounds.fixedHeight;
            var text = string.Join('\n', Enumerable.Range(1, 12).Select(i => "Line " + i));
            area.SetValue(text);
            Assert.Equal(text, area.GetText());
            area.OnFocusGained();
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = '!' });
            Assert.Equal(text + "!", area.GetText());
            var scrollable = Assert.IsAssignableFrom<ScrollableTextArea>(area);
            Assert.NotNull(scrollable.Scrollbar);
            Assert.True(scrollable.Scrollbar.CurrentYPosition > 0);
            Assert.Equal(visibleHeight, area.Bounds.ParentBounds.fixedHeight);
            Assert.False(area.IsPositionInside((int)area.Bounds.absX, (int)(area.Bounds.ParentBounds.absY - 1)));
            Assert.Equal("textselect", area.MouseOverCursor);
        }
        host.RenderGuiDialog(dialog, 0);
        Assert.Empty(host.UnsupportedCalls);
        typeof(CharacterSheetDialog).GetMethod("OnSave", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, null);
        Assert.NotNull(saved);
        Assert.All(saved.Fields, field => Assert.EndsWith("Line 12!", field.Value));
    }
}
