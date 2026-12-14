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
        CanEdit = true, WorldKey = "world", TargetPlayerUid = "alice", Revision = "v1",
        Fields = { new() { FieldId = "bio", Label = "Background", Type = CharacterSheetFieldTypes.LongString, CanEdit = true } }
    };

    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static GuiElementTextArea Area(CharacterSheetDialog dialog) => ((Dictionary<int, GuiElementTextArea>)typeof(CharacterSheetDialog)
        .GetField("_textAreas", PrivateInstance)!.GetValue(dialog)!)[0];

    private static void Invoke(CharacterSheetDialog dialog, string method) =>
        typeof(CharacterSheetDialog).GetMethod(method, PrivateInstance)!.Invoke(dialog, null);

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
                Assert.Equal("Z", Assert.Single(Open(view).Values));
            }
            using var next = Dialog();
            host.RenderGuiDialog(next, 0);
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
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => { }, draftFactory: Open);
            var area = Area(dialog);
            area.OnFocusGained();
            area.OnKeyPress(host.Api, new KeyEvent { KeyChar = 'Z' });
            Assert.Equal("Z", Assert.Single(Open(view).Values));
            if (saving) Invoke(dialog, "OnSave");
            area.OnKeyDown(host.Api, new KeyEvent { KeyCode = (int)GlKeys.BackSpace });
            Assert.Equal("", area.GetText());
            if (!saving)
            {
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
            Open(view).Write([text]);
            view.Revision = "v2";
            view.Fields[0].Value = "newer";
            using var dialog = new CharacterSheetDialog(host.Api, view, _ => Assert.Fail("Copy must not save"), draftFactory: Open);
            host.RenderGuiDialog(dialog, 0);
            Invoke(dialog, "RecoverDraft");
            Assert.Equal("bio: " + text, host.Api.Input.ClipboardText);
            Assert.Equal("newer", view.Fields[0].Value);
            Assert.Equal(text, Assert.Single(Open(view).Values));
            Assert.False(Open(view).CanRestore);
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
