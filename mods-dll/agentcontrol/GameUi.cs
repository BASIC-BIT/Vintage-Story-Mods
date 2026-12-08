using System.Diagnostics;
using System.Text.Json;
using AgentControl.Abstractions;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace AgentControl;

internal sealed class GameUi(ICoreClientAPI api) : IDisposable
{
    private const string CursorPatchId = "agentcontrol.ui.cursor";
    private static ClientPlatformWindows? _isolatedPlatform;
    private static int _blockedGrabs;
    private bool _cursorPatched;
    private ClientMain? _worldInput;
    private (int X, int Y)? _worldClickPosition;
    private int? _worldShiftKey;
    private (string Id, long Started, double DispatchMs)? _pendingKey;
    private object? _lastKeyTiming;

    internal bool IsCursorIsolated => api.World is ClientMain game && ReferenceEquals(_isolatedPlatform, game.Platform);

    internal void Register(ExtensionRegistry registry)
    {
        registry.Register(new("agentcontrol.ui", "1", "ui.input",
            "Send a key, text, click, wheel, or drag through the game UI.", true), Input);
        registry.Register(new("agentcontrol.ui", "1", "ui.key_timing",
            "Read the latest key dispatch and next finished frame timing."),
            (_, _) => JsonSerializer.SerializeToElement(_lastKeyTiming));
        registry.Register(new("agentcontrol.ui", "1", "ui.chat",
            "Read the active chat tab and its composed display text."),
            (_, _) => JsonSerializer.SerializeToElement(ReadChat()));
        registry.Register(new("agentcontrol.ui", "1", "ui.cursor.begin",
            "Isolate in-game UI input from physical cursor grabbing.", true), (_, _) => BeginCursorIsolation());
        registry.Register(new("agentcontrol.ui", "1", "ui.cursor.end",
            "End cursor isolation without moving the cursor.", true), (_, _) =>
        {
            EndCursorIsolation();
            return JsonSerializer.SerializeToElement(new { blockedGrabs = _blockedGrabs });
        });
    }

    private ClientMain Game => api.World is ClientMain game && api.PlayerReadyFired
        ? game : throw new InvalidOperationException("Join a world before using in-game UI.");

    internal JsonElement BeginCursorIsolation()
    {
        if (api.World is not ClientMain { Platform: ClientPlatformWindows platform })
            throw new InvalidOperationException("Cursor isolation requires the Windows game client.");
        if (platform.MouseGrabbed)
            throw new InvalidOperationException("Release the game's mouse before starting UI QA.");
        if (!_cursorPatched)
        {
            var setter = AccessTools.PropertySetter(typeof(ClientPlatformWindows), nameof(ClientPlatformWindows.MouseGrabbed));
            new Harmony(CursorPatchId).Patch(setter, prefix: new HarmonyMethod(
                typeof(GameUi), nameof(KeepPhysicalCursorFree)));
            _cursorPatched = true;
        }
        if (!ReferenceEquals(_isolatedPlatform, platform)) _blockedGrabs = 0;
        _isolatedPlatform = platform;
        return JsonSerializer.SerializeToElement(new { isolated = true });
    }

    private static bool KeepPhysicalCursorFree(ClientPlatformWindows __instance, bool __0)
    {
        if (!ReferenceEquals(_isolatedPlatform, __instance)) return true;
        // Both transitions in the Windows setter can recenter the system cursor.
        if (__0) _blockedGrabs++;
        return false;
    }

    internal void EndCursorIsolation()
    {
        ReleaseWorldInput();
        _isolatedPlatform = null;
    }

    private ClientMain WorldInput()
    {
        var game = Game;
        if (!ReferenceEquals(_isolatedPlatform, game.Platform) || game.MouseGrabbed)
            throw new InvalidOperationException("Start cursor isolation before sending world input.");
        if (api.Gui.OpenedGuis.Any(dialog => dialog.DialogType == EnumDialogType.Dialog && dialog.PrefersUngrabbedMouse))
            throw new InvalidOperationException("Close the open dialog before sending world input.");
        return game;
    }

