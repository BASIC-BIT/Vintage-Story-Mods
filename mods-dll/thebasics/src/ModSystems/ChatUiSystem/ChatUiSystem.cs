#pragma warning disable S1541 // Client UI orchestration is legacy integration glue; split in a dedicated refactor.
#pragma warning disable S2696 // Static client state is required by Harmony patch callbacks and reset on Dispose.
#pragma warning disable S3011 // Reflection accesses private Vintage Story UI state for compatibility patches.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using thebasics.Configs;
using thebasics.Models;
using thebasics.ModSystems.AdminConfig;
using thebasics.ModSystems.DiceRolling;
using thebasics.ModSystems.ChatHistory.Models;
using thebasics.ModSystems.CharacterSheets;
using thebasics.ModSystems.Notes.Models;
using thebasics.ModSystems.SceneDescriptions;
using thebasics.Utilities;
using thebasics.Utilities.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Util;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace thebasics.ModSystems.ChatUiSystem;

[HarmonyPatch]
public class ChatUiSystem : ModSystem
{
    private static ICoreClientAPI _api;
    private Harmony _harmony;
    private static int? _proximityGroupId = null;
    private static int? _lastSelectedGroupId = null;
    private static ModConfig _config = null;
    private static HudDialogChat _chatTabDialog;
    private static readonly ChatDisplayClear ClearedChat = new();
    private static GuiTab[] _chatTabGameOrder;
    private static readonly System.Collections.Generic.List<System.Action> _pendingConfigActions = new System.Collections.Generic.List<System.Action>();

    private static IClientNetworkChannel _clientConfigChannel;
    private static SafeClientNetworkChannel _safeNetworkChannel;
    private static bool _lastClientChannelConnected;
    private static bool _usingRptts = false;
    private static dynamic _rpttsApi = null;
    private static dynamic _rpttsChatSystem = null;
    private static CharacterSheetDialog _characterSheetDialog;
    private static CharacterSheetSettingsDialog _characterSheetSettingsDialog;
    private static CharacterSheetMessageDialog _characterSheetMessageDialog;
    private static LanguageConfigDialog _languageConfigDialog;
    private static CharacterSheetFieldConfigDialog _characterSheetFieldConfigDialog;
    private static PlayerNotesDialog _playerNotesDialog;
    private static ChatHistoryDialog _chatHistoryDialog;
    private static bool _pendingCharacterSheetSave;
    private static readonly DialogRequestTracker CharacterSheetRequests = new();
    private static readonly DialogRequestTracker NotesRequests = new();
    private static readonly DialogRequestTracker LanguageRequests = new();
    private static bool _pendingCharacterSheetOpenFromCharacterDialog;
    private static int _characterSheetAutoOpenChoice;
    private static long _nextCharacterSheetAutoOpenRequestId;
    private static long _pendingCharacterSheetAutoOpenRequestId;
    private static bool _characterDialogSheetAutoOpenHandled;
    private static bool _suppressNextCharacterDialogSheetOpen;
    private static bool _characterSheetOpenedFromCharacterDialog;
    private static CharacterSheetViewMessage _lastOwnCharacterSheetView;
    private static string _characterDialogTitleOverride;
    private static GuiDialogCharacterBase _characterDialog;
    private static bool _characterDialogHooked;
    private const int RpttsInitMaxAttempts = 3;
    private static int _rpttsInitAttempts = 0;
    private static bool _rpttsInitScheduled = false;
    private static bool _rpttsExplicitModeApplied = false;

    private static TypingIndicatorRenderer _typingIndicatorRenderer;
    private static PlacedBubbleRenderer _placedBubbleRenderer;
    private static readonly Dictionary<long, ChatTypingIndicatorState> _typingStatesByEntityId = new Dictionary<long, ChatTypingIndicatorState>();
    private static ChatTypingIndicatorState? _lastSentTypingState;
    private static string _lastChatInputText;
    private static long _lastChatInputChangeMs;
    private static ConfirmingConfigAdminDialog _configAdminDialog;
    private static SetupWizardClientController _setupWizardController;
    private static SetupWizardCaptureAdapter _setupWizardCapture;
    private static ConfigSearchDialog _configSearchDialog;
    private static string _configSearchQuery = string.Empty;
    private static ConfigSearchResult _configSearchTarget;
    private static bool _configAdminReplacing;
    private static Dictionary<string, string> _configAdminDraft = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string> _configAdminLoadedDraft = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> _configAdminReviewedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static IReadOnlyList<ConfigAdminPrivilegeSuggestion> _configAdminPrivilegeSuggestions = Array.Empty<ConfigAdminPrivilegeSuggestion>();
    private static string _configAdminStatusMessage;
    private static string _configAdminSelectedGroup;
    private static GuiDialogConfirm _configAdminUnsavedCloseConfirm;
    private static bool _configAdminOpenQueued;
    private static bool _returnToConfigAdminAfterLanguageDialog;
    private static bool _returnToConfigAdminAfterCharacterSheetFieldDialog;

    private static HeadshotClientCache _headshotCache;
    private static HttpClient _headshotHttpClient;
    private static FileDropDelegate _headshotFileDropHandler;
    private static bool _headshotFileDropSubscribed;
    private static long _headshotPendingRequestId;
    private static readonly Dictionary<string, long> _headshotFetchAttemptedAtMs = new();
    private const long HeadshotFetchRetryWindowMs = 30_000;

    private static void DebugLog(string message)
    {
        if (_config?.DebugMode == true)
        {
            _api?.Logger.Debug(message);
        }
    }

    internal static bool IsDebugModeEnabled()
    {
        return _config?.DebugMode == true;
    }

    public override bool ShouldLoad(EnumAppSide side) => side.IsClient();

    public override void StartClientSide(ICoreClientAPI api)
    {
        base.StartClientSide(api);
        _api = api;
        _rpttsApi = null;
        _rpttsChatSystem = null;
        _usingRptts = false;
        _rpttsInitAttempts = 0;
        _rpttsInitScheduled = false;
        _rpttsExplicitModeApplied = false;
        ScheduleRpttsInitialization();

        RegisterForServerSideConfig();
        RegisterCharacterSheetUi(api);
        // Also clean up drafts for admins who can no longer open an editable sheet.
        try { SheetDraft.PruneExpired(CharacterSheetDialog.DraftDirectory(api)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }

        // Renderer is cheap when disabled; keep it always registered.
        _typingIndicatorRenderer = new TypingIndicatorRenderer(api);
        api.Event.RegisterRenderer(_typingIndicatorRenderer, EnumRenderStage.Ortho, "thebasics-typingindicator");

        _placedBubbleRenderer = new PlacedBubbleRenderer(api);
        api.Event.RegisterRenderer(_placedBubbleRenderer, EnumRenderStage.Ortho, "thebasics-placedbubbles");

        // Register event handlers
        _api.Event.PlayerJoin += OnPlayerJoin;
        _api.Event.PlayerEntitySpawn += OnPlayerEntitySpawn;
        _api.Event.OnSendChatMessage += OnClearChatCommand;
        // Initialize Harmony patches if needed
        if (!Harmony.HasAnyPatches(Mod.Info.ModID))
        {
            DebugLog("[THEBASICS] Applying Harmony patches");
            _harmony = new Harmony(Mod.Info.ModID);
            _harmony.PatchAll();
        }

    }

    private static void RegisterCharacterSheetUi(ICoreClientAPI api)
    {
        api.Input.RegisterHotKey("thebasicscharsheet", Lang.Get("thebasics:charsheet-gui-title"), GlKeys.B, HotkeyType.HelpAndOverlays, altPressed: false, ctrlPressed: true, shiftPressed: true);
        api.Input.SetHotKeyHandler("thebasicscharsheet", OnCharacterSheetHotkey);
        HookCharacterDialog(api);
    }

    private static void OnClearChatCommand(int groupId, ref string message, ref EnumHandling handling)
    {
        var command = message.Trim();
        var clear = command.Equals("/clear", StringComparison.OrdinalIgnoreCase) || command.Equals(".clear", StringComparison.OrdinalIgnoreCase);
        var undo = command.Equals("/clearundo", StringComparison.OrdinalIgnoreCase) || command.Equals(".clearundo", StringComparison.OrdinalIgnoreCase);
        if ((!clear && !undo) || _chatTabDialog == null || _api?.World is not ClientMain game ||
            !game.ChatHistoryByPlayerGroup.TryGetValue(groupId, out var history)) return;

        handling = EnumHandling.PreventSubsequent;
        if (clear) ClearedChat.Clear(history);
        else ClearedChat.Undo(history);
        AccessTools.Method(typeof(HudDialogChat), "UpdateText").Invoke(_chatTabDialog, null);
    }

    private static bool OnCharacterSheetHotkey(KeyCombination combination)
    {
        if (_characterSheetDialog?.IsOpened() == true)
        {
            _characterSheetDialog.TryClose();
            return true;
        }

        RequestOwnCharacterSheet();
        return true;
    }

    private static void HookCharacterDialog(ICoreClientAPI api)
    {
        if (_characterDialogHooked)
        {
            return;
        }

        _characterDialog = api.Gui.LoadedGuis.Find(dialog => dialog is GuiDialogCharacterBase) as GuiDialogCharacterBase;
        if (_characterDialog == null)
        {
            api.Event.RegisterCallback(_ => HookCharacterDialog(api), 1000);
            return;
        }

        _characterDialog.ComposeExtraGuis += OnCharacterDialogComposed;
        _characterDialogHooked = true;
    }

    private static void OnCharacterDialogComposed()
    {
        if (_suppressNextCharacterDialogSheetOpen)
        {
            _suppressNextCharacterDialogSheetOpen = false;
            return;
        }

        if (!ShouldAutoOpenCharacterSheet(_config, _characterSheetAutoOpenChoice) || _characterDialogSheetAutoOpenHandled || _characterSheetDialog?.IsOpened() == true || _pendingCharacterSheetOpenFromCharacterDialog)
        {
            return;
        }

        // Tab changes also compose the character window. Dismissing the sheet must
        // keep it dismissed until the character window is closed and opened again.
        _characterDialogSheetAutoOpenHandled = true;
        _characterSheetOpenedFromCharacterDialog = true;
        var showedCachedSheet = _lastOwnCharacterSheetView != null && _characterSheetDialog == null;
        if (showedCachedSheet)
        {
            OpenCharacterSheetDialog(_lastOwnCharacterSheetView, cached: true);
        }

        _pendingCharacterSheetOpenFromCharacterDialog = true;
        var requestId = ++_nextCharacterSheetAutoOpenRequestId;
        _pendingCharacterSheetAutoOpenRequestId = requestId;
        _pendingCharacterSheetSave = false;
        SendDialogRequest(new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeOwn, AutoOpenRequestId = requestId }, () =>
        {
            if (_pendingCharacterSheetAutoOpenRequestId != requestId) return;
            _pendingCharacterSheetAutoOpenRequestId = 0;
            _pendingCharacterSheetOpenFromCharacterDialog = false;
            if (!showedCachedSheet) _characterDialogSheetAutoOpenHandled = false;
        });
    }

    private static void RequestOwnCharacterSheet()
    {
        SendCharacterSheetRequest(new CharacterSheetOpenRequest { Mode = CharacterSheetOpenRequest.ModeOwn });
    }

    internal static bool ShouldAutoOpenCharacterSheet(ModConfig config, int choice) =>
        config?.EnableCharacterSheets == true && (choice switch
        {
            1 => true,
            2 => false,
            _ => config.CharacterSheetAutoOpenOnCharacterScreen
        });

    private static void SendCharacterSheetRequest(CharacterSheetOpenRequest request)
    {
        var supersedesAutoOpen = _pendingCharacterSheetAutoOpenRequestId != 0;
        _pendingCharacterSheetAutoOpenRequestId = 0;
        _pendingCharacterSheetOpenFromCharacterDialog = false;
        if (supersedesAutoOpen)
        {
            _characterSheetOpenedFromCharacterDialog = false;
        }
        _pendingCharacterSheetSave = false;
        _safeNetworkChannel?.SendPacketSafely(request);
    }

    private static void SendTrackedCharacterSheetRefresh(CharacterSheetOpenRequest request)
    {
        var requestId = ++_nextCharacterSheetAutoOpenRequestId;
        request.AutoOpenRequestId = requestId;
        _pendingCharacterSheetAutoOpenRequestId = requestId;
        SendDialogRequest(request, () =>
        {
            if (_pendingCharacterSheetAutoOpenRequestId == requestId) _pendingCharacterSheetAutoOpenRequestId = 0;
        });
    }

    private static void SendCharacterSheetSaveRequest(CharacterSheetSaveRequest request)
    {
        _pendingCharacterSheetSave = true;
        var dialog = _characterSheetDialog;
        request.RequestId = BeginDialogRequest(CharacterSheetRequests, () =>
        {
            dialog?.OnRequestFailed();
            if (ReferenceEquals(dialog, _characterSheetDialog)) _pendingCharacterSheetSave = false;
        });
        SendDialogRequest(request, () => CharacterSheetRequests.Fail(request.RequestId));
    }

    private static long BeginDialogRequest(DialogRequestTracker tracker, Action onFailure, Action onTimeout = null)
    {
        return tracker.Begin(onFailure, (callback, delay) => _api.Event.RegisterCallback(_ => callback(), delay), onTimeout);
    }

