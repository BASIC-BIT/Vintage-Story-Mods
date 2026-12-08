using System.Text.Json;
using System.Security.Cryptography;
using AgentControl.Abstractions;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace AgentControl;

public sealed class AgentControlModSystem : ModSystem
{
    private const string ToggleHotkey = "agentcontrol-toggle";
    private const string KillHotkey = "agentcontrol-kill";
    private ICoreClientAPI? _api;
    private AgentControlConfig _config = new();
    private ExtensionRegistry? _extensions;
    private VintageStoryAgentGame? _game;
    private ExecutionEngine? _engine;
    private GameThreadDispatcher? _dispatcher;
    private AgentControlHud? _hud;
    private ScreenshotCapture? _screenshots;
    private GameUi? _ui;
    private NamedPipeRpcServer? _server;
    private string? _sessionSecret;
    private int _cancellationGeneration;
    private long _tickListener;
    private bool _enabled;
    private bool _enableOnStartupPending;

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

    public override void StartClientSide(ICoreClientAPI api)
    {
        _api = api;
        _config = api.LoadModConfig<AgentControlConfig>("agentcontrol.json") ?? new AgentControlConfig();
        _enableOnStartupPending = _config.EnableOnStartup;
        api.StoreModConfig(_config, "agentcontrol.json");
        _extensions = new ExtensionRegistry();
        _ui = new GameUi(api);
        _ui.Register(_extensions);
        if (_config.EnableOnStartup && _config.IsolateCursorOnStartup && _config.GrantMutationOnEnable)
        {
            try { _ui.BeginCursorIsolation(); }
            catch (Exception error) { api.Logger.Warning("Agent Control cursor isolation could not start: {0}", error.Message); }
        }
        api.ObjectCache[AgentControlContract.RegistryObjectCacheKey] = _extensions;
        _game = new VintageStoryAgentGame(api, _extensions, _config, _ui);
        _engine = new ExecutionEngine(_game, new StopwatchClock(), _config);
        _dispatcher = new GameThreadDispatcher();
        _hud = new AgentControlHud(api);
        _screenshots = new ScreenshotCapture(() => _enabled
            ? ScreenshotCapture.ReadGameFrame(api)
            : throw new InvalidOperationException("Agent Control is disabled."), _ui.OnFrameFinished);
        api.Event.RegisterRenderer(_screenshots, EnumRenderStage.Done, "agentcontrol-screenshot");

        api.Input.RegisterHotKey(ToggleHotkey, "Toggle Agent Control", GlKeys.F8, HotkeyType.HelpAndOverlays, altPressed: true, ctrlPressed: true);
        api.Input.SetHotKeyHandler(ToggleHotkey, _ => { Toggle(); return true; });
        api.Input.RegisterHotKey(KillHotkey, "Cancel Agent Control work", GlKeys.F9, HotkeyType.HelpAndOverlays, altPressed: true, ctrlPressed: true);
        api.Input.SetHotKeyHandler(KillHotkey, _ => { Kill(); return true; });
        api.Event.ChatMessage += OnChatMessage;
        api.Event.LeaveWorld += OnLeaveWorld;
        _tickListener = api.Event.RegisterGameTickListener(OnTick, 20);
        _hud.SetState(false, false, _config.GrantMutationOnEnable, _ui.IsCursorIsolated);
    }

    private void OnTick(float deltaTime)
    {
        _dispatcher?.Drain();
        if (_enableOnStartupPending && _api?.PlayerReadyFired == true)
        {
            _enableOnStartupPending = false;
            Enable();
        }
        _engine?.Tick();
        _hud?.SetState(_enabled, _engine?.IsActive == true, _config.GrantMutationOnEnable, _ui?.IsCursorIsolated == true);
    }

    private void OnChatMessage(int groupId, string message, EnumChatType chatType, string data) =>
        _game?.RecordChat(groupId, message, chatType);

