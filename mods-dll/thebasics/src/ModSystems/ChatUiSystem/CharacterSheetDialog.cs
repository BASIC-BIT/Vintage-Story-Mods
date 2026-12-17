using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using thebasics.Gui;
using thebasics.Models;
using thebasics.ModSystems.CharacterSheets.Models;
using thebasics.Utilities;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace thebasics.ModSystems.ChatUiSystem;

public class CharacterSheetDialog : GuiDialog
{
    public override void OnRenderGUI(float deltaTime)
    {
        ApplyDeferredIfClean();
        if (_localDraft?.Pending == true) UpdateAutosave();
        GuiPopupHoverGuard.RenderBackground(SingleComposer, false, () => base.OnRenderGUI(deltaTime));
    }

    private const double DialogWidth = 520;
    // DialogWidth excludes the body's native padding.
    internal static double TemplatePreviewRequiredWidth => DialogWidth - 10 + 2 * GuiStyle.ElementToDialogPadding;
    private ElementBounds _templateBounds;
    private Action<string> _templateSelected;
    private Action<GuiComposer, ElementBounds> _templatePortrait;
    private string _templateSelectedId;
    private IList<CharacterSheetFieldViewMessage> _templateUnfinished = Array.Empty<CharacterSheetFieldViewMessage>();
    private List<string> _templateFieldOrder = new();
    internal void SetTemplateUnfinishedFields(IList<CharacterSheetFieldViewMessage> fields, IReadOnlyList<string> fieldOrder = null)
    {
        _templateUnfinished = fields ?? Array.Empty<CharacterSheetFieldViewMessage>();
        _templateFieldOrder = fieldOrder?.ToList() ?? new();
    }
    private bool IsUnfinished(CharacterSheetFieldViewMessage field) => _templateUnfinished.Contains(field);
    private ElementBounds _templateScrollClip;
    private readonly Dictionary<string, GuiElementSheetFieldSelection> _templateSelections = new();
    internal GuiComposer TemplatePreviewComposer => _templateBounds == null ? null : SingleComposer;
    internal IReadOnlyDictionary<string, GuiElementSheetFieldSelection> TemplateSelections => _templateSelections;
    internal IEnumerable<string> TemplateAnswerValues => _view.Fields.Select((item, index) => GetFieldInputValue(index, item));

    internal void ConfigureTemplatePreview(ElementBounds bounds, Action<string> onFieldSelected, Action<GuiComposer, ElementBounds> addPortrait)
    {
        _templateBounds = (bounds ?? throw new ArgumentNullException(nameof(bounds))).FlatCopy().WithFixedWidth(TemplatePreviewRequiredWidth);
        _templateSelected = onFieldSelected;
        _templatePortrait = addPortrait;
        ComposeDialog();
    }

    internal void SelectTemplateField(string fieldId, bool scrollIntoView)
    {
        _templateSelectedId = fieldId;
        foreach (var selection in _templateSelections.Values) selection.Selected = selection.FieldId == fieldId;
        if (scrollIntoView) ScrollTemplateFieldIntoView(fieldId);
    }

    private void ScrollTemplateFieldIntoView(string fieldId)
    {
        if (!_templateSelections.TryGetValue(fieldId ?? "", out var cell) || cell.Bounds.ParentBounds != _scrollContainer?.Bounds || _templateScrollClip == null) return;
        var top = cell.Bounds.fixedY;
        var offset = -_scrollContainer.Bounds.fixedY;
        var height = _templateScrollClip.fixedHeight;
        var next = top < offset ? top : top + cell.Bounds.fixedHeight > offset + height ? top + cell.Bounds.fixedHeight - height : offset;
        SingleComposer.GetScrollbar("scrollbar").CurrentYPosition = (float)Math.Max(0, next);
        OnNewScrollbarValue((float)Math.Max(0, next));
    }

    internal void FocusTemplateField(string id)
    {
        if (!_templateSelections.TryGetValue(id, out var cell)) return;
        if (cell.Bounds.ParentBounds == _scrollContainer.Bounds)
        {
            SingleComposer.FocusElement(_scrollContainer.TabIndex);
            _scrollContainer.FocusElement(cell.TabIndex);
        }
        else SingleComposer.FocusElement(cell.TabIndex);
    }

    private GuiElementSheetFieldSelection Selection(string id, ElementBounds bounds)
    {
        var selection = new GuiElementSheetFieldSelection(capi, bounds, id, () =>
        {
            SelectTemplateField(id, false);
            _templateSelected?.Invoke(id);
        }, () => ScrollTemplateFieldIntoView(id)) { Selected = id == _templateSelectedId };
        _templateSelections[id] = selection;
        return selection;
    }

    private GuiElement PreviewAnswer(GuiElement element) => _templateBounds == null ? element : new GuiElementSheetPreviewAnswer(capi, element);
    private const double MaxScrollHeight = 520;
    private const int DefaultLongTextRows = 6;
    private const double ScrollContentBottomPadding = 30;
    private const double TextInputClipTolerance = 6;
    private const double LongTextBaseHeight = 28;
    private const double LongTextRowHeight = 19;
    private const double HeadshotSize = 96;
    private const double HeadshotButtonHeight = 24;
    private const double HeadshotButtonGap = 4;
    private const double TopSectionBottomPadding = 14;
    // Two-column grid for header-side fields. Each cell holds a label above its input.
    private const int HeaderGridCols = 2;
    private const double HeaderGridColGap = 12;
    private const double HeaderGridRowGap = 8;
    private const double HeaderGridLabelHeight = 22;
    private const double HeaderGridInputHeight = 30;
    private const double HeaderGridCellHeight = HeaderGridLabelHeight + HeaderGridInputHeight;
    private readonly Action<CharacterSheetSaveRequest> _onSave;
    private readonly HeadshotDialogCallbacks _headshotCallbacks;
    private readonly Dictionary<int, GuiElementTextInput> _textInputs = new();
    private readonly Dictionary<int, GuiElementTextArea> _textAreas = new();
    private readonly Dictionary<int, string> _textAreaInitialValues = new();
    private readonly Dictionary<int, GuiElementDropDown> _dropDowns = new();
    private GuiElementContainer _scrollContainer;
    private HeadshotElement _headshotElement;
    private HeadshotUrlPromptDialog _urlPrompt;
    private GuiDialogConfirm _unsavedCloseConfirm;
    private CharacterSheetViewMessage _view;
    private CharacterSheetViewMessage _deferredView;
    private bool _checkDeferredView;
    private bool _forceClose;
    private Action _afterDiscardConfirmed;
    private readonly Action _onClosed;
    private readonly Action _onSettings;
    private bool _closing;
    private DialogDraftState _draftState;
    private SheetDraft _localDraft;
    private string[] _submittedValues;
    private bool _recovering;
    private string _copyFeedback;
    private bool _listening;
    private bool _storageWarning;
    private long _nextDraftFlush;
    private bool _keepDraftOnClose;
    private Dictionary<(string Id, int Occurrence), string> _preservedInputs;

    public CharacterSheetDialog(ICoreClientAPI capi, CharacterSheetViewMessage view, Action<CharacterSheetSaveRequest> onSave, HeadshotDialogCallbacks headshotCallbacks = null, Action onClosed = null, Action onSettings = null)
        : this(capi, view, onSave, null, headshotCallbacks, onClosed, onSettings) { }

    private readonly System.Func<CharacterSheetViewMessage, SheetDraft> _draftFactory;

    internal CharacterSheetDialog(ICoreClientAPI capi, CharacterSheetViewMessage view, Action<CharacterSheetSaveRequest> onSave,
        System.Func<CharacterSheetViewMessage, SheetDraft> draftFactory, HeadshotDialogCallbacks headshotCallbacks = null,
        Action onClosed = null, Action onSettings = null, bool cached = false) : base(capi)
    {
        _draftFactory = draftFactory ?? CreateDraft;
        _view = view;
        _draftState = new DialogDraftState(SnapshotValues(view));
        _onSave = onSave;
        _headshotCallbacks = headshotCallbacks;
        _onClosed = onClosed;
        _onSettings = onSettings;
        LoadDraft(cached);
        ComposeDialog();
    }

    public string CurrentTargetPlayerUid => _view?.TargetPlayerUid;
    public bool IsAdminView => _view?.IsAdminView == true;

