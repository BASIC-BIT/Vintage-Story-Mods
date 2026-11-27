using SkiaSharp;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace AgentControl;

internal sealed record ViewportScreenshot(int Width, int Height, byte[] Png);

internal sealed class ScreenshotCapture(Func<ViewportScreenshot> readFrame, Action? onFrameFinished = null) : IRenderer
{
    private TaskCompletionSource<ViewportScreenshot>? _pending;

    public double RenderOrder => double.MaxValue;
    public int RenderRange => int.MaxValue;

    internal async Task<ViewportScreenshot> CaptureAsync()
    {
        var request = new TaskCompletionSource<ViewportScreenshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _pending, request, null) is not null)
            throw new InvalidOperationException("A screenshot is already pending.");
        try
        {
            return await request.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.CompareExchange(ref _pending, null, request);
        }
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (stage != EnumRenderStage.Done) return;
        onFrameFinished?.Invoke();
        var request = Volatile.Read(ref _pending);
        if (request is null || request.Task.IsCompleted) return;
        try { request.TrySetResult(readFrame()); }
        catch (Exception error) { request.TrySetException(error); }
    }

    internal void Cancel() => Interlocked.Exchange(ref _pending, null)?.TrySetCanceled();

    public void Dispose() => Cancel();

    internal static ViewportScreenshot ReadGameFrame(ICoreClientAPI api)
    {
        if (api.World is not ClientMain game || api.World.Player?.Entity is null)
            throw new InvalidOperationException("Join a world before taking a screenshot.");
        if (api.Render.FrameWidth is <= 0 or > 4096 || api.Render.FrameHeight is <= 0 or > 4096)
            throw new InvalidOperationException("The game viewport must be at most 4096 pixels per axis.");

        // The engine's transformed grab does not dispose its original bitmap.
        using var raw = game.Platform.GrabScreenshot(withAlpha: false, scale: false);
        if (raw is not BitmapExternal external || raw.Width is <= 0 or > 4096 || raw.Height is <= 0 or > 4096)
            throw new InvalidOperationException("The game returned an unsupported viewport bitmap.");
        using var flipped = new SKBitmap(raw.Width, raw.Height);
        using (var canvas = new SKCanvas(flipped))
        {
            canvas.Translate(0, raw.Height);
            canvas.Scale(1, -1);
            canvas.DrawBitmap(external.bmp, 0, 0);
        }
        using var png = flipped.Encode(SKEncodedImageFormat.Png, 100);
        if (png is null || png.Size > 16 * 1024 * 1024)
            throw new InvalidOperationException("The screenshot could not be encoded within the 16 MiB PNG limit.");
        return new ViewportScreenshot(raw.Width, raw.Height, png.ToArray());
    }
}