    private void OnLeaveWorld() => Kill();

    private void Toggle()
    {
        _enableOnStartupPending = false;
        if (_enabled)
        {
            Disable("toggle");
        }
        else
        {
            Enable();
        }
    }

    private void Enable()
    {
        if (_enabled || _api is null)
        {
            return;
        }
        _sessionSecret = NamedPipeRpcServer.CreateSessionSecret();
        _server = new NamedPipeRpcServer(_config.PipeName, _config.MaxRequestBytes, HandleRequest, OnServerFailed);
        _server.Start();
        _enabled = true;
        _game?.Audit("session.enabled", new { pipe = _config.PipeName, mutationGranted = _config.GrantMutationOnEnable });
        _api.ShowChatMessage("Agent Control enabled. Ctrl+Alt+F9 cancels work. Ctrl+Alt+F8 disables the session.");
    }

    private void OnServerFailed(Exception error)
    {
        _api?.Logger.Error("Agent Control pipe failed: {0}", error);
        Observe(_dispatcher?.Invoke(() =>
        {
            Disable("pipe_failed");
            return true;
        }));
    }

    private static void Observe(Task? task) =>
        task?.ContinueWith(
            t => _ = t.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

    private void Kill()
    {
        Interlocked.Increment(ref _cancellationGeneration);
        _enableOnStartupPending = false;
        _ui?.EndCursorIsolation();
        _ui?.ResetTiming();
        _screenshots?.Cancel();
        _engine?.CancelAll();
        _game?.ReleaseOwnedControls();
        _game?.Audit("kill_switch", new { active = _engine?.IsActive == true });
    }

    private void Disable(string reason)
    {
        _enableOnStartupPending = false;
        if (!_enabled)
        {
            return;
        }
        Kill();
        _enabled = false;
        _sessionSecret = null;
        if (reason == "pipe_failed")
        {
            _api?.ShowChatMessage("Agent Control disabled: named pipe failed, see client log.");
        }
        var server = Interlocked.Exchange(ref _server, null);
        if (server is not null)
        {
            _ = server.DisposeAsync();
        }
        _game?.Audit("session.disabled", new { reason });
    }

    private async Task<RpcResponse> HandleRequest(RpcRequest request, CancellationToken connectionToken)
    {
        var cancellationGeneration = Volatile.Read(ref _cancellationGeneration);
        try
        {
            if (!Protocol.Methods.Contains(request.Method))
            {
                return Error(request.Id, "method_not_found", $"Unknown RPC method '{request.Method}'.");
            }

            if (request.Method == "hello")
            {
                return new RpcResponse(request.Id, true, new
                {
                    protocolVersion = AgentControlContract.ProtocolVersion,
                    modVersion = "0.1.0",
                    gameVersion = GameVersion.ShortGameVersion,
                    session = _sessionSecret,
                    mutationGranted = _config.GrantMutationOnEnable,
                    methods = Protocol.Methods.Order(StringComparer.Ordinal).ToArray()
                });
            }

            if (!IsCurrentSession(request.Session))
            {
                return Error(request.Id, "unauthorized", "A valid session secret is required.");
            }

            return request.Method switch
            {
                "observe" => new RpcResponse(request.Id, true, await _dispatcher!.Invoke(() => _game!.Observe()).ConfigureAwait(false)),
                "screenshot" => new RpcResponse(request.Id, true, await _screenshots!.CaptureAsync().ConfigureAwait(false)),
                "extensions.list" => new RpcResponse(request.Id, true, await _dispatcher!.Invoke(() => _extensions!.List()).ConfigureAwait(false)),
                "execute" => await Execute(request, cancellationGeneration, connectionToken).ConfigureAwait(false),
                "cancel" => new RpcResponse(request.Id, true, new
                {
                    cancelled = await _dispatcher!.Invoke(() => _engine!.Cancel(ReadExecutionId(request.Params))).ConfigureAwait(false)
                }),
                "shutdownSession" => await Shutdown(request.Id).ConfigureAwait(false),
                _ => Error(request.Id, "method_not_found", "Unknown method.")
            };
        }
        catch (Exception ex)
        {
            return Error(request.Id, "request_failed", ex.Message);
        }
    }

    private async Task<RpcResponse> Execute(RpcRequest request, int cancellationGeneration, CancellationToken connectionToken)
    {
        var parameters = request.Params ?? throw new InvalidOperationException("execute params are required.");
        var executionId = parameters.TryGetProperty("executionId", out var id)
            ? id.GetString() ?? Guid.NewGuid().ToString("n")
            : Guid.NewGuid().ToString("n");
        var actions = parameters.GetProperty("actions").EnumerateArray().Select(action => action.Clone()).ToArray();
        var execution = await _dispatcher!.Invoke(async () =>
        {
            if (!_enabled || !IsCurrentSession(request.Session))
                return Error(request.Id, "unauthorized", "The session ended before execution could start.");
            if (cancellationGeneration != _cancellationGeneration || connectionToken.IsCancellationRequested)
                return Error(request.Id, "cancelled", "Execution was cancelled before it could start.");
            if (!_config.GrantMutationOnEnable && actions.Any(IsMutatingAction))
                return Error(request.Id, "mutation_denied", "This session has no mutation grant.");

            var receipt = await _engine!.Enqueue(executionId, actions, connectionToken).ConfigureAwait(false);
            return new RpcResponse(request.Id, true, receipt);
        }).ConfigureAwait(false);
        return await execution.ConfigureAwait(false);
    }

    private bool IsCurrentSession(string? supplied)
    {
        var current = Volatile.Read(ref _sessionSecret);
        return current is not null && supplied is not null && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(supplied), System.Text.Encoding.UTF8.GetBytes(current));
    }