    public bool CanEditHeadshot => _view?.CanEditHeadshot == true && _view?.Success == true;

    /// <summary>
    /// Hot-swaps the headshot element's texture without recomposing the dialog. Pass null for
    /// the empty-state placeholder.
    /// </summary>
    public void ApplyHeadshotTexture(LoadedTexture texture)
    {
        if (_headshotElement == null)
        {
            return;
        }

        if (texture == null || texture.TextureId == 0)
        {
            _headshotElement.ClearTexture();
            _headshotElement.SetStatusText(_view?.CanEditHeadshot == true
                ? Lang.Get("thebasics:headshot-empty-editable")
                : Lang.Get("thebasics:headshot-empty-readonly"));
            return;
        }

        _headshotElement.SetTexture(texture);
    }

    public void SetHeadshotStatus(string status)
    {
        _headshotElement?.SetStatusText(status);
    }

    public override string ToggleKeyCombinationCode => "thebasicscharsheet";

    public override bool PrefersUngrabbedMouse => true;

    public override bool DisableMouseGrab => true;

    public override double DrawOrder => 0.25;

    // A rejected save must lead to the conflict prompt on reopen, not delete the draft.
    private bool ShouldConfirmDiscard() =>
        !_forceClose && HasUnsavedChanges() && !(_keepDraftOnClose && _localDraft?.Values != null && FlushDraft());

    public bool TryCloseFromParent(Action afterDiscardConfirmed)
    {
        if (ShouldConfirmDiscard())
        {
            _afterDiscardConfirmed = afterDiscardConfirmed;
            ConfirmClose();
            return false;
        }

        return TryClose();
    }

    public override bool TryClose()
    {
        if (ShouldConfirmDiscard())
        {
            _afterDiscardConfirmed = null;
            ConfirmClose();
            return false;
        }

        return base.TryClose();
    }

    public bool TryCloseWithoutPrompt()
    {
        _forceClose = true;
        try
        {
            return TryClose();
        }
        finally
        {
            _forceClose = false;
        }
    }

    private bool SameEditingScope(CharacterSheetViewMessage view)
    {
        return _view.TargetPlayerUid == view.TargetPlayerUid && _view.IsAdminView == view.IsAdminView
            && _view.CharacterId == view.CharacterId && _view.WorldKey == view.WorldKey && _view.CanEdit == view.CanEdit;
    }

    private bool ShouldDeferRefresh(bool sameScope, bool changedRevision)
    {
        // Never silently rebase unsent answers onto someone else's changes.
        if (sameScope) return changedRevision && (_submittedValues != null || HasUnsavedChanges());

        // While the player decides whether to discard, a switch must not erase the only copy.
        return _unsavedCloseConfirm?.IsOpened() == true && HasUnsavedChanges()
            && (_localDraft?.Values == null || !FlushDraft());
    }

    public void SetView(CharacterSheetViewMessage view)
    {
        var sameScope = SameEditingScope(view);
        var changedRevision = _view.Revision != view.Revision;
        if (!view.IsSaveResponse && !_recovering && ShouldDeferRefresh(sameScope, changedRevision))
        {
            if (sameScope) _deferredView = view;
            // Updating just the footer preserves the caret and the submitted revision.
            SingleComposer?.GetDynamicText("sheetChanged")?.SetNewText(Lang.Get("thebasics:charsheet-changed"));
            return;
        }

        _deferredView = null;
        _checkDeferredView = false;
        if (!sameScope || _recovering)
        {
            _view = view;
            _draftState = new DialogDraftState(SnapshotValues(view));
            LoadDraft();
        }
        else
        {
            var inputs = CaptureInputValues();
            if (_draftState.ApplyResponse(JsonConvert.SerializeObject(inputs), SnapshotValues(view), view.Success, view.IsSaveResponse))
                _preservedInputs = inputs;
            if (view.IsSaveResponse) ApplySaveResponse(view);
            _view = view;
            if (!view.IsSaveResponse && _preservedInputs == null && _submittedValues == null)
            {
                // Refresh the revision and field IDs without asking about the draft the player chose to keep again.
                var keepEarlier = _localDraft?.HasEarlierDrafts == true;
                if (changedRevision || !keepEarlier) LoadDraft(keepEarlier: keepEarlier);
            }
        }
        try { ComposeDialog(); }
        finally { _preservedInputs = null; }
    }

    private bool ApplyDeferredIfClean()
    {
        if (!_checkDeferredView || _deferredView == null) return false;
        _checkDeferredView = false;
        // Run between input events. Rebuilding from a text callback would dispose the active control.
        if (_submittedValues != null || HasUnsavedChanges()) return false;
        SetView(_deferredView);
        return true;
    }

    private bool MergeSaveReply(CharacterSheetViewMessage view)
    {
        if (_submittedValues == null || _preservedInputs == null) return false;
        var original = _view.Fields.Select((field, index) => (field, index)).Where(x => x.field.CanEdit).ToArray();
        var saved = view.Fields.Where(f => f.CanEdit).ToArray();
        if (original.Length != _submittedValues.Length ||
            !original.Select(x => x.field.FieldId).SequenceEqual(saved.Select(f => f.FieldId))) return false;

        // A save can include a newer answer to a field we left alone. Keep any typing
        // since submission, but never attach a conflicting edit to the new revision.
        var values = EditableValues();
        var conflict = false;
        for (var i = 0; i < saved.Length; i++)
        {
            var incoming = saved[i].Value ?? string.Empty;
            if (values[i] == _submittedValues[i])
            {
                values[i] = incoming;
                _preservedInputs.Remove(FieldKey(_view, original[i].index));
            }
            else if (_submittedValues[i] == (original[i].field.Value ?? string.Empty)
                     && incoming != _submittedValues[i] && incoming != values[i])
                conflict = true;
        }

        if (_localDraft?.Values != null)
            _localDraft.Stage(values.SequenceEqual(saved.Select(f => f.Value ?? string.Empty)) ? null : values);
        return conflict;
    }

    private void ApplySaveResponse(CharacterSheetViewMessage view)
    {
        var conflict = view.Success && MergeSaveReply(view);
        WithStorage(() => _localDraft?.Complete(view, _submittedValues, conflict));
        _submittedValues = null;
        if (!view.Success) return;

        _recovering = _localDraft?.Values != null && !_localDraft.CanRestore;
        // The recovery panel already keeps the old text. Only the unbacked editor needs a save lock.
        _keepDraftOnClose = conflict && !_recovering;
        if (!_recovering) return;

        _copyFeedback = null;
        CancelDiscardConfirmation();
    }

    internal bool OnSaveRejected(string errorCode)
    {
        var stale = errorCode == CharacterSheetViewMessage.ErrorCodeStale && _submittedValues != null;
        _submittedValues = null;
        _checkDeferredView = _deferredView != null;
        var inputs = CaptureInputValues();
        _draftState.ApplyResponse(JsonConvert.SerializeObject(inputs), SnapshotValues(_view), false);
        if (!stale) return false;
        _keepDraftOnClose = true;
        if (SingleComposer?.GetButton("saveButton") is { } save) save.Enabled = false;
        if (_localDraft?.Values != null && FlushDraft()) return true;

        // There is no reliable backup. Offer an explicit copy without rebasing a stale save.
        _preservedInputs = inputs;
        try { ComposeDialog(); }
        finally { _preservedInputs = null; }
        return false;
    }

    internal void OnRequestFailed()
    {
        _submittedValues = null;
        _checkDeferredView = _deferredView != null;
        _draftState.CancelRequest();
    }

    private bool WithStorage(Action action, bool automatic = false)
    {
        try
        {
            action();
            _storageWarning = false;
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Only suppress repeated background retries during one continuous failure.
            if (!automatic || !_storageWarning) capi.TriggerIngameError(capi.World, "sheetdraft", Lang.Get("thebasics:charsheet-draft-error"));
            _storageWarning = true;
            return false;
        }
    }

    private void UpdateAutosave()
    {
        var now = capi.ElapsedMilliseconds;
        if (_localDraft.WriteCompleted && !WithStorage(_localDraft.FinishWrite, automatic: true))
            _nextDraftFlush = now + 5000;
        if (!_localDraft.Pending || _localDraft.Writing || now < _nextDraftFlush) return;
        _localDraft.BeginWrite();
        _nextDraftFlush = now + 400;
    }

