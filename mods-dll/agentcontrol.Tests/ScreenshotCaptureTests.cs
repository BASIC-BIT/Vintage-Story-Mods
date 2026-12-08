using Vintagestory.API.Client;
using Xunit;

namespace AgentControl.Tests;

public class ScreenshotCaptureTests
{
    [Fact]
    public async Task CapturesOnlyTheFinishedFrameAndRejectsConcurrentRequests()
    {
        var frame = new ViewportScreenshot(1280, 720, [1, 2, 3]);
        var finishedFrames = 0;
        using var renderer = new ScreenshotCapture(() => frame, () => finishedFrames++);
        var pending = renderer.CaptureAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => renderer.CaptureAsync());
        renderer.OnRenderFrame(0, EnumRenderStage.Ortho);
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, finishedFrames);
        renderer.OnRenderFrame(0, EnumRenderStage.Done);
        Assert.Same(frame, await pending);
        Assert.Equal(1, finishedFrames);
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
