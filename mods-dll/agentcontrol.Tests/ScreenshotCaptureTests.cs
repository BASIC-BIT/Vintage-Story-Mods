using Vintagestory.API.Client;
using Xunit;

namespace AgentControl.Tests;

public class ScreenshotCaptureTests
{
    [Fact]
    public async Task CapturesOnlyTheFinishedFrameAndRejectsConcurrentRequests()
    {
        var frame = new ViewportScreenshot(1280, 720, [1, 2, 3]);
        using var renderer = new ScreenshotCapture(() => frame);
        var pending = renderer.CaptureAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => renderer.CaptureAsync());
        renderer.OnRenderFrame(0, EnumRenderStage.Ortho);
        Assert.False(pending.IsCompleted);
        renderer.OnRenderFrame(0, EnumRenderStage.Done);
        Assert.Same(frame, await pending);
    }

    [Fact]
    public async Task CancelReleasesTheSlotForAnotherScreenshot()
    {
        var frame = new ViewportScreenshot(1280, 720, [1]);
        using var renderer = new ScreenshotCapture(() => frame);
        var first = renderer.CaptureAsync();
        renderer.Cancel();
        var second = renderer.CaptureAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        renderer.OnRenderFrame(0, EnumRenderStage.Done);
        Assert.Same(frame, await second);
    }
}