    private bool FlushDraft()
    {
        if (_localDraft?.Pending != true) return true;
        if (WithStorage(_localDraft.Flush)) return true;
        _nextDraftFlush = capi.ElapsedMilliseconds + 5000;
        return false;
    }

    private void LoadDraft(bool cached = false, bool keepEarlier = false)
    {
        // Finish the previous character's draft before changing the storage scope.
        FlushDraft();
        CancelDiscardConfirmation();
        _copyFeedback = null;
        _keepDraftOnClose = false;
        _localDraft = null;
        _submittedValues = null;
        _recovering = false;
        // Admin sheets can include staff notes. Never read or record local drafts in this mode.
        if (_onSave == null || _view.IsAdminView || !_view.CanEdit || !_view.Success || string.IsNullOrEmpty(_view.Revision)
            || string.IsNullOrEmpty(_view.WorldKey) || string.IsNullOrEmpty(_view.TargetPlayerUid)) return;
        WithStorage(() => _localDraft = _draftFactory(_view));
        if (_localDraft?.Quarantined == true)
            ChatUiSystem.ShowCharacterSheetMessage(Lang.Get("thebasics:charsheet-draft-quarantined", SheetDraft.QuarantineDays), capi);
        // A cached preview may predate a server edit. Wait for the fresh reply before removing anything.
        if (!cached && _localDraft?.Values != null) WithStorage(() => _localDraft.RemoveAlreadySaved(_view));
        if (keepEarlier && _localDraft?.Values != null) _localDraft.KeepForLater();
        _recovering = _localDraft?.Values != null;
    }

    internal static string DraftDirectory(ICoreClientAPI api) =>
        System.IO.Path.Combine(api.GetOrCreateDataPath("ModData"), "thebasics", "sheet-drafts");

    private SheetDraft CreateDraft(CharacterSheetViewMessage view)
    {
        var account = capi.World?.Player?.PlayerUID;
        var connection = (capi.World as Vintagestory.Client.NoObf.ClientMain)?.Connectdata;
        if (string.IsNullOrEmpty(account) || account != view.TargetPlayerUid ||
            (!capi.IsSinglePlayer && string.IsNullOrEmpty(connection?.Host))) return null;
        var server = capi.IsSinglePlayer ? "local" : $"{connection.Host}:{connection.Port}";
        return new SheetDraft(DraftDirectory(capi), server, account, view);
    }

    private string[] EditableValues(int changed = -1, string value = null) => _view.Fields
        .Select((field, index) => (field, index)).Where(item => item.field.CanEdit)
        .Select(item => (item.index == changed ? value : GetFieldInputValue(item.index, item.field)) ?? string.Empty).ToArray();

    private void RecordEdit(int index, string value)
    {
        if (!_listening) return;
        _checkDeferredView = _deferredView != null;
        if (_localDraft == null) return;
        // Group rapid keystrokes without postponing persistence during continuous typing.
        if (!_localDraft.Pending) _nextDraftFlush = capi.ElapsedMilliseconds + 400;
        var values = EditableValues(index, value);
        // Reverting an edit during a save is itself an edit against the pending version.
        var reverted = _submittedValues == null &&
            values.SequenceEqual(_view.Fields.Where(f => f.CanEdit).Select(f => f.Value ?? string.Empty));
        if (_localDraft.Stage(reverted ? null : values)) return;

        // Keep the last good copy. This editor can no longer promise a local backup.
        FlushDraft();
        _localDraft = null;
        ChatUiSystem.ShowCharacterSheetMessage(Lang.Get("thebasics:charsheet-draft-invalid"), capi);
    }

    private void ComposeRecovery()
    {
        var multiple = _localDraft.HasEarlierDrafts;
        var layout = CreateDialogLayout(false, 0, multiple ? 160 : 120);
        var restore = _localDraft.CanRestore;
        var text = _copyFeedback ?? Lang.Get(restore ? "thebasics:charsheet-draft-found" : "thebasics:charsheet-draft-conflict");
        if (multiple) text = Lang.Get("thebasics:charsheet-draft-count", _localDraft.Count) + "\n" + text;
        text += "\n" + Lang.Get("thebasics:charsheet-draft-expiry", SheetDraft.RetentionDays);
        var composer = capi.Gui.CreateCompo("thebasics-character-sheet-recovery", layout.DialogBounds)
            .AddShadedDialogBG(layout.BodyBounds).AddDialogTitleBar(GetDialogTitle(), OnTitleBarCloseClicked)
            .BeginChildElements(layout.BodyBounds)
            .AddStaticText(text, CairoFont.WhiteSmallText(), ElementBounds.Fixed(0, layout.HeadshotTop, DialogWidth - 36, 120));

        // Keep destructive actions on a separate row when more than one draft is present.
        var actionY = multiple ? layout.ButtonY - 40 : layout.ButtonY;
        var discardWidth = multiple ? 235 : restore ? 180 : 140;
        composer.AddSmallButton(Lang.Get("thebasics:charsheet-draft-discard"), DiscardDraft,
            ElementBounds.Fixed(0, layout.ButtonY, discardWidth, 30));
        if (multiple)
            composer.AddSmallButton(Lang.Get("thebasics:charsheet-draft-discard-all"), DiscardAllDrafts,
                ElementBounds.Fixed(245, layout.ButtonY, 235, 30), EnumButtonStyle.Normal, "discardAllDrafts");
        if (!restore)
            composer.AddSmallButton(Lang.Get("thebasics:charsheet-draft-open-saved"), OpenSavedSheet,
                ElementBounds.Fixed(multiple ? 0 : 150, actionY, multiple ? 235 : 180, 30));
        var actionX = multiple ? (restore ? 0 : 245) : (restore ? 285 : 340);
        SingleComposer = composer.AddSmallButton(Lang.Get(restore ? "thebasics:charsheet-draft-restore" : "thebasics:charsheet-draft-copy"),
                RecoverDraft, ElementBounds.Fixed(actionX, actionY, 480 - actionX, 30))
            .EndChildElements().Compose(focusFirstElement: false);
    }

    private bool OpenSavedSheet()
    {
        void Open()
        {
            if (!FlushDraft() || _localDraft?.KeepForLater() != true)
            {
                // The recovery panel can cover the normal error toast.
                ChatUiSystem.ShowCharacterSheetMessage(Lang.Get("thebasics:charsheet-draft-error"), capi);
                return;
            }
            _recovering = false;
            ComposeDialog();
        }

        if (_localDraft.Count >= SheetDraft.MaxVersions)
            return ConfirmRecovery(Lang.Get("thebasics:charsheet-draft-limit", SheetDraft.MaxVersions), Open);
        Open();
        return true;
    }

    private bool CopyEdits()
    {
        if (!_keepDraftOnClose) return true;
        // Staff notes are sensitive. Copy only changed inputs and only on a button click.
        var changes = _view.Fields.Select((field, index) => (field, index))
            .Where(item => item.field.CanEdit)
            .Select(item => (item.field, text: GetFieldInputValue(item.index, item.field) ?? string.Empty))
            .Where(item => item.text != (item.field.Value ?? string.Empty))
            .Select(item => $"{item.field.FieldId}: {item.text}");
        var text = string.Join(Environment.NewLine, changes);
        var message = text.Length == 0 ? "thebasics:charsheet-no-edits" :
            TryCopy(text) ? "thebasics:charsheet-edits-copied" : "thebasics:charsheet-edits-copy-failed";
        ChatUiSystem.ShowCharacterSheetMessage(Lang.Get(message), capi);
        return true;
    }

    private bool TryCopy(string text)
    {
        try
        {
            capi.Input.ClipboardText = text;
            return capi.Input.ClipboardText?.ReplaceLineEndings() == text.ReplaceLineEndings();
        }
        catch (Exception ex)
        {
            capi.Logger.Warning("Could not copy character sheet text ({0}).", ex.GetType().Name);
            return false;
        }
    }