    private bool IsMutatingAction(JsonElement action)
    {
        var type = action.GetProperty("type").GetString();
        if (type is "wait" or "wait_for")
        {
            return false;
        }
        if (type != "extension.invoke")
        {
            return true;
        }
        var operation = action.GetProperty("operation").GetString();
        return _extensions!.List().SingleOrDefault(item => item.Operation == operation)?.MutatesState ?? true;
    }

    private async Task<RpcResponse> Shutdown(string requestId)
    {
        await _dispatcher!.Invoke(() =>
        {
            Disable("rpc");
            return true;
        }).ConfigureAwait(false);
        return new RpcResponse(requestId, true, new { shutdown = true });
    }

    private static string? ReadExecutionId(JsonElement? parameters) =>
        parameters is { ValueKind: JsonValueKind.Object } value &&
        value.TryGetProperty("executionId", out var id)
            ? id.GetString()
            : null;

    private static RpcResponse Error(string id, string code, string message) =>
        new(id, false, Error: new RpcError(code, message));

    public override void Dispose()
    {
        Disable("dispose");
        _engine?.Dispose();
        _game?.ReleaseOwnedControls();
        if (_api is not null)
        {
            _api.Event.ChatMessage -= OnChatMessage;
            _api.Event.LeaveWorld -= OnLeaveWorld;
            if (_screenshots is not null)
                _api.Event.UnregisterRenderer(_screenshots, EnumRenderStage.Done);
            if (_tickListener != 0)
            {
                _api.Event.UnregisterGameTickListener(_tickListener);
            }
            _dispatcher?.Shutdown();
            if (_api.ObjectCache.TryGetValue(AgentControlContract.RegistryObjectCacheKey, out var current) &&
                ReferenceEquals(current, _extensions))
            {
                _api.ObjectCache.Remove(AgentControlContract.RegistryObjectCacheKey);
            }
        }
        _hud?.Dispose();
        _screenshots?.Dispose();
        _ui?.Dispose();
        base.Dispose();
    }
}