    private static void SendDialogRequest<T>(T message, Action onFailure)
    {
        if (_safeNetworkChannel == null) onFailure();
        else _safeNetworkChannel.SendPacketSafely(message, onFailure);
    }


    // Queue an action to be executed once we have the config from server
    private static void QueueConfigAction(System.Action action)
    {
        if (_config != null)
        {
            // If we already have the config, execute immediately
            action();
        }
        else
        {
            // Otherwise queue for later execution
            _pendingConfigActions.Add(action);
            DebugLog("[THEBASICS] Action queued until config is received");
        }
    }

    // Process all queued actions
    private static void ProcessConfigActionQueue()
    {
        DebugLog($"[THEBASICS] Processing {_pendingConfigActions.Count} queued actions");

        foreach (var action in _pendingConfigActions)
        {
            try
            {
                action();
            }
            catch (System.Exception e)
            {
                _api.Logger.Error($"[THEBASICS] Error executing queued action: {e}");
            }
        }

        _pendingConfigActions.Clear();
    }

    private static void OnPlayerJoin(IClientPlayer byPlayer)
    {
        // Only send ready message when the local player joins, not when any player joins
        if (byPlayer.PlayerUID == _api.World.Player.PlayerUID)
        {
            DebugLog("THEBASICS - Local player joined, attempting to send ready message to server");

            // Use safe packet sending with connection checking and retry mechanism
            // The server will only send config after receiving this ready message
            _safeNetworkChannel?.SendPacketSafely(new TheBasicsClientReadyMessage());
        }
    }

    private static void OnPlayerEntitySpawn(IClientPlayer byPlayer)
    {
        ApplyClientNametagSettings(byPlayer?.Entity);
    }

    private void RegisterForServerSideConfig()
    {
        _clientConfigChannel = _api.Network.RegisterChannel("thebasics")
            .RegisterMessageType<TheBasicsConfigMessage>()
            .RegisterMessageType<TheBasicsConfigAdminOpenMessage>()
            .RegisterMessageType<TheBasicsConfigAdminSaveMessage>()
            .RegisterMessageType<TheBasicsConfigAdminResultMessage>()
            .RegisterMessageType<TheBasicsLanguageConfigOpenRequest>()
            .RegisterMessageType<TheBasicsLanguageConfigOpenMessage>()
            .RegisterMessageType<TheBasicsLanguageConfigSaveMessage>()
            .RegisterMessageType<TheBasicsLanguageConfigResultMessage>()
            .RegisterMessageType<TheBasicsCharacterSheetFieldConfigOpenRequest>()
            .RegisterMessageType<TheBasicsCharacterSheetFieldConfigOpenMessage>()
            .RegisterMessageType<TheBasicsCharacterSheetFieldConfigSaveMessage>()
            .RegisterMessageType<TheBasicsCharacterSheetFieldConfigResultMessage>()
            .RegisterMessageType<TheBasicsClientReadyMessage>()
            .RegisterMessageType<ChannelSelectedMessage>()
            .RegisterMessageType<ProximitySpeechMessage>()
            .RegisterMessageType<ChatTypingStateMessage>()
            .RegisterMessageType<ChatterSoundMessage>()
            .RegisterMessageType<PlacedEnvironmentMessage>()
            .RegisterMessageType<CharacterSheetOpenRequest>()
            .RegisterMessageType<CharacterSheetSaveRequest>()
            .RegisterMessageType<CharacterSheetViewMessage>()
            .RegisterMessageType<HeadshotUploadRequest>()
            .RegisterMessageType<HeadshotUploadResult>()
            .RegisterMessageType<HeadshotFetchRequest>()
            .RegisterMessageType<HeadshotFetchResult>()
            .RegisterMessageType<HeadshotClearRequest>()
            .RegisterMessageType<TheBasicsNotesOpenRequest>()
            .RegisterMessageType<TheBasicsNotesSaveMessage>()
            .RegisterMessageType<TheBasicsNotesViewMessage>()
            .RegisterMessageType<TheBasicsChatHistoryQueryRequest>()
            .RegisterMessageType<TheBasicsChatHistoryResultMessage>()
            .RegisterMessageType<DiceRollSoundMessage>()
            .RegisterMessageType<SceneReadMarksMessage>()
            .RegisterMessageType<TheBasicsSetupWizardRequestMessage>()
            .RegisterMessageType<TheBasicsSetupWizardResultMessage>()
            .SetMessageHandler<TheBasicsConfigMessage>(OnServerConfigMessage)
            .SetMessageHandler<TheBasicsConfigAdminOpenMessage>(OnConfigAdminOpenMessage)
            .SetMessageHandler<TheBasicsConfigAdminResultMessage>(OnConfigAdminResultMessage)
            .SetMessageHandler<TheBasicsSetupWizardResultMessage>(message => _setupWizardController?.HandleResult(message))
            .SetMessageHandler<TheBasicsLanguageConfigOpenMessage>(OnLanguageConfigOpenMessage)
            .SetMessageHandler<TheBasicsLanguageConfigResultMessage>(OnLanguageConfigResultMessage)
            .SetMessageHandler<TheBasicsCharacterSheetFieldConfigOpenMessage>(OnCharacterSheetFieldConfigOpenMessage)
            .SetMessageHandler<TheBasicsCharacterSheetFieldConfigResultMessage>(OnCharacterSheetFieldConfigResultMessage)
            .SetMessageHandler<ProximitySpeechMessage>(OnProximitySpeechMessage)
            .SetMessageHandler<ChatTypingStateMessage>(OnChatTypingStateMessage)
            .SetMessageHandler<ChatterSoundMessage>(OnChatterSoundMessage)
            .SetMessageHandler<PlacedEnvironmentMessage>(OnPlacedEnvironmentMessage)
            .SetMessageHandler<CharacterSheetViewMessage>(OnCharacterSheetViewMessage)
            .SetMessageHandler<HeadshotUploadResult>(OnHeadshotUploadResult)
            .SetMessageHandler<HeadshotFetchResult>(OnHeadshotFetchResult)
            .SetMessageHandler<TheBasicsNotesViewMessage>(OnNotesViewMessage)
            .SetMessageHandler<TheBasicsChatHistoryResultMessage>(OnChatHistoryResultMessage)
            .SetMessageHandler<SceneReadMarksMessage>(SceneReadMarks.ReplaceClientMarks)
            .SetMessageHandler<DiceRollSoundMessage>(OnDiceRollSoundMessage);

        // Initialize the safe network channel wrapper
        var config = new SafeClientNetworkChannel.SafeNetworkChannelConfig
        {
            LogPrefix = "[THEBASICS]",
            EnableDebugLogging = false,
            RetryDelayMs = 2000,
            MaxRetries = 10
        };
        _safeNetworkChannel = new SafeClientNetworkChannel(_clientConfigChannel, _api, config);
        _setupWizardController = new SetupWizardClientController(_api, _safeNetworkChannel,
            () => _api.SendChatMessage("/basic config"));
        _setupWizardCapture = new SetupWizardCaptureAdapter(_api, _setupWizardController.OpenForCapture,
            () => _setupWizardController?.IsCaptureOnly == true ? _setupWizardController.CurrentDialog : null);
    }

    private static void OnCharacterSheetViewMessage(CharacterSheetViewMessage message)
    {
        if (message == null)
        {
            _pendingCharacterSheetOpenFromCharacterDialog = false;
            return;
        }

        if (message.IsSaveResponse && !CharacterSheetRequests.Accept(message.RequestId)) return;

        // A cached sheet can be dismissed before its refresh arrives. Correlate
        // auto-opens so an old window cannot reopen or replace a newer view.
        if (message.AutoOpenRequestId != 0)
        {
            if (message.AutoOpenRequestId != _pendingCharacterSheetAutoOpenRequestId) return;
            _pendingCharacterSheetAutoOpenRequestId = 0;
        }

        UpdateLocalCharacterDisplayName(message);
        CacheOwnCharacterSheetView(message, _api?.World?.Player?.PlayerUID);

        if (!message.Success || message.IsErrorResponse)
        {
            HandleCharacterSheetErrorMessage(message);
            return;
        }

        if (message.SuppressDialogOpen)
        {
            _pendingCharacterSheetOpenFromCharacterDialog = false;
            RefreshCharacterDialogTitle();
            if (_characterSheetDialog?.IsOpened() == true && _characterSheetDialog.CurrentTargetPlayerUid == message.TargetPlayerUid && _characterSheetDialog.IsAdminView == message.IsAdminView)
            {
                _characterSheetDialog.SetView(message);
            }

            return;
        }

        if (message.IsSaveResponse)
        {
            _pendingCharacterSheetSave = false;
            _pendingCharacterSheetOpenFromCharacterDialog = false;
            RefreshCharacterDialogTitle();
            var saveMessage = message.Message;
            message.Message = string.Empty;

            OpenCharacterSheetDialog(message);

            ShowCharacterSheetMessage(saveMessage);
            return;
        }

        _pendingCharacterSheetOpenFromCharacterDialog = false;

        OpenCharacterSheetDialog(message);
    }

    private static void HandleCharacterSheetErrorMessage(CharacterSheetViewMessage message)
    {
        var keptDraft = (message.IsSaveResponse || _pendingCharacterSheetSave) &&
            _characterSheetDialog?.OnSaveRejected(message.ErrorCode) == true;
        if (message.ErrorCode == CharacterSheetViewMessage.ErrorCodeStale) _lastOwnCharacterSheetView = null;
        var suppressDisabledAutoOpenError = _pendingCharacterSheetOpenFromCharacterDialog &&
                                            message.ErrorCode == CharacterSheetViewMessage.ErrorCodeDisabled;

        _pendingCharacterSheetSave = false;
        _pendingCharacterSheetOpenFromCharacterDialog = false;

        if (suppressDisabledAutoOpenError)
        {
            _lastOwnCharacterSheetView = null;
            _characterSheetDialog?.TryClose();
            _characterSheetOpenedFromCharacterDialog = false;
            return;
        }

        if (message.IsSaveResponse && _characterSheetDialog?.IsOpened() == true)
        {
            // The open editor covers the game's error toast.
            ShowCharacterSheetMessage(keptDraft ? Lang.Get("thebasics:charsheet-stale-kept") : message.Message);
            return;
        }

        _characterSheetMessageDialog?.TryClose();
        _api.TriggerIngameError(_api.World, "charsheet", message.Message);
    }

    private static void OpenCharacterSheetDialog(CharacterSheetViewMessage message, bool cached = false)
    {
        if (_characterSheetDialog == null)
        {
            _characterSheetDialog = new CharacterSheetDialog(_api, message, SendCharacterSheetSaveRequest, null,
                BuildHeadshotCallbacks(), OnCharacterSheetDialogClosed, OpenCharacterSheetSettings, cached);
        }
        else
        {
            _characterSheetDialog.SetView(message);
        }

        if (!_characterSheetDialog.IsOpened())
        {
            _characterSheetDialog.TryOpen();
        }

        SubscribeFileDropIfNeeded();
    }

    private static void OnCharacterSheetDialogClosed()
    {
        _characterSheetSettingsDialog?.TryClose();
        _characterSheetSettingsDialog = null;
        CharacterSheetRequests.Reset();
        _pendingCharacterSheetAutoOpenRequestId = 0;
        _characterSheetDialog = null;
        _pendingCharacterSheetOpenFromCharacterDialog = false;
        _characterSheetOpenedFromCharacterDialog = false;
    }

    private static void OpenCharacterSheetSettings()
    {
        if (_characterSheetSettingsDialog?.IsOpened() == true || _config == null) return;
        _characterSheetSettingsDialog = new CharacterSheetSettingsDialog(_api, _config.CharacterSheetAutoOpenOnCharacterScreen, _characterSheetAutoOpenChoice,
            choice => _api.SendChatMessage("/thebasics charsheetautoopen " + (choice switch { 1 => "on", 2 => "off", _ => "default" })));
        _characterSheetSettingsDialog.TryOpen();
    }

    private static HeadshotDialogCallbacks BuildHeadshotCallbacks()
    {
        if (_config?.EnableCharacterHeadshots != true)
        {
            return null;
        }

        return new HeadshotDialogCallbacks
        {
            UrlUploadAllowed = _config.HeadshotUrlAllowed,
            RequestHeadshotForView = OnDialogRequestHeadshotForView,
            UploadFromUrl = OnDialogUploadFromUrl,
            ClearHeadshot = OnDialogClearHeadshot
        };
    }

    private static HeadshotClientCache GetOrCreateHeadshotCache()
    {
        if (_headshotCache == null && _api != null)
        {
            _headshotCache = new HeadshotClientCache(_api);
        }

        return _headshotCache;
    }