    private bool RecoverDraft()
    {
        if (!_localDraft.CanRestore)
        {
            var copied = TryCopy(_localDraft.CopyText());
            _copyFeedback = Lang.Get(copied ? "thebasics:charsheet-draft-copied" : "thebasics:charsheet-draft-copy-failed");
            ComposeDialog();
            return true;
        }
        _recovering = false;
        _preservedInputs = _view.Fields.Select((field, index) => (field, index)).Where(item => item.field.CanEdit)
            .Select((item, i) => (Key: FieldKey(_view, item.index), Value: _localDraft.Values[i]))
            .ToDictionary(item => item.Key, item => item.Value);
        try { ComposeDialog(); }
        finally { _preservedInputs = null; }
        return true;
    }

    private bool DiscardDraft()
    {
        var prompt = _localDraft.HasEarlierDrafts ? "thebasics:charsheet-draft-discard-earlier" : "thebasics:charsheet-draft-discard-confirm";
        return ConfirmRecovery(Lang.Get(prompt), () => OpenAfterDiscard(all: false));
    }

    private bool DiscardAllDrafts() => ConfirmRecovery(
        Lang.Get("thebasics:charsheet-draft-discard-all-confirm", _localDraft.Count), () => OpenAfterDiscard(all: true));

    private bool ConfirmRecovery(string prompt, Action confirmed)
    {
        if (_unsavedCloseConfirm?.IsOpened() == true) return true;
        var draft = _localDraft;
        ShowConfirmation(prompt, ok =>
        {
            if (ok && _recovering && ReferenceEquals(draft, _localDraft)) confirmed();
        });
        return true;
    }

    private void OpenAfterDiscard(bool all)
    {
        DiscardLocalDraft(all);
        _recovering = false;
        ComposeDialog();
    }

    private void DiscardLocalDraft(bool all = false)
    {
        try { _localDraft?.Discard(all); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // A locked file must not trap the player in the editor or hide the saved sheet.
            ChatUiSystem.ShowCharacterSheetMessage(Lang.Get("thebasics:charsheet-draft-delete-failed"), capi);
        }
    }

    private Dictionary<(string Id, int Occurrence), string> CaptureInputValues() => _view.Fields
        .Select((field, index) => (field, index)).Where(item => item.field.CanEdit)
        .OrderBy(item => item.field.FieldId, StringComparer.Ordinal)
        .ToDictionary(item => FieldKey(_view, item.index), item => GetFieldInputValue(item.index, item.field) ?? string.Empty);

    private static string SnapshotValues(CharacterSheetViewMessage view) => JsonConvert.SerializeObject(view.Fields
        .Select((field, index) => (field, index)).Where(item => item.field.CanEdit).OrderBy(item => item.field.FieldId, StringComparer.Ordinal)
        .ToDictionary(item => FieldKey(view, item.index), item => item.field.Value ?? string.Empty));

    private static (string Id, int Occurrence) FieldKey(CharacterSheetViewMessage view, int index) =>
        (view.Fields[index].FieldId, view.Fields.Take(index).Count(field => field.FieldId == view.Fields[index].FieldId));

    private string InitialValue(CharacterSheetFieldViewMessage field) =>
        _preservedInputs != null && _preservedInputs.TryGetValue(FieldKey(_view, _view.Fields.IndexOf(field)), out var value) ? value : field.Value ?? string.Empty;

    private void ComposeDialog()
    {
        _listening = false;
        var oldScroll = _templateBounds == null ? 0 : -(_scrollContainer?.Bounds.fixedY ?? 0);
        var focusedId = _templateSelections.Values.FirstOrDefault(item => item.HasFocus)?.FieldId;
        _templateScrollClip = null;
        ResetCompositionState();
        if (_recovering)
        {
            ComposeRecovery();
            return;
        }

        var showHeadshotSection = ShouldShowHeadshotSection();
        var title = GetDialogTitle();
        var allFields = GetViewFields();

        // Hoist name fields next to the headshot when the headshot section is visible. When it's
        // not (no callbacks / errored view), name fields render in the scroll list with everything else.
        var hoistedIndices = GetHoistedIndices(showHeadshotSection, allFields);
        var hoistedSet = new HashSet<int>(hoistedIndices);
        var scrollFields = CollectScrollFields(allFields, hoistedSet);

        var contentHeight = CalculateContentHeight(scrollFields.Select(f => f.Field).ToList(), _view);
        var layout = CreateDialogLayout(showHeadshotSection, hoistedIndices.Count, contentHeight);
        _scrollContainer = CreateScrollContainer(layout.ScrollContentBounds, scrollFields);

        var composer = capi.Gui.CreateCompo("thebasics-character-sheet", _templateBounds ?? layout.DialogBounds);
        if (_templateBounds == null) composer.AddShadedDialogBG(layout.BodyBounds).AddDialogTitleBar(title, OnTitleBarCloseClicked);

        if (_templateBounds == null && _onSettings != null && _view?.TargetPlayerUid == capi.World?.Player?.PlayerUID)
        {
            var settingsLabel = Lang.Get("game:mainmenu-settings");
            var settingsFont = CairoFont.WhiteSmallText().WithFontSize(18).WithColor(new double[] { 1, 1, 1, 1 });
            var labelWidth = Math.Ceiling(settingsFont.GetTextExtents(settingsLabel).Width / RuntimeEnv.GUIScale) + 2;
            var settingsBounds = ElementBounds.Fixed(DialogWidth - 37 - labelWidth - 38, 3, labelWidth + 38, 27);
            composer.AddSmallButton("", () => { _onSettings(); return true; }, settingsBounds, EnumButtonStyle.Small, "settingsButton")
                .AddRichtext(VtmlUtils.EscapeVtml(settingsLabel), settingsFont,
                    ElementBounds.Fixed(settingsBounds.fixedX + 6, settingsBounds.fixedY + 3, labelWidth, 23))
                .AddRichtext(
                    "<icon path=\"thebasics:icons/settings.svg\"></icon>",
                    CairoFont.WhiteSmallText().WithFontSize(24),
                    ElementBounds.Fixed(settingsBounds.fixedX + labelWidth + 14, settingsBounds.fixedY - 3, 24, 28))
                .AddHoverText(Lang.Get("thebasics:charsheet-settings-title"), CairoFont.WhiteSmallText(), 260, settingsBounds.FlatCopy());
        }

        composer.BeginChildElements(layout.BodyBounds);

        // Single inset wraps the header + scroll content. Draw it before adding interactive
        // children so the children render on top of the frame.
        composer.AddInset(layout.ScrollInsetBounds, 3);

        if (showHeadshotSection)
        {
            ComposeHeadshotSection(composer, layout.HeadshotTop, hoistedIndices);
        }

        composer
            .BeginClip(layout.ScrollClipBounds)
            .AddInteractiveElement(_scrollContainer, "scrollBody");

        AddScrollContent(layout.Row, scrollFields);

        var scrollTrack = ElementStdBounds.VerticalScrollbar(layout.ScrollClipBounds);
        if (_templateBounds != null)
        {
            scrollTrack.fixedHeight += scrollTrack.fixedY - layout.HeadshotTop;
            scrollTrack.fixedY = layout.HeadshotTop;
        }
        composer.EndClip().AddVerticalScrollbar(OnNewScrollbarValue, scrollTrack, "scrollbar");
        if (_templateBounds == null) composer.AddSmallButton(Lang.Get("Cancel"), OnCancel, ElementBounds.Fixed(0, layout.ButtonY, 120, layout.ButtonHeight))
            .AddSmallButton(Lang.Get("thebasics:guide-button"), OnGuide, ElementBounds.Fixed(130, layout.ButtonY, 120, layout.ButtonHeight));

        AddSaveButtonIfEditable(composer, layout.ButtonY, layout.ButtonHeight);

        SingleComposer = composer.EndChildElements().Compose(focusFirstElement: false);
        SingleComposer.GetScrollbar("scrollbar").SetHeights((float)layout.ScrollHeight, (float)_scrollContainer.Bounds.fixedHeight);
        SetDeferredTextAreaValues();
        _listening = _templateBounds == null;
        RecalculateScrolledBounds(_scrollContainer.Bounds);
        if (_templateBounds != null)
        {
            _templateScrollClip = layout.ScrollClipBounds;
            var offset = Math.Clamp(oldScroll, 0, Math.Max(0, _scrollContainer.Bounds.fixedHeight - layout.ScrollHeight));
            SingleComposer.GetScrollbar("scrollbar").CurrentYPosition = (float)offset;
            OnNewScrollbarValue((float)offset);
            if (focusedId != null) FocusTemplateField(focusedId);
        }

        if (_templateBounds == null) _headshotCallbacks?.RequestHeadshotForView?.Invoke(this, _view);
    }