    internal void SetWorldButton(bool primary, bool pressed)
    {
        if (!pressed) return;
        var game = WorldInput();
        if (game.InWorldMouseState.Left || game.InWorldMouseState.Right || game.InWorldMouseState.Middle)
            throw new InvalidOperationException("Release other mouse input before starting a world click.");
        _worldInput = game;
        _worldClickPosition = (game.MouseCurrentX, game.MouseCurrentY);
        // The ungrabbed game picks from its viewport coordinates.
        game.MouseCurrentX = api.Render.FrameWidth / 2;
        game.MouseCurrentY = api.Render.FrameHeight / 2;
        if (primary) game.InWorldMouseState.Left = true;
        else game.InWorldMouseState.Right = true;
    }

    internal void SetWorldShift(bool pressed)
    {
        if (!pressed) return;
        var game = WorldInput();
        var key = api.Input.GetHotKeyByCode("shift").CurrentMapping.KeyCode;
        if (game.KeyboardState[key]) throw new InvalidOperationException("Release Shift before sending world input.");
        _worldInput = game;
        _worldShiftKey = key;
        game.KeyboardState[key] = true;
    }

    internal void ReleaseWorldInput()
    {
        if (_worldInput is not { } game) return;
        if (_worldClickPosition is { } position)
        {
            game.InWorldMouseState.Left = false;
            game.InWorldMouseState.Right = false;
            game.MouseCurrentX = position.X;
            game.MouseCurrentY = position.Y;
        }
        if (_worldShiftKey is { } key) game.KeyboardState[key] = false;
        _worldClickPosition = null;
        _worldShiftKey = null;
        _worldInput = null;
    }

    public void Dispose()
    {
        EndCursorIsolation();
        if (_cursorPatched) new Harmony(CursorPatchId).UnpatchAll(CursorPatchId);
    }

    private object ReadChat()
    {
        var game = Game;
        var groupId = game.currentGroupid;
        var dialog = api.Gui.LoadedGuis.OfType<HudDialogChat>().FirstOrDefault();
        var composerName = $"chat-group-{groupId}";
        var composer = dialog?.Composers[composerName];
        var richText = composer?.GetRichtext("chathistory");
        var text = string.Concat(richText?.Components.OfType<RichTextComponent>()
            .Select(component => component.DisplayText) ?? []);
        return new
        {
            groupId,
            open = dialog?.IsOpened(composerName) == true,
            text = text.Length > 16384 ? text[^16384..] : text,
            truncated = text.Length > 16384
        };
    }