    private static HttpClient GetOrCreateHeadshotHttpClient()
    {
        if (_headshotHttpClient != null)
        {
            return _headshotHttpClient;
        }

        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        _headshotHttpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        var version = _api?.ModLoader?.GetMod("thebasics")?.Info?.Version ?? "0";
        _headshotHttpClient.DefaultRequestHeaders.UserAgent.Clear();
        _headshotHttpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("thebasics-headshot", version));
        _headshotHttpClient.DefaultRequestHeaders.Accept.Clear();
        _headshotHttpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("image/png"));
        _headshotHttpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("image/jpeg"));
        return _headshotHttpClient;
    }

    private static void OnDialogRequestHeadshotForView(CharacterSheetDialog dialog, CharacterSheetViewMessage view)
    {
        if (dialog == null || view == null || _config?.EnableCharacterHeadshots != true)
        {
            return;
        }

        if (view.Headshot == null || string.IsNullOrEmpty(view.Headshot.Hash))
        {
            dialog.ApplyHeadshotTexture(null);
            return;
        }

        var cache = GetOrCreateHeadshotCache();
        if (cache != null && cache.TryGet(view.Headshot.Hash, out var tex, out _, out _))
        {
            dialog.ApplyHeadshotTexture(tex);
            return;
        }

        dialog.SetHeadshotStatus(Lang.Get("thebasics:headshot-status-loading"));
        var fetch = new HeadshotFetchRequest
        {
            TargetPlayerUid = view.TargetPlayerUid ?? string.Empty,
            ClientCachedHash = string.Empty
        };
        _safeNetworkChannel?.SendPacketSafely(fetch);
    }

    private static void OnDialogUploadFromUrl(string targetPlayerUid, string url)
    {
        if (string.IsNullOrWhiteSpace(url) || _config?.HeadshotUrlAllowed != true)
        {
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ShowHeadshotErrorOnDialog(Lang.Get("thebasics:headshot-error-bad-url"), targetPlayerUid);
            return;
        }

        var requestId = Interlocked.Increment(ref _headshotPendingRequestId);
        var maxDownloadKb = Math.Max(64, _config.HeadshotUrlMaxDownloadKb);
        var adminTargetUid = ResolveAdminTargetUid(targetPlayerUid);

        Task.Run(async () =>
        {
            var bytes = await TryDownloadHeadshotAsync(uri, maxDownloadKb, targetPlayerUid).ConfigureAwait(false);
            if (bytes == null || Interlocked.Read(ref _headshotPendingRequestId) != requestId)
            {
                return;
            }

            SubmitNormalizedUpload(bytes, adminTargetUid, targetPlayerUid);
        });
    }

    /// <summary>
    /// Returns the downloaded bytes on success; null on any failure (errors are surfaced to the dialog).
    /// </summary>
    private static async Task<byte[]> TryDownloadHeadshotAsync(Uri uri, int maxDownloadKb, string targetPlayerUid)
    {
        var maxDownloadBytes = maxDownloadKb * 1024L;
        try
        {
            using var response = await GetOrCreateHeadshotHttpClient().GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content?.Headers?.ContentLength is long declared && declared > maxDownloadBytes)
            {
                OnMain(() => ShowHeadshotErrorOnDialog(Lang.Get("thebasics:headshot-error-url-too-large", maxDownloadKb), targetPlayerUid));
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length > maxDownloadBytes)
            {
                OnMain(() => ShowHeadshotErrorOnDialog(Lang.Get("thebasics:headshot-error-url-too-large", maxDownloadKb), targetPlayerUid));
                return null;
            }

            return bytes;
        }
        catch (Exception ex)
        {
            _api?.Logger.Notification($"[thebasics] Headshot URL fetch failed: {ex.Message}");
            OnMain(() => ShowHeadshotErrorOnDialog(Lang.Get("thebasics:headshot-error-url-fetch"), targetPlayerUid));
            return null;
        }
    }

    private static void OnDialogClearHeadshot(string targetPlayerUid)
    {
        var adminTargetUid = ResolveAdminTargetUid(targetPlayerUid);
        _safeNetworkChannel?.SendPacketSafely(new HeadshotClearRequest
        {
            AdminTargetPlayerUid = adminTargetUid ?? string.Empty
        });
    }

    private static string ResolveAdminTargetUid(string viewTargetPlayerUid)
    {
        if (string.IsNullOrEmpty(viewTargetPlayerUid))
        {
            return null;
        }

        var ownUid = _api?.World?.Player?.PlayerUID;
        if (string.IsNullOrEmpty(ownUid))
        {
            return null;
        }

        return string.Equals(viewTargetPlayerUid, ownUid, StringComparison.Ordinal)
            ? null
            : viewTargetPlayerUid;
    }

    private static void SubmitNormalizedUpload(byte[] inputBytes, string adminTargetUid, string targetPlayerUid)
    {
        if (inputBytes == null || inputBytes.Length == 0 || _config == null)
        {
            return;
        }

        var options = new HeadshotPipeline.NormalizeOptions(
            TargetDimension: Math.Max(16, _config.HeadshotMaxDimension),
            MaxOutputBytes: Math.Max(16 * 1024, _config.HeadshotMaxKb * 1024),
            MaxDecodedDimensionEitherAxis: Math.Max(64, _config.HeadshotMaxDecodedDimension));
        var result = HeadshotPipeline.Normalize(inputBytes, options);
        if (!result.Ok)
        {
            OnMain(() => ShowHeadshotErrorOnDialog(HeadshotPipeline.GetErrorMessage(result.ErrorCode, _config.HeadshotMaxKb), targetPlayerUid));
            return;
        }

        OnMain(() =>
        {
            _safeNetworkChannel?.SendPacketSafely(new HeadshotUploadRequest
            {
                PngBytes = result.PngBytes,
                AdminTargetPlayerUid = adminTargetUid ?? string.Empty
            });
        });
    }

    private static void ShowHeadshotErrorOnDialog(string message, string targetPlayerUid = null)
    {
        if (targetPlayerUid == null || _characterSheetDialog?.CurrentTargetPlayerUid == targetPlayerUid)
        {
            _characterSheetDialog?.SetHeadshotStatus(message);
            _api?.TriggerIngameError(_api.World, "thebasics-headshot", message);
        }
    }

    private static void OnHeadshotUploadResult(HeadshotUploadResult message)
    {
        if (message == null)
        {
            return;
        }

        if (!message.Success)
        {
            ShowHeadshotErrorOnDialog(string.IsNullOrEmpty(message.Message) ? Lang.Get("thebasics:headshot-error-generic") : message.Message, message.TargetPlayerUid);
            return;
        }

        if (_characterSheetDialog?.CurrentTargetPlayerUid != message.TargetPlayerUid) return;
        _characterSheetDialog.SetHeadshotStatus(Lang.Get("thebasics:headshot-status-loading"));

        // Re-request the sheet so the view reflects the new Headshot metadata (or its absence after a clear).
        if (!string.IsNullOrEmpty(message.TargetPlayerUid))
        {
            SendTrackedCharacterSheetRefresh(new CharacterSheetOpenRequest
            {
                Mode = _characterSheetDialog?.CurrentTargetPlayerUid == message.TargetPlayerUid && _characterSheetDialog.IsAdminView
                    ? CharacterSheetOpenRequest.ModeAdmin : CharacterSheetOpenRequest.ModeView,
                TargetPlayerUid = message.TargetPlayerUid
            });
        }
    }

    private static void OnHeadshotFetchResult(HeadshotFetchResult message)
    {
        if (message == null)
        {
            return;
        }

        var dialogOpen = _characterSheetDialog?.IsOpened() == true;
        var dialogIsForTarget = dialogOpen && _characterSheetDialog.CurrentTargetPlayerUid == message.TargetPlayerUid;

        if (string.IsNullOrEmpty(message.Hash))
        {
            if (dialogIsForTarget)
            {
                _characterSheetDialog.ApplyHeadshotTexture(null);
            }
            return;
        }

        var cache = GetOrCreateHeadshotCache();

        if (message.PngBytes == null || message.PngBytes.Length == 0)
        {
            // Server confirmed our cached hash is current; reuse the cached texture.
            if (dialogIsForTarget && cache != null && cache.TryGet(message.Hash, out var tex, out _, out _))
            {
                _characterSheetDialog.ApplyHeadshotTexture(tex);
            }
            return;
        }

        if (cache == null)
        {
            return;
        }

        try
        {
            using var bitmap = new BitmapExternal(message.PngBytes, message.PngBytes.Length, _api.Logger);
            var loaded = new LoadedTexture(_api);
            _api.Render.LoadTexture(bitmap, ref loaded, linearMag: true, clampMode: 1);
            cache.Put(message.Hash, loaded, message.PngBytes, bitmap.Width, bitmap.Height);
            EntityBehaviorNameTagPatches.OnHeadshotTextureCached(message.TargetPlayerUid);
            // Hash resolved — clear the throttle so a future eviction can re-fetch promptly.
            _headshotFetchAttemptedAtMs.Remove(message.Hash);

            if (dialogIsForTarget)
            {
                _characterSheetDialog.ApplyHeadshotTexture(loaded);
            }
        }
        catch (Exception ex)
        {
            _api.Logger.Warning($"[thebasics] Failed to decode received headshot: {ex.Message}");
            if (dialogIsForTarget)
            {
                _characterSheetDialog.SetHeadshotStatus(Lang.Get("thebasics:headshot-error-decode"));
            }
        }
    }

    private static void SubscribeFileDropIfNeeded()
    {
        if (_headshotFileDropSubscribed || _api == null || _config?.EnableCharacterHeadshots != true)
        {
            return;
        }

        _headshotFileDropHandler = OnFileDropped;
        _api.Event.FileDrop += _headshotFileDropHandler;
        _headshotFileDropSubscribed = true;
    }

    private static void OnFileDropped(FileDropEvent e)
    {
        if (e == null || string.IsNullOrEmpty(e.Filename) || e.Handled)
        {
            return;
        }

        if (_characterSheetDialog == null || !_characterSheetDialog.IsOpened() || !_characterSheetDialog.CanEditHeadshot)
        {
            return;
        }

        var path = e.Filename;
        var maxKb = Math.Max(64, _config?.HeadshotUrlMaxDownloadKb ?? 4096);
        var maxBytes = maxKb * 1024L;

        try
        {
            var info = new System.IO.FileInfo(path);
            if (!info.Exists)
            {
                return;
            }

            var targetPlayerUid = _characterSheetDialog.CurrentTargetPlayerUid;
            if (info.Length > maxBytes)
            {
                ShowHeadshotErrorOnDialog(Lang.Get("thebasics:headshot-error-url-too-large", maxKb), targetPlayerUid);
                e.Handled = true;
                return;
            }

            var bytes = System.IO.File.ReadAllBytes(path);
            if (!HeadshotPipeline.IsPng(bytes) && !HeadshotPipeline.IsJpeg(bytes))
            {
                ShowHeadshotErrorOnDialog(Lang.Get("thebasics:headshot-error-format"), targetPlayerUid);
                e.Handled = true;
                return;
            }

            e.Handled = true;
            _characterSheetDialog.SetHeadshotStatus(Lang.Get("thebasics:headshot-status-uploading"));
            var adminTargetUid = ResolveAdminTargetUid(targetPlayerUid);
            // Bump the request token so any in-flight URL upload is superseded by this drop.
            var requestId = Interlocked.Increment(ref _headshotPendingRequestId);
            Task.Run(() =>
            {
                if (Interlocked.Read(ref _headshotPendingRequestId) != requestId)
                {
                    return;
                }
                SubmitNormalizedUpload(bytes, adminTargetUid, targetPlayerUid);
            });
        }
        catch (Exception ex)
        {
            _api.Logger.Warning($"[thebasics] Headshot file-drop read failed: {ex.Message}");
            ShowHeadshotErrorOnDialog(Lang.Get("thebasics:headshot-error-generic"));
        }
    }

    /// <summary>
    /// Returns the original PNG bytes for a cached headshot, or null when not cached.
    /// Used by the patched nametag renderer to composite the headshot into the texture.
    /// </summary>
    internal static byte[] TryGetCachedHeadshotPngBytes(string hash)
    {
        return _headshotCache?.TryGetPngBytes(hash);
    }

    /// <summary>
    /// Called by EntityBehaviorNameTagPatches when it sees a hash without cached bytes. Fires a
    /// fetch request, throttled per-hash so an unresolvable hash doesn't spam the server every frame.
    /// </summary>
    internal static void RequestHeadshotForHash(string targetPlayerUid, string hash)
    {
        if (_safeNetworkChannel == null || string.IsNullOrEmpty(targetPlayerUid) || string.IsNullOrEmpty(hash))
        {
            return;
        }

        var nowMs = _api?.World?.ElapsedMilliseconds ?? 0;
        if (_headshotFetchAttemptedAtMs.TryGetValue(hash, out var lastMs) && nowMs - lastMs < HeadshotFetchRetryWindowMs)
        {
            return;
        }

        _headshotFetchAttemptedAtMs[hash] = nowMs;
        _safeNetworkChannel.SendPacketSafely(new HeadshotFetchRequest
        {
            TargetPlayerUid = targetPlayerUid,
            ClientCachedHash = string.Empty
        });
    }

    internal static bool IsCustomNametagEnabled() => _config?.UseCustomNametagRenderer != false;

    // Defaults to enabled: the synced config arrives after nearby chunks, so an unknown value must
    // not blank out markers on a server that has them on.
    internal static bool AreSceneMarkersEnabled() => _config?.EnableSceneMarkers != false;

    internal static bool IsHeadshotInNametagEnabled() => _config?.EnableCharacterHeadshots == true && _config?.ShowHeadshotInNametag == true;

    // Cairo-pixel size — VS's distance scaling shrinks the on-screen size from here.
    internal static int GetNametagInlineImagePixelSize() => Math.Max(24, _config?.NametagInlineImagePixelSize ?? 100);

    internal static string GetNametagBackgroundColor() => _config?.NametagBackgroundColor ?? string.Empty;

    internal static string GetNametagBorderColor() => _config?.NametagBorderColor ?? string.Empty;

    private static void OnMain(Action action)
    {
        if (action == null || _api == null)
        {
            return;
        }

        try
        {
            _api.Event.EnqueueMainThreadTask(action, "thebasics-headshot");
        }
        catch (Exception ex)
        {
            // EnqueueMainThreadTask itself failing is unexpected; log and drop. Don't fall back to inline
            // invocation — the action expects to run on the render thread, and double-running it after a
            // partial main-thread enqueue could corrupt UI state.
            _api.Logger.Warning($"[thebasics] EnqueueMainThreadTask failed for headshot action: {ex.Message}");
        }
    }

    private static void CacheOwnCharacterSheetView(CharacterSheetViewMessage message, string playerUid)
    {
        // Auto-open requests an editable player sheet. An admin view of the same
        // player has its own draft and must never be shown while the request loads.
        if (string.IsNullOrEmpty(playerUid) || message.TargetPlayerUid != playerUid ||
            !message.Success || !message.CanEdit || message.IsAdminView)
        {
            return;
        }

        _lastOwnCharacterSheetView = message;
    }

    private static void UpdateLocalCharacterDisplayName(CharacterSheetViewMessage message)
    {
        if (_api?.World?.Player == null || message.TargetPlayerUid != _api.World.Player.PlayerUID || string.IsNullOrWhiteSpace(message.DisplayName))
        {
            return;
        }

        _characterDialogTitleOverride = message.DisplayName;
    }

    private static void RefreshCharacterDialogTitle()
    {
        if (_characterDialog?.IsOpened() != true)
        {
            return;
        }

        _suppressNextCharacterDialogSheetOpen = true;
        _characterDialog.OnGuiOpened();
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Vintagestory.API.Client.GuiComposerHelpers), "AddDialogTitleBar")]
    public static void GuiComposerHelpers_AddDialogTitleBar_Prefix(GuiComposer composer, ref string text)
    {
        if (composer?.DialogName != "playercharacter")
        {
            return;
        }

        // Whatever flowed in (vanilla's `<player> the <class>` or our override) is rendered as plain
        // text by the vanilla title bar; strip any VTML so colored-name tags from the nametag pipeline
        // don't show up as literal `<font color=...>` in the character dialog title.
        if (!string.IsNullOrWhiteSpace(_characterDialogTitleOverride))
        {
            var characterClass = _api?.World?.Player?.Entity?.WatchedAttributes?.GetString("characterClass");
            text = !string.IsNullOrWhiteSpace(characterClass) && Lang.HasTranslation("characterclass-" + characterClass)
                ? Lang.Get("characterdialog-title-nameandclass", _characterDialogTitleOverride, Lang.Get("characterclass-" + characterClass))
                : _characterDialogTitleOverride;
        }

        if (!string.IsNullOrEmpty(text) && text.IndexOf('<') >= 0)
        {
            text = VtmlUtils.StripVtmlTags(text, _api?.Logger);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(GuiDialog), nameof(GuiDialog.TryClose))]
    public static bool GuiDialog_TryClose_Prefix(GuiDialog __instance)
    {
        if (__instance is not GuiDialogCharacter || !_characterSheetOpenedFromCharacterDialog || _characterSheetDialog?.IsOpened() != true)
        {
            return true;
        }

        return _characterSheetDialog.TryCloseFromParent(() => _characterDialog?.TryClose());
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(GuiDialogCharacter), "OnGuiClosed")]
    public static void GuiDialogCharacter_OnGuiClosed_Postfix()
    {
        _pendingCharacterSheetAutoOpenRequestId = 0;
        _characterDialogSheetAutoOpenHandled = false;
        _pendingCharacterSheetOpenFromCharacterDialog = false;
        if (_characterSheetOpenedFromCharacterDialog && _characterSheetDialog?.IsOpened() == true)
        {
            _characterSheetDialog.TryClose();
        }

        _characterSheetOpenedFromCharacterDialog = false;
    }

    internal static void ShowCharacterSheetMessage(string message, ICoreClientAPI client = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        _characterSheetMessageDialog?.TryClose();
        _characterSheetMessageDialog = new CharacterSheetMessageDialog(client ?? _api, message);
        _characterSheetMessageDialog.TryOpen();
    }

    private static void OnConfigAdminOpenMessage(TheBasicsConfigAdminOpenMessage message)
    {
        _configSearchDialog?.TryClose();
        if (message?.Config != null)
        {
            ApplyReceivedConfig(message.Config);
        }

        _configAdminPrivilegeSuggestions = message?.PrivilegeSuggestions ?? new();
        UpdateConfigAdminDraft(message?.Values, message?.ReviewedKeys, message?.StatusMessage);
        OpenConfigAdminDialog();
    }

    private static void OnConfigAdminResultMessage(TheBasicsConfigAdminResultMessage message)
    {
        _configSearchDialog?.TryClose();
        if (message?.Config != null)
        {
            ApplyReceivedConfig(message.Config);
        }

        if (!string.IsNullOrWhiteSpace(message?.Message))
        {
            _api.ShowChatMessage(message.Message);
        }

        _configAdminPrivilegeSuggestions = message?.PrivilegeSuggestions ?? new();
        UpdateConfigAdminDraft(message?.Values, message?.ReviewedKeys, message?.Message);
        OpenConfigAdminDialog();
    }

    private static void OnLanguageConfigOpenMessage(TheBasicsLanguageConfigOpenMessage message)
    {
        if (!LanguageRequests.Accept(0)) return;
        if (message?.Success == false)
        {
            ShowLanguageConfigChatMessage(message.Message);
            _configSearchTarget = null;
            OnLanguageConfigClosed();
            return;
        }

        OpenLanguageConfigDialog(message?.Languages, message?.Message, true);
        if (_configSearchTarget?.Destination == ConfigSearchDestination.Language)
        {
            _languageConfigDialog.JumpTo(_configSearchTarget.EntryId, _configSearchTarget.Key);
            _configSearchTarget = null;
        }
    }

    private static void OnLanguageConfigResultMessage(TheBasicsLanguageConfigResultMessage message)
    {
        if (!LanguageRequests.Accept(message?.RequestId ?? 0)) return;
        if (_languageConfigDialog == null)
        {
            ShowLanguageConfigChatMessage(message?.Message);
            if (message?.Success == false && _returnToConfigAdminAfterLanguageDialog)
            {
                _configSearchTarget = null;
                OnLanguageConfigClosed();
            }
            return;
        }

        OpenLanguageConfigDialog(message?.Languages, message?.Message, message?.Success == true);
    }

    private static void OnCharacterSheetFieldConfigOpenMessage(TheBasicsCharacterSheetFieldConfigOpenMessage message)
    {
        if (message?.Success == false)
        {
            ShowConfigAdminChatMessage(message.Message);
            _configSearchTarget = null;
            OnCharacterSheetFieldConfigClosed();
            return;
        }

        OpenCharacterSheetFieldConfigDialog(message?.Fields, message?.Message, true);
        if (_configSearchTarget?.Destination == ConfigSearchDestination.CharacterField)
        {
            _characterSheetFieldConfigDialog.JumpTo(_configSearchTarget.EntryId, _configSearchTarget.Key);
            _configSearchTarget = null;
        }
    }

    private static void OnCharacterSheetFieldConfigResultMessage(TheBasicsCharacterSheetFieldConfigResultMessage message)
    {
        if (_characterSheetFieldConfigDialog == null)
        {
            ShowConfigAdminChatMessage(message?.Message);
            if (message?.Success == false && _returnToConfigAdminAfterCharacterSheetFieldDialog)
            {
                _configSearchTarget = null;
                OnCharacterSheetFieldConfigClosed();
            }
            return;
        }

        OpenCharacterSheetFieldConfigDialog(message?.Fields, message?.Message, message?.Success == true);
    }

    private static void OnNotesViewMessage(TheBasicsNotesViewMessage message)
    {
        if (!NotesRequests.Accept(message?.RequestId ?? 0)) return;
        if (message?.Success == false && _playerNotesDialog == null)
        {
            ShowConfigAdminChatMessage(message.Message);
            return;
        }

        OpenPlayerNotesDialog(message);
    }

    private static void OnChatHistoryResultMessage(TheBasicsChatHistoryResultMessage message)
    {
        if (message?.Success == false && _chatHistoryDialog == null)
        {
            ShowConfigAdminChatMessage(message.Message);
            return;
        }

        OpenChatHistoryDialog(message);
    }

    private static void OnDiceRollSoundMessage(DiceRollSoundMessage message)
    {
        try { DiceRollSounds.Play(_api, message); }
        catch (Exception) { _api?.Logger?.Warning("Dice roll sound playback failed."); }
    }

    private static void ShowLanguageConfigChatMessage(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            _api?.ShowChatMessage(message);
        }
    }

    private static void ShowConfigAdminChatMessage(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            _api?.ShowChatMessage(message);
        }
    }

    private static void OpenLanguageConfigDialog(IEnumerable<LanguageConfigEntryMessage> languages, string message, bool success)
    {
        if (_api == null)
        {
            return;
        }

        var entries = (languages ?? Array.Empty<LanguageConfigEntryMessage>()).ToList();
        if (_languageConfigDialog == null)
        {
            _languageConfigDialog = new LanguageConfigDialog(_api, entries, message, success, SendLanguageConfigSaveRequest, SendLanguageConfigReload, OnLanguageConfigClosed);
        }
        else
        {
            _languageConfigDialog.SetView(entries, message, success);
        }

        if (!_languageConfigDialog.IsOpened())
        {
            _languageConfigDialog.TryOpen();
        }
    }

    private static void OnLanguageConfigClosed()
    {
        LanguageRequests.Reset();
        _languageConfigDialog = null;
        if (!_returnToConfigAdminAfterLanguageDialog)
        {
            return;
        }

        _returnToConfigAdminAfterLanguageDialog = false;
        OpenConfigAdminDialog();
    }

    private static void OpenCharacterSheetFieldConfigDialog(IEnumerable<CharacterSheetFieldConfigEntryMessage> fields, string message, bool success)
    {
        if (_api == null)
        {
            return;
        }

        var entries = (fields ?? Array.Empty<CharacterSheetFieldConfigEntryMessage>()).ToList();
        if (!success)
        {
            ShowConfigAdminChatMessage(message);
        }

        if (_characterSheetFieldConfigDialog == null)
        {
            _characterSheetFieldConfigDialog = new CharacterSheetFieldConfigDialog(_api, entries, SendCharacterSheetFieldConfigSaveRequest, SendCharacterSheetFieldConfigReload, OnCharacterSheetFieldConfigClosed);
        }
        else
        {
            _characterSheetFieldConfigDialog.SetView(entries, success);
        }

        if (!_characterSheetFieldConfigDialog.IsOpened())
        {
            _characterSheetFieldConfigDialog.TryOpen();
        }
    }

    private static void OnCharacterSheetFieldConfigClosed()
    {
        _characterSheetFieldConfigDialog = null;
        if (!_returnToConfigAdminAfterCharacterSheetFieldDialog)
        {
            return;
        }

        _returnToConfigAdminAfterCharacterSheetFieldDialog = false;
        OpenConfigAdminDialog();
    }

    private static void OpenPlayerNotesDialog(TheBasicsNotesViewMessage message)
    {
        if (_api == null || message == null)
        {
            return;
        }

        if (_playerNotesDialog == null)
        {
            _playerNotesDialog = new PlayerNotesDialog(_api, message, SendNotesSaveRequest, SendNotesReloadRequest, OnPlayerNotesClosed);
        }
        else
        {
            _playerNotesDialog.SetView(message);
        }

        if (!_playerNotesDialog.IsOpened())
        {
            _playerNotesDialog.TryOpen();
        }
    }

    private static void OnPlayerNotesClosed()
    {
        NotesRequests.Reset();
        _playerNotesDialog = null;
    }

    private static void OpenChatHistoryDialog(TheBasicsChatHistoryResultMessage message)
    {
        if (_api == null || message == null)
        {
            return;
        }

        if (_chatHistoryDialog == null)
        {
            _chatHistoryDialog = new ChatHistoryDialog(_api, message, SendChatHistoryQueryRequest, SendChatHistoryExportRequest, OnChatHistoryClosed);
        }
        else
        {
            _chatHistoryDialog.SetView(message);
        }

        if (!_chatHistoryDialog.IsOpened())
        {
            _chatHistoryDialog.TryOpen();
        }
    }

    private static void OnChatHistoryClosed()
    {
        _chatHistoryDialog = null;
    }

    private static void UpdateConfigAdminDraft(IEnumerable<ConfigAdminSettingValue> values, IEnumerable<string> reviewedKeys, string statusMessage)
    {
        _configAdminDraft = ConfigAdminSettingRegistry.Settings.ToDictionary(
            setting => setting.Key,
            setting => _config == null ? string.Empty : setting.GetValue(_config),
            StringComparer.OrdinalIgnoreCase);

        if (values != null)
        {
            foreach (var value in values.Where(value => !string.IsNullOrWhiteSpace(value?.Key)))
            {
                _configAdminDraft[value.Key] = value.Value ?? string.Empty;
            }
        }

        _configAdminReviewedKeys = new HashSet<string>(reviewedKeys ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        _configAdminStatusMessage = statusMessage;
        _configAdminLoadedDraft = new Dictionary<string, string>(_configAdminDraft, StringComparer.OrdinalIgnoreCase);
    }

    private static void OpenConfigAdminDialog()
    {
        if (_api == null)
        {
            return;
        }

        _configAdminOpenQueued = false;
        _configAdminReplacing = true;
        try { _configAdminDialog?.TryCloseWithoutPrompt(); }
        finally { _configAdminReplacing = false; }
        _configAdminDialog = new ConfirmingConfigAdminDialog(
            BuildConfigAdminDialogSettings(),
            _api,
            focusFirstElement: false,
            HasConfigAdminUnsavedChanges,
            ConfirmConfigAdminDiscard,
            OnConfigAdminDialogClosed,
            _configAdminPrivilegeSuggestions);
        _configAdminDialog.TryOpen(withFocus: false);
        if (_configSearchTarget?.Destination == ConfigSearchDestination.Setting)
        {
            _configAdminDialog.JumpTo(_configSearchTarget.Key);
        }
    }

    private static void QueueConfigAdminDialogOpen()
    {
        if (_api == null || _configAdminOpenQueued)
        {
            return;
        }

        _configAdminOpenQueued = true;
        var dialogToReplace = _configAdminDialog;
        _api.Event.RegisterCallback(_ =>
        {
            _configAdminOpenQueued = false;
            if (_api == null || dialogToReplace == null || _configAdminDialog != dialogToReplace || !dialogToReplace.IsOpened())
            {
                return;
            }

            OpenConfigAdminDialog();
        }, 1, true);
    }

    private static void OnConfigAdminDialogClosed()
    {
        if (!_configAdminReplacing && !_returnToConfigAdminAfterLanguageDialog && !_returnToConfigAdminAfterCharacterSheetFieldDialog)
        {
            _configSearchDialog?.TryClose();
            _configSearchQuery = string.Empty;
            _configSearchTarget = null;
        }
        _configAdminDialog = null;
        var unsavedCloseConfirm = _configAdminUnsavedCloseConfirm;
        _configAdminUnsavedCloseConfirm = null;
        unsavedCloseConfirm?.TryClose();
    }

    private static bool HasConfigAdminUnsavedChanges()
    {
        foreach (var key in ConfigAdminSettingRegistry.Settings.Select(setting => setting.Key))
        {
            _configAdminDraft.TryGetValue(key, out var draftValue);
            _configAdminLoadedDraft.TryGetValue(key, out var loadedValue);
            if (!string.Equals(draftValue ?? string.Empty, loadedValue ?? string.Empty, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void ConfirmConfigAdminDiscard(Action onDiscard)
    {
        if (_api == null || _configAdminUnsavedCloseConfirm?.IsOpened() == true)
        {
            return;
        }

        _configAdminUnsavedCloseConfirm = new GuiDialogConfirm(_api, Lang.Get("thebasics:config-admin-close-unsaved-confirm"), ok =>
        {
            _configAdminUnsavedCloseConfirm = null;
            if (ok)
            {
                onDiscard?.Invoke();
            }
        });
        _configAdminUnsavedCloseConfirm.TryOpen();
    }

    private static JsonDialogSettings BuildConfigAdminDialogSettings()
    {
        var rows = new List<DialogRow>
        {
            new(new DialogElement
            {
                Code = "title",
                Type = EnumDialogElementType.Text,
                Text = Lang.Get("thebasics:config-admin-title"),
                Width = 720,
                Height = 32,
                FontSize = 18
            })
        };

        AddConfigAdminGroupSelectorRow(rows);
        AddConfigAdminLanguageShortcutRow(rows);
        AddConfigAdminSettingRows(rows);
        AddConfigAdminActionRows(rows);
        AddConfigAdminStatusRow(rows, CalculateConfigAdminStatusMaximumHeight(rows, _api?.Render.FrameHeight ?? 0, RuntimeEnv.GUIScale));

        return new JsonDialogSettings
        {
            Code = "thebasics-config-admin",
            Alignment = EnumDialogArea.CenterMiddle,
            Rows = rows.ToArray(),
            SizeMultiplier = 0.9,
            Padding = 16,
            DisableWorldInteract = true,
            OnGet = GetConfigAdminValue,
            OnSet = SetConfigAdminValue
        };
    }

    private static void AddConfigAdminStatusRow(List<DialogRow> rows, int maximumHeight)
    {
        if (!string.IsNullOrWhiteSpace(_configAdminStatusMessage))
        {
            var layout = CalculateConfigAdminStatusLayout(_configAdminStatusMessage, MeasureConfigAdminStatusTextHeight, RuntimeEnv.GUIScale, maximumHeight);
            rows.Insert(1, new DialogRow(new DialogElement
            {
                Code = "status",
                Type = EnumDialogElementType.Text,
                Text = layout.Text,
                Width = 720,
                Height = layout.Height,
                FontSize = 13
            }));
        }
    }

    internal static int CalculateConfigAdminStatusMaximumHeight(IEnumerable<DialogRow> otherRows, double frameHeight, double guiScale)
    {
        const int minimumHeight = 42;
        const int maximumHeight = 180;
        const double dialogSizeMultiplier = 0.9;
        const int dialogVerticalChrome = 72;

        var effectiveGuiScale = Math.Max(guiScale, double.Epsilon);
        var availableContentHeight = (frameHeight / (dialogSizeMultiplier * effectiveGuiScale)) - dialogVerticalChrome;
        var otherRowsHeight = otherRows.Sum(row => row.TopPadding + row.Elements.Max(element => element.Height) + row.BottomPadding);
        return Math.Clamp((int)Math.Floor(availableContentHeight - otherRowsHeight), minimumHeight, maximumHeight);
    }

    internal static (string Text, int Height) CalculateConfigAdminStatusLayout(
        string message,
        System.Func<string, double, EnumLinebreakBehavior, double> measureTextHeight,
        double guiScale,
        int maximumHeight)
    {
        const int minimumHeight = 42;
        const double dialogSizeMultiplier = 0.9;
        const double textWidth = 720;
        const int verticalPadding = 6;
        const string truncatedSuffix = "\n(Full details are in chat.)";

        var effectiveGuiScale = Math.Max(guiScale, double.Epsilon);
        var effectiveMaximumHeight = Math.Max(minimumHeight, maximumHeight);
        var scaledTextWidth = textWidth * dialogSizeMultiplier * effectiveGuiScale;
        var fullText = message ?? string.Empty;
        var height = CalculateHeight(fullText);
        if (height <= effectiveMaximumHeight)
        {
            return (fullText, height);
        }

        var low = 0;
        var high = fullText.Length;
        while (low < high)
        {
            var candidateLength = low + ((high - low + 1) / 2);
            var candidate = BuildTruncatedText(fullText, candidateLength, truncatedSuffix);
            if (CalculateHeight(candidate) <= effectiveMaximumHeight)
            {
                low = candidateLength;
            }
            else
            {
                high = candidateLength - 1;
            }
        }

        var truncatedText = BuildTruncatedText(fullText, low, truncatedSuffix);
        return (truncatedText, Math.Min(effectiveMaximumHeight, CalculateHeight(truncatedText)));

        int CalculateHeight(string text)
        {
            var measuredTextHeight = measureTextHeight(text, scaledTextWidth, EnumLinebreakBehavior.AfterWord);
            var unscaledTextHeight = measuredTextHeight / (dialogSizeMultiplier * effectiveGuiScale);
            return Math.Max(minimumHeight, (int)Math.Ceiling(unscaledTextHeight + verticalPadding));
        }
    }

    private static string BuildTruncatedText(string message, int prefixLength, string suffix)
    {
        if (prefixLength > 0 && prefixLength < message.Length && char.IsHighSurrogate(message[prefixLength - 1]))
        {
            prefixLength--;
        }

        var prefix = message[..prefixLength].TrimEnd();
        return prefix.Length == 0 ? suffix.TrimStart() : prefix + suffix;
    }

    private static double MeasureConfigAdminStatusTextHeight(string message, double scaledTextWidth, EnumLinebreakBehavior linebreakBehavior)
    {
        var font = CairoFont.WhiteMediumText().WithFontSize(13);
        return new TextDrawUtil().GetMultilineTextHeight(font, Lang.Get(message), scaledTextWidth, linebreakBehavior);
    }

    private static void AddConfigAdminGroupSelectorRow(List<DialogRow> rows)
    {
        var groups = GetConfigAdminGroups();
        _configAdminSelectedGroup = NormalizeConfigAdminGroup(_configAdminSelectedGroup, groups);
        rows.Add(new DialogRow(new DialogElement
        {
            Code = "group-select",
            Label = "thebasics:config-admin-group",
            Tooltip = "thebasics:config-admin-group-tooltip",
            Type = EnumDialogElementType.Select,
            Mode = EnumDialogElementMode.DropDown,
            Values = groups.ToArray(),
            Names = groups.ToArray(),
            Width = 720,
            Height = 28
        })
        {
            TopPadding = 8,
            BottomPadding = 6
        });
    }

    private static void AddConfigAdminLanguageShortcutRow(List<DialogRow> rows)
    {
        rows.Add(new DialogRow(
            CreateButton("search", Lang.Get("thebasics:config-search-title"), Lang.Get("thebasics:config-search-help")),
            CreateButton("languages", Lang.Get("thebasics:config-admin-languages"), Lang.Get("thebasics:config-admin-languages-tooltip")),
            CreateButton("charsheetfields", Lang.Get("thebasics:config-admin-charsheet-fields"), Lang.Get("thebasics:config-admin-charsheet-fields-tooltip")),
            CreateButton("guide", Lang.Get("thebasics:guide-button"), Lang.Get("thebasics:config-admin-guide-tooltip")))
        {
            TopPadding = 4,
            BottomPadding = 8
        });
    }

    private static void AddConfigAdminSettingRows(List<DialogRow> rows)
    {
        foreach (var group in ConfigAdminSettingRegistry.Settings.Where(setting => string.Equals(setting.Group, _configAdminSelectedGroup, StringComparison.OrdinalIgnoreCase)).GroupBy(setting => setting.Group))
        {
            rows.Add(new DialogRow(new DialogElement
            {
                Code = "group-" + group.Key,
                Type = EnumDialogElementType.Text,
                Text = group.Key,
                Width = 720,
                Height = 26,
                FontSize = 15
            })
            {
                TopPadding = 8,
                BottomPadding = 2
            });

            foreach (var setting in group.OrderBy(setting => _configAdminReviewedKeys.Contains(setting.Key) ? 1 : 0).ThenBy(setting => setting.Label))
            {
                rows.Add(new DialogRow(CreateConfigAdminElement(setting))
                {
                    BottomPadding = 4
                });
            }
        }
    }

    private static void AddConfigAdminActionRows(List<DialogRow> rows)
    {
        var close = CreateButton("close", Lang.Get("thebasics:config-admin-close"), Lang.Get("thebasics:config-admin-close-tooltip"));
        close.PaddingLeft = 60;
        rows.Add(new DialogRow(
            CreateButton("mark-reviewed", Lang.Get("thebasics:config-admin-mark-reviewed"), Lang.Get("thebasics:config-admin-mark-reviewed-tooltip")),
            CreateButton("reload", Lang.Get("thebasics:config-admin-reload"), Lang.Get("thebasics:config-admin-reload-tooltip")),
            close,
            CreateButton("save", Lang.Get("thebasics:config-admin-save"), Lang.Get("thebasics:config-admin-save-tooltip")))
        {
            TopPadding = 12
        });
    }

    private static List<string> GetConfigAdminGroups()
    {
        return ConfigAdminSettingRegistry.Settings
            .Select(setting => setting.Group)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string NormalizeConfigAdminGroup(string group, IReadOnlyList<string> groups)
    {
        if (groups.Count == 0)
        {
            return string.Empty;
        }

        return groups.FirstOrDefault(candidate => string.Equals(candidate, group, StringComparison.OrdinalIgnoreCase)) ?? groups[0];
    }

    private static DialogElement CreateConfigAdminElement(ConfigAdminSettingDefinition setting)
    {
        var label = _configAdminReviewedKeys.Contains(setting.Key) ? setting.Label : Lang.Get("thebasics:config-admin-new-prefix", setting.Label);
        if (_configSearchTarget?.Destination == ConfigSearchDestination.Setting && _configSearchTarget.Key == setting.Key)
            label = "> " + label;
        var tooltip = setting.ReloadBehavior == ConfigAdminReloadBehavior.Live
            ? Lang.Get("thebasics:config-admin-live-tooltip", setting.Description)
            : Lang.Get("thebasics:config-admin-restart-tooltip", setting.Description);

        var element = new DialogElement
        {
            Code = setting.Key,
            Label = label,
            Tooltip = tooltip,
            Width = 720,
            Height = 28
        };

        switch (setting.Kind)
        {
            case ConfigAdminSettingKind.Boolean:
                element.Type = EnumDialogElementType.Switch;
                break;
            case ConfigAdminSettingKind.Integer:
            case ConfigAdminSettingKind.Decimal:
                element.Type = EnumDialogElementType.NumberInput;
                break;
            case ConfigAdminSettingKind.Select:
                element.Type = EnumDialogElementType.Select;
                element.Mode = EnumDialogElementMode.DropDown;
                element.Values = setting.Options.ToArray();
                element.Names = setting.OptionNames.ToArray();
                break;
            default:
                element.Type = EnumDialogElementType.Input;
                break;
        }

        return element;
    }

    private static DialogElement CreateButton(string code, string text, string tooltip)
    {
        return new DialogElement
        {
            Code = code,
            Type = EnumDialogElementType.Button,
            Text = text,
            Tooltip = tooltip,
            Width = 150,
            Height = 34,
            FontSize = 13
        };
    }

    private static string GetConfigAdminValue(string code)
    {
        if (code == "group-select")
        {
            return _configAdminSelectedGroup ?? string.Empty;
        }

        return _configAdminDraft.TryGetValue(code, out var value) ? value : string.Empty;
    }

    private static void SetConfigAdminValue(string code, string value)
    {
        switch (code)
        {
            case "search":
                OpenConfigSearch();
                break;
            case "save":
                SendConfigAdminSave();
                break;
            case "languages":
                OpenLanguageConfigFromConfigAdmin();
                break;
            case "charsheetfields":
                OpenCharacterSheetFieldConfigFromConfigAdmin();
                break;
            case "guide":
                HandbookGuide.Open(_api, HandbookGuide.OverviewPage);
                break;
            case "mark-reviewed":
                SendConfigAdminMarkReviewed();
                break;
            case "reload":
                if (HasConfigAdminUnsavedChanges())
                {
                    ConfirmConfigAdminDiscard(SendConfigAdminReload);
                }
                else
                {
                    SendConfigAdminReload();
                }
                break;
            case "close":
                _configAdminDialog?.TryClose();
                break;
            case "group-select":
                _configSearchTarget = null;
                _configAdminSelectedGroup = NormalizeConfigAdminGroup(value, GetConfigAdminGroups());
                QueueConfigAdminDialogOpen();
                break;
            default:
                if (ConfigAdminSettingRegistry.TryGet(code, out _))
                {
                    _configAdminDraft[code] = value ?? string.Empty;
                }
                break;
        }
    }

    private static void OpenLanguageConfigFromConfigAdmin()
    {
        _returnToConfigAdminAfterLanguageDialog = true;
        _configAdminDialog?.TryCloseWithoutPrompt();
        SendLanguageConfigOpenRequest();
    }

    private static void OpenCharacterSheetFieldConfigFromConfigAdmin()
    {
        _returnToConfigAdminAfterCharacterSheetFieldDialog = true;
        _configAdminDialog?.TryCloseWithoutPrompt();
        SendCharacterSheetFieldConfigOpenRequest();
    }

    private static void SendConfigAdminSave()
    {
        _safeNetworkChannel?.SendPacketSafely(new TheBasicsConfigAdminSaveMessage
        {
            Values = _configAdminDraft
                .Select(kvp => new ConfigAdminSettingValue { Key = kvp.Key, Value = kvp.Value })
                .ToList()
        });
    }

    private static void SendConfigAdminMarkReviewed()
    {
        _safeNetworkChannel?.SendPacketSafely(new TheBasicsConfigAdminSaveMessage
        {
            MarkReviewedKeys = ConfigAdminSettingRegistry.Settings.Select(setting => setting.Key).ToList()
        });
    }

    private static void SendConfigAdminReload()
    {
        _safeNetworkChannel?.SendPacketSafely(new TheBasicsConfigAdminSaveMessage
        {
            ReloadFromDisk = true
        });
    }

    private static void SendLanguageConfigOpenRequest()
    {
        _safeNetworkChannel?.SendPacketSafely(new TheBasicsLanguageConfigOpenRequest());
    }

    private static void SendLanguageConfigSaveRequest(List<LanguageConfigEntryMessage> languages)
    {
        var dialog = _languageConfigDialog;
        var requestId = BeginDialogRequest(LanguageRequests, () => dialog?.OnRequestFailed(), () => dialog?.OnRequestTimedOut());
        SendDialogRequest(new TheBasicsLanguageConfigSaveMessage
        {
            RequestId = requestId,
            Languages = languages ?? new List<LanguageConfigEntryMessage>()
        }, () => LanguageRequests.Fail(requestId));
    }

    private static void SendLanguageConfigReload()
    {
        var dialog = _languageConfigDialog;
        var requestId = BeginDialogRequest(LanguageRequests, () => dialog?.OnRequestFailed(), () => dialog?.OnRequestTimedOut());
        SendDialogRequest(new TheBasicsLanguageConfigSaveMessage
        {
            RequestId = requestId,
            ReloadFromDisk = true
        }, () => LanguageRequests.Fail(requestId));
    }

    private static void SendCharacterSheetFieldConfigOpenRequest()
    {
        _safeNetworkChannel?.SendPacketSafely(new TheBasicsCharacterSheetFieldConfigOpenRequest());
    }

    private static void SendCharacterSheetFieldConfigSaveRequest(List<CharacterSheetFieldConfigEntryMessage> fields)
    {
        _safeNetworkChannel?.SendPacketSafely(new TheBasicsCharacterSheetFieldConfigSaveMessage
        {
            Fields = fields ?? new List<CharacterSheetFieldConfigEntryMessage>()
        });
    }

    private static void SendCharacterSheetFieldConfigReload()
    {
        _safeNetworkChannel?.SendPacketSafely(new TheBasicsCharacterSheetFieldConfigSaveMessage
        {
            ReloadFromDisk = true
        });
    }

    private static void SendNotesSaveRequest(TheBasicsNotesSaveMessage message)
    {
        var dialog = _playerNotesDialog;
        message ??= new TheBasicsNotesSaveMessage();
        message.RequestId = BeginDialogRequest(NotesRequests, () => dialog?.OnRequestFailed(), () => dialog?.OnRequestTimedOut());
        SendDialogRequest(message, () => NotesRequests.Fail(message.RequestId));
    }

    private static void SendNotesReloadRequest(TheBasicsNotesSaveMessage message)
    {
        message ??= new TheBasicsNotesSaveMessage();
        message.Reload = true;
        SendNotesSaveRequest(message);
    }

    private static void SendChatHistoryQueryRequest(TheBasicsChatHistoryQueryRequest message)
    {
        message ??= new TheBasicsChatHistoryQueryRequest();
        message.Export = false;
        _safeNetworkChannel?.SendPacketSafely(message);
    }

    private static void SendChatHistoryExportRequest(TheBasicsChatHistoryQueryRequest message)
    {
        message ??= new TheBasicsChatHistoryQueryRequest();
        message.Export = true;
        _safeNetworkChannel?.SendPacketSafely(message);
    }

    private static void OnChatTypingStateMessage(ChatTypingStateMessage message)
    {
        if (message == null || message.EntityId == 0)
        {
            return;
        }

        var state = message.State;
        if (state == ChatTypingIndicatorState.None)
        {
            // Backwards compatibility: older clients/servers only set IsTyping.
            state = message.IsTyping ? ChatTypingIndicatorState.Typing : ChatTypingIndicatorState.None;
        }

        if (state == ChatTypingIndicatorState.None)
        {
            _typingStatesByEntityId.Remove(message.EntityId);
        }
        else
        {
            _typingStatesByEntityId[message.EntityId] = state;
        }
    }

    private static void OnPlacedEnvironmentMessage(PlacedEnvironmentMessage message)
    {
        if (message == null || string.IsNullOrWhiteSpace(message.BubbleText))
        {
            return;
        }

        var worldPos = new Vintagestory.API.MathTools.Vec3d(message.X, message.Y, message.Z);
        _placedBubbleRenderer?.AddBubble(worldPos, message.BubbleText);
    }

    internal static ChatTypingIndicatorState GetEntityTypingIndicatorState(long entityId)
    {
        return _typingStatesByEntityId.TryGetValue(entityId, out var state) ? state : ChatTypingIndicatorState.None;
    }

    internal static bool IsEntityTyping(long entityId)
    {
        return GetEntityTypingIndicatorState(entityId) == ChatTypingIndicatorState.Typing;
    }

    internal static bool IsTypingIndicatorEnabled()
    {
        return _config?.EnableTypingIndicator == true;
    }

    internal static int GetTypingIndicatorRange()
    {
        return GetEffectiveTypingIndicatorRange(_config);
    }

    internal static int GetEffectiveTypingIndicatorRange(ModConfig config)
    {
        if (config == null)
        {
            return 0;
        }

        return Math.Max(0, config.TypingIndicatorMaxRange);
    }

    internal static bool DoNametagsRequireLineOfSight()
    {
        return _config?.NametagRequiresLineOfSight == true;
    }

    internal static bool IsSpeechBubbleVtmlEnabled()
    {
        return _config != null &&
               !_config.DisableRPChat &&
               OverheadChatBubbleModes.Normalize(_config.OverheadChatBubbleMode, _config.DisableRpOverheadBubbles) == OverheadChatBubbleModes.RpText;
    }

    internal static int GetSpeechBubbleMinimumDisplayMilliseconds()
    {
        return Math.Max(0, _config?.SpeechBubbleMinimumDisplayMilliseconds ?? 3500);
    }

    internal static Models.TypingIndicatorDisplayMode GetTypingIndicatorDisplayMode()
    {
        return _config?.TypingIndicatorDisplayMode ?? Models.TypingIndicatorDisplayMode.Icon;
    }

    internal static string GetTypingIndicatorText()
    {
        var overrideText = _config?.TypingIndicatorTextOverride;
        if (!string.IsNullOrWhiteSpace(overrideText))
        {
            return overrideText;
        }

        return Lang.Get("thebasics:typingindicator-typing-text");
    }

    private static void OnServerConfigMessage(TheBasicsConfigMessage configMessage)
    {
        try
        {
            if (configMessage.Config == null)
            {
                _api.Logger.Error("[THEBASICS] Received null config from server!");
                return;
            }

            _proximityGroupId = configMessage.ProximityGroupId;
            _lastSelectedGroupId = configMessage.LastSelectedGroupId;
            ApplyReceivedConfig(configMessage.Config);
            _characterSheetAutoOpenChoice = configMessage.CharacterSheetAutoOpenChoice;
            _api.ModLoader.GetModSystem<SceneDescriptionSystem>()?.SetRuntimeEnabled(
                configMessage.SceneMarkersRuntimeEnabled ?? configMessage.Config.EnableSceneMarkers);

            DebugLog($"[THEBASICS] Received server config: PreventProximityChannelSwitching={_config.PreventProximityChannelSwitching}, ProximityId={_proximityGroupId}, LastSelectedGroupId={_lastSelectedGroupId}");
            DebugLog($"[THEBASICS] Full config received from server with settings: ProximityChatName={_config.ProximityChatName}, UseGeneralChannelAsProximityChat={_config.UseGeneralChannelAsProximityChat}, PreserveDefaultChatChoice={_config.PreserveDefaultChatChoice}, ProximityChatAsDefault={_config.ProximityChatAsDefault}");
            NameTagRenderRangePatches.ClearCache();

            // Process any actions that were waiting for config
            if (_pendingConfigActions.Count > 0)
            {
                ProcessConfigActionQueue();
            }

            ApplyClientNametagSettingsToLoadedPlayers();
        }
        catch (System.Exception e)
        {
            _api.Logger.Error($"[THEBASICS] Error processing server config message: {e}");
        }
    }

    private static void ApplyReceivedConfig(ModConfig config)
    {
        _config = config;
        VisibilityUtils.ConfigureSightBlockOverrides(_api?.World, config);
        _safeNetworkChannel?.SetEnableDebugLogging(config.DebugMode);
        RefreshChatTabPosition();
    }

    private static void OpenConfigSearch()
    {
        _configSearchDialog?.TryClose();
        _configSearchDialog?.Dispose();
        _configSearchDialog = new ConfigSearchDialog(_api,
            ConfigAdminSearch.Build(_config, _configAdminDraft, _configAdminLoadedDraft), _configSearchQuery,
            query => _configSearchQuery = query, result =>
            {
                _configSearchTarget = result;
                if (result.Destination == ConfigSearchDestination.Language) OpenLanguageConfigFromConfigAdmin();
                else if (result.Destination == ConfigSearchDestination.CharacterField) OpenCharacterSheetFieldConfigFromConfigAdmin();
                else
                {
                    _configAdminSelectedGroup = result.Group;
                    QueueConfigAdminDialogOpen();
                }
            });
        _configSearchDialog.TryOpen();
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(HudDialogChat), "ComposeChatGuis")]
    public static void OnChatTabsComposed(HudDialogChat __instance, GuiTab[] ___tabs)
    {
        _chatTabDialog = __instance;
        _chatTabGameOrder = ___tabs.ToArray();
        RefreshChatTabPosition();
    }

    private static void RefreshChatTabPosition()
    {
        if (_config == null || _chatTabDialog == null || _chatTabGameOrder == null ||
            _api?.World is not ClientMain game) return;

        try
        {
            var widget = _chatTabDialog.Composers["chat"].GetHorizontalTabs("tabs");
            var alarms = widget.tabs.Select((tab, index) => (tab.DataInt, Alarm: widget.TabHasAlarm[index]))
                .ToDictionary(entry => entry.DataInt, entry => entry.Alarm);
            if (!ChatTabLayout.Arrange(widget.tabs, _chatTabGameOrder, _config, _proximityGroupId)) return;

            for (var index = 0; index < widget.tabs.Length; index++)
            {
                widget.TabHasAlarm[index] = alarms[widget.tabs[index].DataInt];
            }

            // ponytail: recompose once per group rebuild; use a pre-compose hook if this becomes measurable.
            _chatTabDialog.Composers["chat"].ReCompose();
            // ReCompose refreshes ordinary tabs, but vanilla builds unread textures separately.
            AccessTools.Method(typeof(GuiElementHorizontalTabs), "ComposeOverlays").Invoke(widget, [true]);
            var selectedIndex = Array.FindIndex(widget.tabs, tab => tab.DataInt == game.currentGroupid);
            if (selectedIndex >= 0) widget.SetValue(selectedIndex, callhandler: false);
        }
        catch (Exception exception)
        {
            _api.Logger.Warning("[THEBASICS] Could not apply proximity tab position: {0}", exception.Message);
        }
    }

    private static void ApplyClientNametagSettingsToLoadedPlayers()
    {
        if (_api?.World?.LoadedEntities == null || _config == null)
        {
            return;
        }

        foreach (var entity in _api.World.LoadedEntities.Values)
        {
            ApplyClientNametagSettings(entity);
        }
    }

    private static void ApplyClientNametagSettings(Entity entity)
    {
        if (_config == null || entity is not EntityPlayer)
        {
            return;
        }

        NameTagRenderRangePatches.ApplyConfiguredNametagSettings(
            entity,
            _config.HideNametagUnlessTargeting,
            _config.NametagRenderRange);
        EntityBehaviorNameTagPatches.RebuildTexture(entity);
    }

    private static void ScheduleRpttsInitialization()
    {
        if (_api == null || _usingRptts || _rpttsInitAttempts >= RpttsInitMaxAttempts || _rpttsInitScheduled)
        {
            return;
        }

        _rpttsInitScheduled = true;
        _api.Event.RegisterCallback(_ =>
        {
            _rpttsInitScheduled = false;
            _rpttsInitAttempts++;
            var initialized = TryInitializeRpttsIntegration();
            if (!initialized && _rpttsInitAttempts < RpttsInitMaxAttempts)
            {
                ScheduleRpttsInitialization();
            }
        }, 1000);
    }

    private static bool TryInitializeRpttsIntegration()
    {
        if (_api == null)
        {
            return false;
        }

        if (_usingRptts)
        {
            return true;
        }

        try
        {
            if (!_api.ModLoader.IsModSystemEnabled("RPTTS.RPTTSAPI"))
            {
                return false;
            }

            var detectedApi = _api.ModLoader.GetModSystem("RPTTS.RPTTSAPI");
            if (detectedApi == null)
            {
                _api.Logger.Warning("[THEBASICS] RPTTS reported enabled but API instance unavailable after delayed initialization.");
                return false;
            }

            _rpttsApi = detectedApi;
            _rpttsChatSystem = _api.ModLoader.GetModSystem("RPTTS.TTSChatSystem");
            _usingRptts = true;
            ApplyRpttsExplicitMode();
            return true;
        }
        catch (System.Exception ex)
        {
            _api.Logger.Warning($"[THEBASICS] Failed to initialize RPTTS integration: {ex}");
            return false;
        }
    }

    private static void ApplyRpttsExplicitMode()
    {
        if (_rpttsExplicitModeApplied || _rpttsChatSystem == null)
        {
            return;
        }

        try
        {
            _rpttsChatSystem.OverwriteChatSubscription(false);
            _rpttsExplicitModeApplied = true;
        }
        catch (System.Exception ex)
        {
            _api?.Logger.Warning($"[THEBASICS] Failed to disable RPTTS chat subscription: {ex}");
        }
    }

    private static void OnProximitySpeechMessage(ProximitySpeechMessage speechMessage)
    {
        if (!_usingRptts || _rpttsApi == null || speechMessage == null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(speechMessage.Text))
        {
            return;
        }

        try
        {
            _rpttsApi?.APIChatMessage(speechMessage.Text, (float?)speechMessage.Gain, (float?)speechMessage.Falloff);
        }
        catch (System.Exception ex)
        {
            _api.Logger.Warning($"[THEBASICS] Failed to dispatch RPTTS speech: {ex}");
        }
    }

    // Cached reflection fields for EntityTalkUtil (protected fields we need to override)
    private static FieldInfo _lettersLeftToTalkField;
    private static FieldInfo _totalLettersToTalkField;
    private static bool _talkUtilFieldsResolved;

    private static void ResolveTalkUtilFields()
    {
        if (_talkUtilFieldsResolved) return;

        try
        {
            var talkUtilType = typeof(EntityTalkUtil);
            _lettersLeftToTalkField = talkUtilType.GetField("lettersLeftToTalk",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
            _totalLettersToTalkField = talkUtilType.GetField("totalLettersToTalk",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);

            if (_lettersLeftToTalkField == null || _totalLettersToTalkField == null)
            {
                _api?.Logger.Warning("[THEBASICS] Could not resolve EntityTalkUtil fields for chatter note count override. Chatter will use default note counts.");
            }

            // Only mark resolved after successful attempt (even if fields were not found)
            // so that exceptions during GetField allow a retry on the next message
            _talkUtilFieldsResolved = true;
        }
        catch (Exception ex)
        {
            _api?.Logger.Warning($"[THEBASICS] Failed to resolve EntityTalkUtil fields: {ex.Message}");
        }
    }

    private static void OnChatterSoundMessage(ChatterSoundMessage message)
    {
        if (message == null || _api == null)
        {
            return;
        }

        try
        {
            var entity = _api.World.GetEntityById(message.EntityId);
            if (entity == null)
            {
                return;
            }

            // NPCs expose TalkUtil via ITalkUtil; player entities expose the same utility directly.
            var talkUtilHolder = entity as ITalkUtil;
            var talkUtil = talkUtilHolder?.TalkUtil;
            if (talkUtil == null && entity is EntityPlayer entityPlayer)
            {
                talkUtil = entityPlayer.talkUtil;
            }
            if (talkUtil == null)
            {
                return;
            }

            // Apply volume and pitch modifiers for this chatter event
            talkUtil.SetModifiers(1f, message.Pitch, message.Volume);

            // Trigger the chatter — this sets lettersLeftToTalk internally.
            // VS defers note processing to subsequent game-loop ticks, so the reflection
            // override below is guaranteed to take effect before any note plays.
            var talkType = (EnumTalkType)message.TalkType;
            talkUtil.Talk(talkType);

            // Override the randomized note count with our logarithmically-scaled value.
            // These fields are protected, so we use cached reflection.
            ResolveTalkUtilFields();
            if (_lettersLeftToTalkField != null && _totalLettersToTalkField != null)
            {
                try
                {
                    _lettersLeftToTalkField.SetValue(talkUtil, message.NoteCount);
                    _totalLettersToTalkField.SetValue(talkUtil, message.NoteCount);
                }
                catch (Exception setEx)
                {
                    _api?.Logger.Warning($"[THEBASICS] Note count override failed (TalkUtil may not be EntityTalkUtil): {setEx.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            _api.Logger.Warning($"[THEBASICS] Failed to play chatter sound: {ex}");
        }
    }

    /*
     * Prevent automatic chat channel switching when user is in proximity tab
     */
    [HarmonyPrefix]
    [HarmonyPatch(typeof(HudDialogChat), "OnNewServerToClientChatLine")]
    public static void OnNewServerToClientChatLine_PreventAutoSwitch(int groupId, ref long __state)
    {
        __state = 0;
        if (IsDebugModeEnabled())
        {
            __state = PerfStats.Timestamp();
        }

        if (ClearedChat.HasHidden && _api?.World is ClientMain world)
        {
            if (groupId == GlobalConstants.AllChatGroups)
            {
                foreach (var history in world.ChatHistoryByPlayerGroup.Values) ClearedChat.BeforeAppend(history);
            }
            else if (world.ChatHistoryByPlayerGroup.TryGetValue(
                groupId == GlobalConstants.CurrentChatGroup ? world.currentGroupid : groupId, out var history))
            {
                ClearedChat.BeforeAppend(history);
            }
        }

        if (_config?.PreventProximityChannelSwitching == true && _proximityGroupId.HasValue)
        {
            var game = (ClientMain)_api.World;

            DebugLog($"[THEBASICS] OnNewServerToClientChatLine - Current group: {game.currentGroupid}, Proximity group: {_proximityGroupId.Value}");
            if (game.currentGroupid == _proximityGroupId.Value)
            {
                // User is in proximity tab - temporarily disable the client setting that causes auto-switching
                _originalAutoChatOpenSelected = ClientSettings.AutoChatOpenSelected;
                ClientSettings.AutoChatOpenSelected = false; // This prevents the auto-switching logic

                DebugLog($"[THEBASICS] Preventing auto-switch - saved original AutoChatOpenSelected: {_originalAutoChatOpenSelected}");
            }
        }
    }

    /*
     * Restore the original AutoChatOpenSelected setting after message processing
     */
    [HarmonyPostfix]
    [HarmonyPatch(typeof(HudDialogChat), "OnNewServerToClientChatLine")]
    public static void OnNewServerToClientChatLine_RestoreAutoSwitch(long __state, int groupId, string message, EnumChatType chattype)
    {
        if (_config?.PreventProximityChannelSwitching == true && _originalAutoChatOpenSelected.HasValue)
        {
            // Restore the original setting
            ClientSettings.AutoChatOpenSelected = _originalAutoChatOpenSelected.Value;

            DebugLog($"[THEBASICS] Restored AutoChatOpenSelected to: {_originalAutoChatOpenSelected.Value}");
            _originalAutoChatOpenSelected = null;
        }

        if (__state != 0)
        {
            PerfStats.Record(_api, "HudDialogChat.OnNewServerToClientChatLine", __state, PerfStats.Timestamp(),
                $"group={groupId}, type={chattype}, len={(message?.Length ?? 0)}");
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(HudDialogChat), "CmdClearChat")]
    public static void ResetLocalChatClear() => ClearedChat.Reset();

    [HarmonyPrefix]
    [HarmonyPatch(typeof(HudDialogChat), "UpdateText")]
    public static bool HudDialogChat_UpdateText_Prefix(HudDialogChat __instance, ref long __state)
    {
        __state = 0;
        if (IsDebugModeEnabled())
        {
            __state = PerfStats.Timestamp();
        }

        var isolate = _config?.IsolateChatMessageFormatting == true;
        if (!isolate && !ClearedChat.HasHidden) return true;
        if (_api?.World is not ClientMain game ||
            !game.ChatHistoryByPlayerGroup.TryGetValue(game.currentGroupid, out var history)) return true;
        if (!isolate && ClearedChat.HiddenCount(history) == 0) return true;

        var richtext = __instance.Composers["chat-group-" + game.currentGroupid].GetRichtext("chathistory");
        var font = CairoFont.WhiteDetailText().WithFontSize(17f);
        var messages = ClearedChat.Visible(history);
        if (isolate)
        {
            var components = BuildChatHistoryComponents(_api, messages, font);
            foreach (var component in richtext.Components ?? Array.Empty<RichTextComponentBase>())
            {
                component?.Dispose();
            }
            richtext.SetNewText(components);
        }
        else richtext.SetNewText(string.Join("\r\n", messages), font);

        // Preserve vanilla scroll behavior when replacing its joined-history parsing.
        var scrollbar = __instance.Composers["chat"].GetCompactScrollbar("scrollbar");
        scrollbar.SetNewTotalHeight((float)richtext.Bounds.fixedHeight + 5f);
        if (!scrollbar.mouseDownOnScrollbarHandle)
        {
            scrollbar.ScrollToBottom();
        }
        return false;
    }

    internal static RichTextComponentBase[] BuildChatHistoryComponents(ICoreClientAPI api, IEnumerable<string> messages, CairoFont baseFont)
    {
        var components = new List<RichTextComponentBase>();
        var first = true;
        foreach (var message in messages)
        {
            if (!first) components.Add(new RichTextComponent(api, "\r\n", baseFont));
            first = false;
            // Each message gets its own tag and font stacks, including multiline messages.
            components.AddRange(VtmlUtil.Richtextify(api, message, baseFont.Clone()));
        }
        return components.ToArray();
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(HudDialogChat), "UpdateText")]
    public static void HudDialogChat_UpdateText_Postfix(long __state)
    {
        if (__state != 0)
        {
            PerfStats.Record(_api, "HudDialogChat.UpdateText", __state, PerfStats.Timestamp());
        }
    }

    private static bool? _originalAutoChatOpenSelected = null;

    /*
     * Set default chat channel and handle channel persistence
     */
    [HarmonyPostfix]
    [HarmonyPatch(typeof(HudDialogChat), "OnGuiOpened")]
    public static void PostfixOnGuiOpened(HudDialogChat __instance)
    {
        if (_api == null) return;

        if (_config == null)
        {
            // Queue this action for when config is received
            QueueConfigAction(() => PostfixOnGuiOpened(__instance));
            DebugLog("[THEBASICS] OnGuiOpened queued until config is received");
            return;
        }

        try
        {
            var tabs = __instance.Composers["chat"].GetHorizontalTabs("tabs").tabs;
            var targetGroupId = ChatTabLayout.OpeningGroup(tabs, _config, _lastSelectedGroupId, _proximityGroupId);

            // Get the tab index for the target group
            System.Reflection.MethodInfo tabIndexMethod = typeof(HudDialogChat).GetMethod("tabIndexByGroupId",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

            if (tabIndexMethod != null)
            {
                int tabIndex = (int)tabIndexMethod.Invoke(__instance, [targetGroupId]);
                if (tabIndex >= 0)
                {
                    // Set the visual tab state - this will trigger OnTabClicked automatically
                    __instance.Composers["chat"].GetHorizontalTabs("tabs").SetValue(tabIndex, callhandler: true);
                    DebugLog($"[THEBASICS] Set active tab to index {tabIndex} for group {targetGroupId}");
                }
                else
                {
                    _api.Logger.Warning($"[THEBASICS] Could not find tab index for group {targetGroupId}");
                }
            }
            else
            {
                _api.Logger.Error("[THEBASICS] Could not find tabIndexByGroupId method via reflection");
            }
        }
        catch (System.Exception e)
        {
            _api.Logger.Error($"[THEBASICS] Error in PostfixOnGuiOpened: {e}");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(HudDialogChat), "OnTabClicked")]
    public static void PostfixOnTabClicked(int groupId)
    {
        if (_config == null)
        {
            // Can't process this yet, but it's not important enough to queue
            return;
        }

        if (!_config.PreserveDefaultChatChoice) return;

        try
        {
            // Don't store channel preference if using general channel as proximity chat
            if (_config.UseGeneralChannelAsProximityChat) return;

            // Store the selected channel
            _lastSelectedGroupId = groupId;

            // Use safe packet sending with connection checking and retry mechanism
            _safeNetworkChannel?.SendPacketSafely(new ChannelSelectedMessage() { GroupId = _lastSelectedGroupId });
        }
        catch (System.Exception e)
        {
            _api.Logger.Error($"[THEBASICS] Error in PostfixOnTabClicked: {e}");
        }
    }

    public override void Dispose()
    {
        ClearedChat.Reset();
        _lastOwnCharacterSheetView = null;
        _pendingCharacterSheetSave = false;
        _chatTabDialog = null;
        _chatTabGameOrder = null;
        _proximityGroupId = null;
        try
        {
            if (_api != null)
            {
                _setupWizardCapture?.Dispose();
                _setupWizardCapture = null;
                _setupWizardController?.Dispose();
                _setupWizardController = null;
                _api.Event.PlayerJoin -= OnPlayerJoin;
                _api.Event.PlayerEntitySpawn -= OnPlayerEntitySpawn;
                _api.Event.OnSendChatMessage -= OnClearChatCommand;
                if (_headshotFileDropSubscribed)
                {
                    _api.Event.FileDrop -= _headshotFileDropHandler ?? OnFileDropped;
                    _headshotFileDropHandler = null;
                    _headshotFileDropSubscribed = false;
                }
                _typingIndicatorRenderer?.Dispose();
                _typingIndicatorRenderer = null;
                _placedBubbleRenderer?.Dispose();
                _placedBubbleRenderer = null;
                _api = null;
            }
            _harmony?.UnpatchAll(Mod.Info.ModID);
            _config = null;
            _lastSelectedGroupId = null;
            _pendingConfigActions.Clear();
            _safeNetworkChannel?.Dispose();
            _safeNetworkChannel = null;
            _returnToConfigAdminAfterLanguageDialog = false;
            _returnToConfigAdminAfterCharacterSheetFieldDialog = false;
            _pendingCharacterSheetOpenFromCharacterDialog = false;
            _pendingCharacterSheetAutoOpenRequestId = 0;
            _characterSheetAutoOpenChoice = 0;
            _suppressNextCharacterDialogSheetOpen = false;
            CharacterSheetRequests.Reset();
            NotesRequests.Reset();
            LanguageRequests.Reset();
            _characterDialogSheetAutoOpenHandled = false;
            _characterSheetOpenedFromCharacterDialog = false;
            _characterDialogTitleOverride = null;
            _characterDialog = null;
            _characterDialogHooked = false;
            _characterSheetDialog?.TryCloseWithoutPrompt();
            _characterSheetDialog = null;
            _characterSheetMessageDialog?.TryClose();
            _characterSheetMessageDialog = null;
            _languageConfigDialog?.TryClose();
            _languageConfigDialog = null;
            _characterSheetFieldConfigDialog?.TryCloseWithoutPrompt();
            _characterSheetFieldConfigDialog = null;
            _playerNotesDialog?.TryCloseWithoutPrompt();
            _playerNotesDialog = null;
            _chatHistoryDialog?.TryClose();
            _chatHistoryDialog = null;
            _configAdminDialog?.TryCloseWithoutPrompt();
            _configAdminDialog = null;
            _configSearchDialog?.TryClose();
            _configSearchDialog?.Dispose();
            _configSearchDialog = null;
            _configSearchQuery = string.Empty;
            _configSearchTarget = null;
            _configAdminReplacing = false;
            var configAdminUnsavedCloseConfirm = _configAdminUnsavedCloseConfirm;
            _configAdminUnsavedCloseConfirm = null;
            configAdminUnsavedCloseConfirm?.TryClose();
            _configAdminDraft.Clear();
            _configAdminReviewedKeys.Clear();
            _configAdminSelectedGroup = null;
            _configAdminOpenQueued = false;
            _configAdminStatusMessage = null;
            _configAdminPrivilegeSuggestions = Array.Empty<ConfigAdminPrivilegeSuggestion>();

            // Clear static typing indicator state to prevent stale data on reconnect/world reload.
            _typingStatesByEntityId.Clear();
            _lastSentTypingState = null;
            _lastChatInputText = null;
            _lastChatInputChangeMs = 0;
            _lastClientChannelConnected = false;
            NameTagRenderRangePatches.ClearCache();
        }
        catch (System.Exception e)
        {
            if (_api != null)
            {
                _api.Logger.Error($"[THEBASICS] Error in Dispose: {e}");
            }
        }
    }

    private static bool? _originalAutoChatOpenSelectedFinalize = null;

    /*
     * Prevent automatic chat channel switching in OnFinalizeFrame when user is in proximity tab
     */
    [HarmonyPrefix]
    [HarmonyPatch(typeof(HudDialogChat), "OnFinalizeFrame")]
    public static void OnFinalizeFrame_PreventAutoSwitch()
    {
        if (_config?.PreventProximityChannelSwitching == true && _proximityGroupId.HasValue)
        {
            var game = (ClientMain)_api.World;
            if (game.currentGroupid == _proximityGroupId.Value)
            {
                // User is in proximity tab - temporarily disable the client setting that causes auto-switching
                _originalAutoChatOpenSelectedFinalize = ClientSettings.AutoChatOpenSelected;
                ClientSettings.AutoChatOpenSelected = false; // This prevents the auto-switching logic in OnFinalizeFrame
            }
        }
    }

    /*
     * Restore the original AutoChatOpenSelected setting after OnFinalizeFrame processing
     */
    [HarmonyPostfix]
    [HarmonyPatch(typeof(HudDialogChat), "OnFinalizeFrame")]
    public static void OnFinalizeFrame_RestoreAutoSwitch(HudDialogChat __instance, float dt)
    {
        if (_config?.PreventProximityChannelSwitching == true && _originalAutoChatOpenSelectedFinalize.HasValue)
        {
            // Restore the original setting
            ClientSettings.AutoChatOpenSelected = _originalAutoChatOpenSelectedFinalize.Value;
            _originalAutoChatOpenSelectedFinalize = null;
        }

        UpdateLocalTypingState(__instance);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(HudDialogChat), "OnGuiClosed")]
    public static void OnGuiClosed_TypingIndicator(HudDialogChat __instance)
    {
        // Ensure we don't leave stale typing state on the server.
        ForceLocalTypingState(ChatTypingIndicatorState.None);

        // Reset local tracking so reopening chat does not immediately report Typing
        // based on stale text/timestamps.
        _lastChatInputText = null;
        _lastChatInputChangeMs = 0;
    }

    private static void UpdateLocalTypingState(HudDialogChat chatDialog)
    {
        if (_api == null)
        {
            return;
        }

        if (_config?.EnableTypingIndicator != true)
        {
            // Feature disabled (or config not received yet) - ensure local state is off.
            ForceLocalTypingState(ChatTypingIndicatorState.None);
            return;
        }

        if (chatDialog == null)
        {
            ForceLocalTypingState(ChatTypingIndicatorState.None);
            return;
        }

        try
        {
            if (chatDialog.Composers == null || !chatDialog.Composers.ContainsKey("chat"))
            {
                ForceLocalTypingState(ChatTypingIndicatorState.None);
                return;
            }

            var chatInput = chatDialog.Composers["chat"].GetChatInput("chatinput");
            if (chatInput == null)
            {
                ForceLocalTypingState(ChatTypingIndicatorState.None);
                return;
            }

            var hasFocus = chatInput.HasFocus;
            var text = chatInput.GetText() ?? "";
            var nowMs = _api.ElapsedMilliseconds;

            if (text != _lastChatInputText)
            {
                _lastChatInputText = text;
                _lastChatInputChangeMs = nowMs;
            }

            if (!hasFocus)
            {
                ForceLocalTypingState(ChatTypingIndicatorState.None);
                return;
            }

            // Unified UX:
            // - Chat open, empty input => subtle indicator
            // - Chat open, has text => composing indicator
            // - Recent text changes => typing indicator
            if (text.Length == 0)
            {
                ForceLocalTypingState(ChatTypingIndicatorState.ChatOpenEmpty);
                return;
            }

            float timeoutSeconds = _config.TypingIndicatorTimeoutSeconds;
            if (timeoutSeconds <= 0)
            {
                timeoutSeconds = 5f;
            }

            bool isTyping = (nowMs - _lastChatInputChangeMs) <= (long)(timeoutSeconds * 1000f);
            ForceLocalTypingState(isTyping ? ChatTypingIndicatorState.Typing : ChatTypingIndicatorState.ChatOpenComposing);
        }
        catch
        {
            // Chat UI is a fragile surface area across VS versions.
            // Fail closed - never crash the client for a cosmetic feature.
            ForceLocalTypingState(ChatTypingIndicatorState.None);
        }
    }

    private static void ForceLocalTypingState(ChatTypingIndicatorState state)
    {
        // Best-effort: do not throw or spam retries for an ephemeral state.
        var connected = _clientConfigChannel?.Connected ?? false;
        if (!connected)
        {
            _lastClientChannelConnected = false;
            return;
        }

        if (!_lastClientChannelConnected)
        {
            // Channel just became connected - force a resend even if the state did not change.
            _lastClientChannelConnected = true;
            _lastSentTypingState = null;
        }

        if (_lastSentTypingState.HasValue && _lastSentTypingState.Value == state)
        {
            return;
        }

        try
        {
            _clientConfigChannel.SendPacket(new ChatTypingStateMessage
            {
                IsTyping = state == ChatTypingIndicatorState.Typing,
                State = state
            });

            _lastSentTypingState = state;
        }
        catch
        {
            // Ignore.
        }
    }

    private sealed class ConfirmingConfigAdminDialog : ScrollableConfigAdminDialog
    {
        private readonly Func<bool> _hasUnsavedChanges;
        private readonly Action<Action> _confirmDiscard;
        private readonly Action _onClosed;
        private bool _forceClose;

        public ConfirmingConfigAdminDialog(
            JsonDialogSettings settings,
            ICoreClientAPI capi,
            bool focusFirstElement,
            Func<bool> hasUnsavedChanges,
            Action<Action> confirmDiscard,
            Action onClosed,
            IEnumerable<ConfigAdminPrivilegeSuggestion> privilegeSuggestions = null) : base(settings, capi, focusFirstElement, privilegeSuggestions)
        {
            _hasUnsavedChanges = hasUnsavedChanges;
            _confirmDiscard = confirmDiscard;
            _onClosed = onClosed;
        }

        public override bool TryClose()
        {
            return TryCloseWithContinuation(null);
        }

        public bool TryCloseWithContinuation(Action afterClose)
        {
            if (!_forceClose && _hasUnsavedChanges?.Invoke() == true)
            {
                _confirmDiscard?.Invoke(() =>
                {
                    if (TryCloseWithoutPrompt())
                    {
                        afterClose?.Invoke();
                    }
                });
                return false;
            }

            var closed = base.TryClose();
            if (closed)
            {
                _onClosed?.Invoke();
                afterClose?.Invoke();
            }

            return closed;
        }

        public bool TryCloseWithoutPrompt()
        {
            _forceClose = true;
            try
            {
                var closed = base.TryClose();
                if (closed)
                {
                    _onClosed?.Invoke();
                }

                return closed;
            }
            finally
            {
                _forceClose = false;
            }
        }
    }
}