    private bool ShouldShowHeadshotSection()
    {
        return (_headshotCallbacks != null || _templateBounds != null) && _view?.Success == true;
    }

    private string GetDialogTitle()
    {
        return string.IsNullOrWhiteSpace(_view?.Title) ? Lang.Get("thebasics:charsheet-gui-title") : _view.Title;
    }

    private IList<CharacterSheetFieldViewMessage> GetViewFields()
    {
        return _templateBounds == null ? _view?.Fields ?? Array.Empty<CharacterSheetFieldViewMessage>()
            : (_view?.Fields ?? Array.Empty<CharacterSheetFieldViewMessage>()).Concat(_templateUnfinished)
                .OrderBy(field => { var index = _templateFieldOrder.IndexOf(field.FieldId); return index < 0 ? int.MaxValue : index; }).ToList();
    }

    private static List<int> GetHoistedIndices(bool showHeadshotSection, IList<CharacterSheetFieldViewMessage> allFields)
    {
        return showHeadshotSection ? CollectHoistedFieldIndices(allFields) : new List<int>();
    }

    private DialogLayout CreateDialogLayout(bool showHeadshotSection, int hoistedFieldCount, double contentHeight)
    {
        const double buttonGap = 10;
        const double buttonHeight = 30;
        const double bottomPadding = 6;

        var availableHeight = _templateBounds == null ? MaxScrollHeight : Math.Max(100, _templateBounds.fixedHeight - 20 - (showHeadshotSection ? ComputeHeadshotSectionHeight(hoistedFieldCount) : 0));
        var scrollHeight = Math.Min(availableHeight, Math.Max(100, contentHeight));
        var contentTop = _templateBounds == null ? GuiStyle.TitleBarHeight + 10 : 0;
        var headshotSectionHeight = showHeadshotSection ? ComputeHeadshotSectionHeight(hoistedFieldCount) : 0;
        var scrollTop = contentTop + headshotSectionHeight;
        var scrollClipBounds = ElementBounds.Fixed(0, scrollTop, DialogWidth - 36, scrollHeight);
        var unifiedInsetTop = showHeadshotSection ? contentTop : scrollTop;
        var unifiedInsetHeight = (scrollTop + scrollHeight) - unifiedInsetTop;

        return new DialogLayout
        {
            ScrollHeight = scrollHeight,
            HeadshotTop = contentTop,
            ButtonY = scrollClipBounds.fixedY + scrollHeight + buttonGap,
            ButtonHeight = buttonHeight,
            BodyBounds = ElementBounds.Fixed(0, 0, DialogWidth - 10, scrollTop + scrollHeight + buttonGap + buttonHeight + bottomPadding).WithFixedPadding(GuiStyle.ElementToDialogPadding),
            ScrollClipBounds = scrollClipBounds,
            ScrollInsetBounds = ElementBounds.Fixed(0, unifiedInsetTop, DialogWidth - 36, unifiedInsetHeight).FixedGrow(3).WithFixedOffset(-3, -3),
            ScrollContentBounds = ElementBounds.Fixed(0, 0, DialogWidth - 48, contentHeight),
            Row = ElementBounds.Fixed(0, 8, DialogWidth - 48, 24),
            DialogBounds = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterMiddle)
        };
    }

    private SafeGuiElementContainer CreateScrollContainer(ElementBounds scrollContentBounds, IList<(int Index, CharacterSheetFieldViewMessage Field)> scrollFields)
    {
        return new SafeGuiElementContainer(capi, scrollContentBounds)
        {
            Tabbable = _templateBounds != null || scrollFields.Any(f => f.Field.CanEdit),
            unscaledCellSpacing = 0
        };
    }

    private void ResetCompositionState()
    {
        SingleComposer?.Dispose();
        _templateSelections.Clear();
        _textInputs.Clear();
        _textAreas.Clear();
        _textAreaInitialValues.Clear();
        _dropDowns.Clear();
        _scrollContainer = null;
        _headshotElement?.Dispose();
        _headshotElement = null;
    }

    private static List<(int Index, CharacterSheetFieldViewMessage Field)> CollectScrollFields(IList<CharacterSheetFieldViewMessage> allFields, HashSet<int> hoistedSet)
    {
        var scrollFields = new List<(int Index, CharacterSheetFieldViewMessage Field)>();
        for (var i = 0; i < allFields.Count; i++)
        {
            if (!hoistedSet.Contains(i))
            {
                scrollFields.Add((i, allFields[i]));
            }
        }

        return scrollFields;
    }

    private void AddScrollContent(ElementBounds row, IList<(int Index, CharacterSheetFieldViewMessage Field)> scrollFields)
    {
        if (_view?.Success == false)
        {
            AddRichtext(_scrollContainer, VtmlUtils.EscapeVtml(_view.Message), row.WithFixedHeight(56));
            return;
        }

        var nextRow = AddFields(_scrollContainer, row, scrollFields);
        if (!string.IsNullOrWhiteSpace(_view?.Message))
        {
            AddRichtext(_scrollContainer, VtmlUtils.EscapeVtml(_view.Message), nextRow.WithFixedHeight(36));
        }
    }

    private void AddSaveButtonIfEditable(GuiComposer composer, double buttonY, double buttonHeight)
    {
        if (_templateBounds == null && _view?.CanEdit == true && _view.Success)
        {
            if (_keepDraftOnClose && (_localDraft?.Values == null || _localDraft.Pending))
                composer.AddSmallButton(Lang.Get("thebasics:charsheet-copy-edits"), CopyEdits,
                    ElementBounds.Fixed(256, buttonY, 116, buttonHeight), EnumButtonStyle.Normal, "copyEdits");
            else
                composer.AddDynamicText("", CairoFont.WhiteSmallText().WithFontSize(14).WithColor(new[] { 1d, .8, .4, 1d }).WithOrientation(EnumTextOrientation.Center),
                    ElementBounds.Fixed(252, buttonY + 6, 124, 22), "sheetChanged");
            composer.AddSmallButton(Lang.Get("Save"), OnSave, ElementBounds.Fixed(DialogWidth - 142, buttonY, 120, buttonHeight), EnumButtonStyle.Normal, "saveButton");
            if (_keepDraftOnClose) composer.GetButton("saveButton").Enabled = false;
        }
    }

    /// <summary>
    /// Returns indices of fields whose <c>LayoutSection</c> places them next to the headshot, in
    /// the original config order. Empty when no fields are flagged for HeaderSide.
    /// </summary>
    private static List<int> CollectHoistedFieldIndices(IList<CharacterSheetFieldViewMessage> fields)
    {
        var result = new List<int>();
        for (var i = 0; i < fields.Count; i++)
        {
            if (CharacterSheetLayoutSections.Normalize(fields[i].LayoutSection) == CharacterSheetLayoutSections.HeaderSide)
            {
                result.Add(i);
            }
        }
        return result;
    }

    /// <summary>
    /// The section sizes to fit whichever column is taller: the headshot+buttons stack on the left,
    /// or the 2-column field grid on the right.
    /// </summary>
    private double ComputeHeadshotSectionHeight(int hoistedFieldCount)
    {
        var leftColHeight = HeadshotSize;
        var canEdit = _view?.CanEditHeadshot == true;
        var allowUrl = canEdit && _headshotCallbacks?.UrlUploadAllowed == true;
        if (canEdit)
        {
            // Buttons block: optional Set URL + always-on Clear, stacked under the PFP.
            var buttonsBlock = HeadshotButtonGap + HeadshotButtonHeight + (allowUrl ? HeadshotButtonGap + HeadshotButtonHeight : 0);
            leftColHeight += buttonsBlock;
        }

        var rows = (hoistedFieldCount + HeaderGridCols - 1) / HeaderGridCols;
        var rightColHeight = rows == 0 ? 0 : rows * HeaderGridCellHeight + Math.Max(0, rows - 1) * HeaderGridRowGap;
        return Math.Max(leftColHeight, rightColHeight) + TopSectionBottomPadding;
    }

    private void ComposeHeadshotSection(GuiComposer composer, double top, List<int> hoistedIndices)
    {
        var canEdit = _view?.CanEditHeadshot == true;
        var allowUrl = canEdit && _headshotCallbacks?.UrlUploadAllowed == true;

        AddHeadshotControls(composer, top, canEdit, allowUrl);
        AddHoistedFieldGrid(composer, top, hoistedIndices);
    }

    private void AddHoistedFieldGrid(GuiComposer composer, double top, List<int> hoistedIndices)
    {
        var rightX = HeadshotSize + 16;
        var rightWidth = DialogWidth - 48 - rightX;
        if (rightWidth <= 0 || hoistedIndices.Count == 0)
        {
            return;
        }

        var allFields = GetViewFields();
        var labelFont = CairoFont.WhiteSmallText().WithWeight(Cairo.FontWeight.Bold);
        var cellWidth = (rightWidth - HeaderGridColGap * (HeaderGridCols - 1)) / HeaderGridCols;
        for (var slot = 0; slot < hoistedIndices.Count; slot++)
        {
            var fieldIndex = hoistedIndices[slot];
            if (fieldIndex < 0 || fieldIndex >= allFields.Count)
            {
                continue;
            }

            var field = allFields[fieldIndex];
            var col = slot % HeaderGridCols;
            var row = slot / HeaderGridCols;
            var cellX = rightX + col * (cellWidth + HeaderGridColGap);
            var cellY = top + row * (HeaderGridCellHeight + HeaderGridRowGap);

            AddHoistedField(composer, labelFont, field, fieldIndex, cellX, cellY, cellWidth);
        }
    }

    private void AddHoistedField(GuiComposer composer, CairoFont labelFont, CharacterSheetFieldViewMessage field, int fieldIndex, double cellX, double cellY, double cellWidth)
    {
        var label = field.Optional ? field.Label : field.Label + " *";
        composer.AddStaticText(label, labelFont, ElementBounds.Fixed(cellX, cellY, cellWidth, HeaderGridLabelHeight));

        var inputBounds = ElementBounds.Fixed(cellX, cellY + HeaderGridLabelHeight, cellWidth, HeaderGridInputHeight);
        if (IsUnfinished(field))
        {
            var outline = Selection(field.FieldId, ElementBounds.Fixed(cellX, cellY, cellWidth, HeaderGridCellHeight));
            outline.Unfinished = true;
            composer.AddInteractiveElement(outline, "select-" + field.FieldId);
            return;
        }
        if (field.CanEdit)
        {
            AddEditableField(el => composer.AddInteractiveElement(PreviewAnswer(el), $"hoistedField-{fieldIndex}"), inputBounds, field, fieldIndex);
        }

        else
        {
            var value = string.IsNullOrWhiteSpace(field.Value) ? Lang.Get("thebasics:charsheet-unset") : field.Value;
            composer.AddRichtext(VtmlUtils.EscapeVtml(value), CairoFont.WhiteSmallText(), inputBounds);
        }
        if (_templateBounds != null) composer.AddInteractiveElement(Selection(field.FieldId, ElementBounds.Fixed(cellX, cellY, cellWidth, HeaderGridCellHeight)), "select-" + field.FieldId);
    }

    private void AddHeadshotControls(GuiComposer composer, double top, bool canEdit, bool allowUrl)
    {
        var headshotBounds = ElementBounds.Fixed(0, top, HeadshotSize, HeadshotSize);
        if (_templateBounds != null)
        {
            _templatePortrait?.Invoke(composer, headshotBounds);
            return;
        }
        _headshotElement = new HeadshotElement(capi, headshotBounds);
        composer.AddInteractiveElement(_headshotElement, "headshot");

        if (!canEdit)
        {
            return;
        }

        var buttonsTop = top + HeadshotSize + HeadshotButtonGap;
        AddHeadshotUrlButton(composer, buttonsTop, allowUrl);

        var clearTop = buttonsTop + (allowUrl ? HeadshotButtonHeight + HeadshotButtonGap : 0);
        composer.AddSmallButton(
            Lang.Get("thebasics:headshot-button-clear"),
            OnHeadshotClearClicked,
            ElementBounds.Fixed(0, clearTop, HeadshotSize, HeadshotButtonHeight),
            EnumButtonStyle.Small,
            "headshotClearButton");
    }

    private void AddHeadshotUrlButton(GuiComposer composer, double buttonsTop, bool allowUrl)
    {
        if (!allowUrl)
        {
            return;
        }

        composer.AddSmallButton(
            Lang.Get("thebasics:headshot-button-set-url"),
            OnHeadshotSetUrlClicked,
            ElementBounds.Fixed(0, buttonsTop, HeadshotSize, HeadshotButtonHeight),
            EnumButtonStyle.Small,
            "headshotSetUrlButton");
    }

    private bool OnHeadshotSetUrlClicked()
    {
        _urlPrompt?.TryClose();
        _urlPrompt = new HeadshotUrlPromptDialog(capi, OnUrlPromptSubmitted);
        _urlPrompt.TryOpen();
        return true;
    }

    private void OnUrlPromptSubmitted(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        SetHeadshotStatus(Lang.Get("thebasics:headshot-status-uploading"));
        _headshotCallbacks?.UploadFromUrl?.Invoke(_view?.TargetPlayerUid, url);
    }

    private bool OnHeadshotClearClicked()
    {
        _headshotCallbacks?.ClearHeadshot?.Invoke(_view?.TargetPlayerUid);
        SetHeadshotStatus(Lang.Get("thebasics:headshot-status-clearing"));
        return true;
    }

    private void FinishDraft()
    {
        // A closed dialog may be disposed long after another editor has saved its draft.
        // Give this one a final flush, then never let it retry over the newer file.
        _listening = false;
        FlushDraft();
        _localDraft = null;
    }

    public override void Dispose()
    {
        FinishDraft();
        base.Dispose();
    }

    public override void OnGuiClosed()
    {
        FinishDraft();
        base.OnGuiClosed();
        _urlPrompt?.TryClose();
        _urlPrompt = null;
        CancelDiscardConfirmation(closing: true);
        if (!_closing)
        {
            _closing = true;
            _onClosed?.Invoke();
        }
    }

    private ElementBounds AddFields(GuiElementContainer container, ElementBounds row, IList<(int Index, CharacterSheetFieldViewMessage Field)> fields)
    {
        var rowWidth = row.fixedWidth;
        const double HalfGap = 12;
        var halfWidth = Math.Max(60, (rowWidth - HalfGap) / 2);

        var i = 0;
        while (i < fields.Count)
        {
            var current = fields[i];
            var currentIsHalf = IsHalfWidth(current.Field);
            var pairable = currentIsHalf
                && i + 1 < fields.Count
                && IsHalfWidth(fields[i + 1].Field);

            if (pairable)
            {
                var next = fields[i + 1];
                AddFieldCell(container, row.fixedY, current.Index, current.Field, x: 0, width: halfWidth);
                AddFieldCell(container, row.fixedY, next.Index, next.Field, x: halfWidth + HalfGap, width: halfWidth);
                var rowHeight = Math.Max(GetCellHeight(current.Field), GetCellHeight(next.Field));
                row = ElementBounds.Fixed(0, row.fixedY + rowHeight + 8, rowWidth, row.fixedHeight);
                i += 2;
            }
            else
            {
                var width = currentIsHalf ? halfWidth : rowWidth;
                AddFieldCell(container, row.fixedY, current.Index, current.Field, x: 0, width: width);
                row = ElementBounds.Fixed(0, row.fixedY + GetCellHeight(current.Field) + 8, rowWidth, row.fixedHeight);
                i += 1;
            }
        }

        if (fields.Count == 0)
        {
            AddRichtext(container, VtmlUtils.EscapeVtml(_view?.Message ?? Lang.Get("thebasics:charsheet-empty")), row.FlatCopy().WithFixedHeight(28));
            row = row.BelowCopy(0, 28);
        }

        return row;
    }

    /// <summary>
    /// Renders a single field (label + input/value) inside <paramref name="container"/> at the given
    /// <paramref name="x"/> offset and <paramref name="width"/>, with the label at <paramref name="topY"/>.
    /// The caller decides how to advance the row position so paired half-width fields can share a row.
    /// </summary>
    private void AddFieldCell(
        GuiElementContainer container,
        double topY,
        int fieldIndex,
        CharacterSheetFieldViewMessage field,
        double x,
        double width)
    {
        var label = field.Optional ? field.Label : field.Label + " *";
        var labelBounds = ElementBounds.Fixed(x, topY, width, 24);
        container.Add(new GuiElementStaticText(capi, label, EnumTextOrientation.Left, labelBounds, CairoFont.WhiteSmallText().WithWeight(Cairo.FontWeight.Bold)));

        var inputY = topY + 22;
        if (IsUnfinished(field))
        {
            var outline = Selection(field.FieldId, ElementBounds.Fixed(x, topY, width, GetCellHeight(field)));
            outline.Unfinished = true;
            container.Add(outline);
            return;
        }
        if (field.CanEdit)
        {
            var inputBounds = ElementBounds.Fixed(x, inputY, width, GetEditControlHeight(field));
            AddEditableField(el => container.Add(PreviewAnswer(el)), inputBounds, field, fieldIndex);
        }
        else
        {
            var value = string.IsNullOrWhiteSpace(field.Value) ? Lang.Get("thebasics:charsheet-unset") : field.Value;
            var valueBounds = ElementBounds.Fixed(x, inputY, width, GetReadOnlyHeight(value));
            AddRichtext(container, VtmlUtils.EscapeVtml(value), valueBounds);
        }
        if (_templateBounds != null) container.Add(Selection(field.FieldId, ElementBounds.Fixed(x, topY, width, GetCellHeight(field))));
    }

    private static bool IsHalfWidth(CharacterSheetFieldViewMessage field)
    {
        return CharacterSheetFieldWidths.Normalize(field.Width) == CharacterSheetFieldWidths.Half;
    }

    private static double GetCellHeight(CharacterSheetFieldViewMessage field)
    {
        // Label height + input/value height. Used to align paired half-width cells vertically.
        var inputH = field.CanEdit ? GetEditControlHeight(field) : GetReadOnlyHeight(field.Value);
        return 22 + inputH;
    }

    /// <summary>
    /// Builds the editable input element for a field and registers it under its <paramref name="index"/>
    /// in the appropriate dictionary so OnSave can find it. The caller passes in the "add to parent"
    /// step — this lets the same builder serve both the scrollable container and the headshot row.
    /// </summary>
    private void AddEditableField(Action<GuiElement> add, ElementBounds inputBounds, CharacterSheetFieldViewMessage field, int index)
    {
        if (field.Type == CharacterSheetFieldTypes.Option && field.Options?.Count > 0)
        {
            AddOptionField(add, inputBounds, field, index);
            return;
        }

        if (field.Type == CharacterSheetFieldTypes.LongString)
        {
            AddLongStringField(add, inputBounds, field, index);
            return;
        }

        AddTextField(add, inputBounds, field, index);
    }

    private void AddOptionField(Action<GuiElement> add, ElementBounds inputBounds, CharacterSheetFieldViewMessage field, int index)
    {
        var values = field.Optional ? new[] { string.Empty }.Concat(field.Options).ToArray() : field.Options.ToArray();
        var displayValues = field.Optional ? new[] { Lang.Get("thebasics:charsheet-unset") }.Concat(field.Options).ToArray() : values;
        var initialValue = InitialValue(field);
        var selectedIndex = string.IsNullOrWhiteSpace(initialValue) && field.Optional
            ? 0
            : Math.Max(0, Array.FindIndex(values, option => option.Equals(initialValue, StringComparison.OrdinalIgnoreCase)));
        var dropDown = new GuiElementDropDown(capi, values, displayValues, selectedIndex, (value, _) => RecordEdit(index, value), inputBounds, CairoFont.WhiteSmallText(), multiSelect: false);
        _dropDowns[index] = dropDown;
        add(dropDown);
    }

    private void AddLongStringField(Action<GuiElement> add, ElementBounds inputBounds, CharacterSheetFieldViewMessage field, int index)
    {
        var viewport = new TextAreaContainer(capi, inputBounds) { Tabbable = true, unscaledCellSpacing = 0 };
        var textBounds = ElementBounds.Fixed(0, 0, inputBounds.fixedWidth - GuiElementScrollbar.DefaultScrollbarWidth - 7, inputBounds.fixedHeight);
        var textArea = new ScrollableTextArea(capi, textBounds, value => RecordEdit(index, value), CairoFont.TextInput());
        textArea.Scrollbar = new GuiElementScrollbar(capi, textArea.OnScroll, ElementStdBounds.VerticalScrollbar(textBounds));
        viewport.Add(textArea);
        viewport.Add(textArea.Scrollbar);
        textArea.InsideClipBounds = viewport.Bounds;
        textArea.Scrollbar.InsideClipBounds = viewport.Bounds;
        if (field.MaxLength > 0)
        {
            textArea.SetMaxLength(field.MaxLength);
        }

        _textAreas[index] = textArea;
        _textAreaInitialValues[index] = InitialValue(field);
        add(viewport);
    }

    private void AddTextField(Action<GuiElement> add, ElementBounds inputBounds, CharacterSheetFieldViewMessage field, int index)
    {
        var textInput = new ScrollClippedTextInput(capi, inputBounds, value => RecordEdit(index, value), CairoFont.TextInput());
        textInput.SetValue(InitialValue(field));
        if (field.MaxLength > 0)
        {
            textInput.SetMaxLength(field.MaxLength);
        }

        _textInputs[index] = textInput;
        add(textInput);
    }

    private void SetDeferredTextAreaValues()
    {
        foreach (var (index, value) in _textAreaInitialValues)
        {
            if (_textAreas.TryGetValue(index, out var textArea))
            {
                textArea.SetValue(value);
            }
        }
    }

    private void AddRichtext(GuiElementContainer container, string vtmlCode, ElementBounds bounds)
    {
        container.Add(new GuiElementRichtext(capi, VtmlUtil.Richtextify(capi, vtmlCode, CairoFont.WhiteSmallText()), bounds));
    }

    private bool OnSave()
    {
        if (_templateBounds != null || ApplyDeferredIfClean() || _keepDraftOnClose) return true;
        if (!_draftState.TryBeginRequest(JsonConvert.SerializeObject(CaptureInputValues()))) return true;
        FlushDraft();
        _submittedValues = EditableValues();
        var request = new CharacterSheetSaveRequest
        {
            TargetPlayerUid = _view.TargetPlayerUid,
            ExpectedRevision = _view.Revision,
            IsAdminAction = _view.IsAdminView
        };

        for (var index = 0; index < _view.Fields.Count; index++)
        {
            var field = _view.Fields[index];
            if (!field.CanEdit)
            {
                continue;
            }

            var value = _submittedValues[request.Fields.Count];
            request.Fields.Add(new CharacterSheetFieldValueMessage
            {
                FieldId = field.FieldId,
                Value = value,
                Unchanged = value == (field.Value ?? string.Empty)
            });
        }

        _onSave(request);
        return true;
    }

    private bool OnGuide()
    {
        return HandbookGuide.Open(capi, HandbookGuide.CharacterSheetPage);
    }

    private bool HasUnsavedChanges()
    {
        if (_recovering || _view == null || !_view.CanEdit || !_view.Success || _view.Fields == null)
        {
            return false;
        }

        return _draftState.IsDirty(JsonConvert.SerializeObject(CaptureInputValues()));
    }

    private void ShowConfirmation(string prompt, Action<bool> answer)
    {
        GuiDialogConfirm confirmation = null;
        confirmation = new GuiDialogConfirm(capi, prompt, ok =>
        {
            // A queued click from the previous sheet must never reach the new one.
            if (!ReferenceEquals(confirmation, _unsavedCloseConfirm)) return;
            _unsavedCloseConfirm = null;
            answer(ok);
        });
        _unsavedCloseConfirm = confirmation;
        confirmation.TryOpen();
    }

    private void CancelDiscardConfirmation(bool closing = false)
    {
        var confirmation = _unsavedCloseConfirm;
        var closeParent = !closing && _afterDiscardConfirmed != null && confirmation?.IsOpened() == true;
        _unsavedCloseConfirm = null;
        confirmation?.TryClose();
        // Keep the request to close the character window, never consent to discard another sheet.
        if (closeParent) ConfirmClose(discard: false);
        else _afterDiscardConfirmed = null;
    }

    private void ConfirmClose(bool discard = true)
    {
        if (_unsavedCloseConfirm?.IsOpened() == true) return;
        var prompt = !discard ? "thebasics:charsheet-close-refreshed" :
            _localDraft == null ? "thebasics:charsheet-close-no-draft" :
            _keepDraftOnClose ? "thebasics:charsheet-draft-write-failed" :
            _localDraft.HasEarlierDrafts ? "thebasics:charsheet-close-unsaved-earlier" : "thebasics:charsheet-close-unsaved-confirm";
        ShowConfirmation(Lang.Get(prompt), ok =>
        {
            var afterClose = _afterDiscardConfirmed;
            _afterDiscardConfirmed = null;
            if (!ok) return;

            if (!discard)
            {
                if (TryCloseFromParent(afterClose)) afterClose?.Invoke();
                return;
            }

            // A failed last write must never delete the previous recoverable version.
            if (!_keepDraftOnClose) DiscardLocalDraft();
            if (TryCloseWithoutPrompt()) afterClose?.Invoke();
        });
    }

    private string GetFieldInputValue(int index, CharacterSheetFieldViewMessage field)
    {
        if (field.Type == CharacterSheetFieldTypes.Option && field.Options?.Count > 0)
        {
            return _dropDowns.TryGetValue(index, out var dropDown) ? dropDown.SelectedValue : string.Empty;
        }

        if (field.Type == CharacterSheetFieldTypes.LongString)
        {
            return _textAreas.TryGetValue(index, out var textArea) ? textArea.GetText() : string.Empty;
        }

        return _textInputs.TryGetValue(index, out var textInput) ? textInput.GetText() : string.Empty;
    }

    internal void RestoreTemplateScroll(float value)
    {
        if (_templateBounds == null || _scrollContainer == null) return;
        var scroll = SingleComposer.GetScrollbar("scrollbar");
        scroll.CurrentYPosition = value;
        OnNewScrollbarValue(value);
    }

    private void OnNewScrollbarValue(float value)
    {
        if (_scrollContainer == null)
        {
            return;
        }

        _scrollContainer.Bounds.fixedY = -Math.Max(0, value);
        RecalculateScrolledBounds(_scrollContainer.Bounds);
    }

    private bool OnCancel()
    {
        TryClose();
        return true;
    }

    private void OnTitleBarCloseClicked()
    {
        TryClose();
    }

    private static void RecalculateScrolledBounds(ElementBounds bounds)
    {
        bounds.MarkDirtyRecursive();
        bounds.CalcWorldBounds();
    }

    private static double CalculateContentHeight(IList<CharacterSheetFieldViewMessage> fields, CharacterSheetViewMessage view)
    {
        var height = 12.0;
        if (view?.Success == false)
        {
            return 56;
        }

        // Mirror AddFields' pair-when-adjacent rule so the scroll content sizes match the rendered layout.
        var i = 0;
        while (i < fields.Count)
        {
            var current = fields[i];
            var pairable = IsHalfWidth(current)
                && i + 1 < fields.Count
                && IsHalfWidth(fields[i + 1]);

            if (pairable)
            {
                height += GetPairedFieldHeight(current, fields[i + 1]);
                i += 2;
            }
            else
            {
                height += GetSingleFieldHeight(current);
                i += 1;
            }
        }

        if (fields.Count == 0 || !string.IsNullOrWhiteSpace(view?.Message))
        {
            height += 36;
        }

        return Math.Max(80, height + ScrollContentBottomPadding);
    }

    private static double GetPairedFieldHeight(CharacterSheetFieldViewMessage first, CharacterSheetFieldViewMessage second)
    {
        return Math.Max(GetCellHeight(first), GetCellHeight(second)) + 8;
    }

    private static double GetSingleFieldHeight(CharacterSheetFieldViewMessage field)
    {
        return field.CanEdit ? GetEditableFieldHeight(field) : 44 + GetReadOnlyHeight(field.Value);
    }

    private static double GetEditableFieldHeight(CharacterSheetFieldViewMessage field)
    {
        return 30 + GetEditControlHeight(field) + 8;
    }

    private static double GetEditControlHeight(CharacterSheetFieldViewMessage field)
    {
        return field.Type == CharacterSheetFieldTypes.LongString ? GetLongTextInputHeight(field.EditorRows) : 30;
    }

    private static double GetLongTextInputHeight(int editorRows)
    {
        var rows = GetEditorRows(editorRows);
        return LongTextBaseHeight + rows * LongTextRowHeight;
    }

    private static int GetEditorRows(int editorRows)
    {
        return editorRows > 0 ? Math.Clamp(editorRows, 2, 16) : DefaultLongTextRows;
    }

    private static double GetReadOnlyHeight(string value)
    {
        var lineCount = Math.Max(1, (value ?? string.Empty).Split('\n').Length);
        var wrappedLines = Math.Max(0, (value ?? string.Empty).Length / 72);
        return Math.Min(120, 22 + (lineCount + wrappedLines - 1) * 18);
    }

    private sealed class DialogLayout
    {
        public double ScrollHeight { get; init; }
        public double HeadshotTop { get; init; }
        public double ButtonY { get; init; }
        public double ButtonHeight { get; init; }
        public ElementBounds BodyBounds { get; init; }
        public ElementBounds ScrollClipBounds { get; init; }
        public ElementBounds ScrollInsetBounds { get; init; }
        public ElementBounds ScrollContentBounds { get; init; }
        public ElementBounds Row { get; init; }
        public ElementBounds DialogBounds { get; init; }
    }

    private sealed class SafeGuiElementContainer : GuiElementContainer
    {
        public SafeGuiElementContainer(ICoreClientAPI capi, ElementBounds bounds) : base(capi, bounds)
        {
        }

        public override void OnFocusGained()
        {
            if (FirstTabbableElement == null)
            {
                return;
            }

            base.OnFocusGained();
        }

    }

    private sealed class ScrollClippedTextInput : GuiElementTextInput
    {
        public ScrollClippedTextInput(ICoreClientAPI capi, ElementBounds bounds, Action<string> onTextChanged, CairoFont font)
            : base(capi, bounds, onTextChanged, font)
        {
        }

        public override void RenderInteractiveElements(float deltaTime)
        {
            if (!IsFullyInsideClip())
            {
                return;
            }

            base.RenderInteractiveElements(deltaTime);
        }

        private bool IsFullyInsideClip()
        {
            if (InsideClipBounds == null)
            {
                return true;
            }

            var clipTop = InsideClipBounds.renderY;
            var clipBottom = InsideClipBounds.renderY + InsideClipBounds.OuterHeight;
            var elementTop = Bounds.renderY;
            var elementBottom = Bounds.renderY + Bounds.OuterHeight;

            var tolerance = scaled(TextInputClipTolerance);
            return elementTop >= clipTop - tolerance && elementBottom <= clipBottom + tolerance;
        }
    }

    private sealed class TextAreaContainer : GuiElementContainer
    {
        public TextAreaContainer(ICoreClientAPI capi, ElementBounds bounds) : base(capi, bounds)
        {
        }

        public override void OnMouseDown(ICoreClientAPI api, MouseEvent args)
        {
            if (IsPositionInside(args.X, args.Y)) base.OnMouseDown(api, args);
        }

        public override void OnMouseWheel(ICoreClientAPI api, MouseWheelEventArgs args)
        {
            if (IsPositionInside(api.Input.MouseX, api.Input.MouseY)) base.OnMouseWheel(api, args);
        }

        public override void RenderInteractiveElements(float deltaTime)
        {
            var pushedParentClip = false;
            if (InsideClipBounds != null)
            {
                api.Render.PushScissor(InsideClipBounds, stacking: true);
                pushedParentClip = true;
            }

            api.Render.PushScissor(Bounds, stacking: true);
            base.RenderInteractiveElements(deltaTime);
            api.Render.PopScissor();

            if (pushedParentClip)
            {
                api.Render.PopScissor();
            }
        }
    }

}