    private JsonElement Input(AgentExtensionContext context, JsonElement args)
    {
        var game = Game;
        if (!ReferenceEquals(_isolatedPlatform, game.Platform))
            throw new InvalidOperationException("Start cursor isolation with ui.cursor.begin before sending UI input.");
        var kind = args.GetProperty("kind").GetString();
        bool handled;
        switch (kind)
        {
            case "key":
                {
                    var name = args.GetProperty("key").GetString();
                    if (!Enum.TryParse<GlKeys>(name, true, out var key) || key is GlKeys.Unknown or GlKeys.LastKey
                        || !Enum.IsDefined(key)
                        || !string.Equals(key.ToString(), name, StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("Use a named game key.");
                    bool ctrl = args.TryGetProperty("ctrl", out var modifier) && modifier.GetBoolean();
                    bool shift = args.TryGetProperty("shift", out modifier) && modifier.GetBoolean();
                    var e = new KeyEvent { KeyCode = (int)key, CtrlPressed = ctrl, ShiftPressed = shift };
                    var started = Stopwatch.GetTimestamp();
                    try { game.OnKeyDown(e); }
                    finally { game.OnKeyUp(new KeyEvent { KeyCode = (int)key, CtrlPressed = ctrl, ShiftPressed = shift }); }
                    handled = e.Handled;
                    RecordKey(context.CallId, started);
                    break;
                }
            case "text":
                {
                    var value = args.GetProperty("text").GetString() ?? "";
                    if (value.Length is < 1 or > 256 || value.Any(c => char.IsControl(c) || char.IsSurrogate(c)))
                        throw new ArgumentException("Enter 1-256 printable BMP characters. Use key for Enter or Tab.");
                    var started = Stopwatch.GetTimestamp();
                    handled = true;
                    foreach (var c in value)
                    {
                        context.CancellationToken.ThrowIfCancellationRequested();
                        var e = new KeyEvent { KeyChar = c };
                        game.OnKeyPress(e);
                        handled &= e.Handled;
                    }
                    if (value.Length == 1) RecordKey(context.CallId, started);
                    break;
                }
            case "click":
            case "wheel":
            case "drag":
                handled = Pointer(game, kind, args);
                break;
            default:
                throw new ArgumentException("Expected key, text, click, wheel, or drag.");
        }
        return JsonSerializer.SerializeToElement(new { handled, inputId = context.CallId });
    }

    private bool Pointer(ClientMain game, string kind, JsonElement args)
    {
        var point = ReadPoint(args, "x", "y");
        var end = kind == "drag" ? ReadPoint(args, "toX", "toY") : point;
        var steps = kind == "wheel" ? args.GetProperty("steps").GetInt32() : 0;
        if (kind == "wheel" && (steps == 0 || steps is < -10 or > 10))
            throw new ArgumentException("Wheel steps must be nonzero and between -10 and 10.");
        var gui = game.clientSystems.OfType<GuiManager>().First();
        var previous = (game.MouseCurrentX, game.MouseCurrentY);
        void Move((int X, int Y) p)
        {
            game.MouseCurrentX = p.X;
            game.MouseCurrentY = p.Y;
            gui.OnMouseMove(new MouseEvent(p.X, p.Y));
        }

        try
        {
            Move(point);
            if (kind == "wheel")
            {
                var wheel = new MouseWheelEventArgs { delta = steps, deltaPrecise = steps };
                gui.OnMouseWheel(wheel);
                return wheel.IsHandled;
            }

            var down = new MouseEvent(point.X, point.Y, EnumMouseButton.Left, 0);
            var up = new MouseEvent(end.X, end.Y, EnumMouseButton.Left, 0);
            try
            {
                gui.OnMouseDown(down);
                if (kind == "drag" && down.Handled) Move(end);
            }
            finally { gui.OnMouseUp(up); }
            return down.Handled || up.Handled;
        }
        finally
        {
            game.MouseCurrentX = previous.Item1;
            game.MouseCurrentY = previous.Item2;
        }
    }

    private (int X, int Y) ReadPoint(JsonElement args, string xKey, string yKey)
    {
        var x = args.GetProperty(xKey).GetInt32();
        var y = args.GetProperty(yKey).GetInt32();
        if (x < 0 || x >= api.Render.FrameWidth || y < 0 || y >= api.Render.FrameHeight)
            throw new ArgumentOutOfRangeException(nameof(args), "Coordinates must be inside the game viewport.");
        return (x, y);
    }

    private void RecordKey(string id, long started) =>
        _pendingKey = (id, started, Stopwatch.GetElapsedTime(started).TotalMilliseconds);

    internal void OnFrameFinished()
    {
        if (_pendingKey is not { } key) return;
        _pendingKey = null;
        _lastKeyTiming = new
        {
            inputId = key.Id,
            dispatchMs = key.DispatchMs,
            toFrameDoneMs = Stopwatch.GetElapsedTime(key.Started).TotalMilliseconds
        };
    }

    internal void ResetTiming()
    {
        _pendingKey = null;
        _lastKeyTiming = null;
    }
}
