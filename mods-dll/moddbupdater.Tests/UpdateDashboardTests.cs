using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Xunit;

namespace ModDbUpdater.Tests;

public sealed class UpdateDashboardTests
{
    private static readonly string Root = Path.GetFullPath("dashboard-test-mods");

    [Fact]
    public async Task CheckAllReturnsIndependentStatusesAndSkipsPinnedAndDuplicateSources()
    {
        using var handler = new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/api/mod/current" => Catalog("current", "1.0.0", "1.22.7"),
            "/api/mod/incompatible" => Catalog("incompatible", "4.0.0", "1.22.8"),
            "/api/mod/available" => Catalog("available", "2.0.0", "1.22.7"),
            "/api/mod/fails" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "/api/v2/mods/install-information" => Json("""
                {"data":{"available":{"fileName":"available.zip","fileUrl":"/download/200/available.zip"}}}
                """),
            _ => throw new InvalidOperationException("Unexpected ModDB request.")
        }));
        using var modDb = new ModDb(handler);
        var dashboard = new UpdateDashboard(modDb);
        var inventory = InventoryFor(
            ["pinned"],
            [Mod("current"), Mod("incompatible"), Mod("available"), Mod("fails"), Mod("pinned"),
                Mod("duplicate"), Mod("duplicate", file: "second.zip")]);

        Assert.Equal("Unchecked", Row(dashboard.Snapshot(inventory), "available").Status);
        var rows = await dashboard.CheckAll(inventory, TestContext.Current.CancellationToken);

        Assert.Equal("Current", Row(rows, "current").Status);
        Assert.Equal("Different game version", Row(rows, "incompatible").CheckDetail);
        var available = Row(rows, "available");
        Assert.Equal("Update available", available.Status);
        Assert.Equal("2.0.0", available.AvailableVersion);
        Assert.True(DateTimeOffset.TryParse(available.CheckedAt, out _));
        Assert.Equal("Check failed", Row(rows, "fails").Status);
        Assert.Equal("Pinned", Row(rows, "pinned").Status);
        Assert.All(rows.Where(row => row.Id == "duplicate"), row => Assert.Equal("Blocked", row.Status));
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task TransportFailureKeepsPriorResultOnlyForTheSameInventoryIdentity()
    {
        var clock = new TestClock();
        var offline = false;
        using var handler = new Handler((_, _) => Task.FromResult(offline
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Catalog("probe", "1.0.0", "1.22.7")));
        using var modDb = new ModDb(handler);
        var dashboard = new UpdateDashboard(modDb, clock);
        var inventory = InventoryFor([], [Mod("probe")]);
        var cancel = TestContext.Current.CancellationToken;

        var first = Assert.Single(await dashboard.CheckAll(inventory, cancel));
        offline = true;
        Assert.Equal(first.CheckedAt, Assert.Single(await dashboard.CheckAll(inventory, cancel)).CheckedAt);
        Assert.Single(handler.Requests);
        clock.UtcNow += TimeSpan.FromSeconds(31);
        var stale = Assert.Single(await dashboard.CheckAll(inventory, cancel));

        Assert.Equal("Current", stale.Status);
        Assert.Equal(first.CheckedAt, stale.CheckedAt);
        Assert.True(stale.Stale);
        Assert.True(Assert.Single(dashboard.Snapshot(inventory)).Stale);
        Assert.Equal("Unchecked", Assert.Single(dashboard.Snapshot(inventory with { Game = "1.22.8" })).Status);
        Assert.Equal("Unchecked", Assert.Single(dashboard.Snapshot(inventory with { Mods = [Mod("probe", "2.0.0")] })).Status);
        Assert.Equal("Unchecked", Assert.Single(dashboard.Snapshot(inventory with { Mods = [Mod("probe", file: "replacement.zip")] })).Status);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task OverlappingRefreshesReuseResultsAndBoundModDbConcurrency()
    {
        var cancel = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        using var handler = new Handler(async (request, token) =>
        {
            var count = Interlocked.Increment(ref active);
            try
            {
                Assert.InRange(count, 1, 4);
                if (count == 4) started.TrySetResult();
                await release.Task.WaitAsync(token);
                return Catalog(request.RequestUri!.Segments[^1], "1.0.0", "1.22.7");
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });
        using var modDb = new ModDb(handler);
        var dashboard = new UpdateDashboard(modDb);
        var inventory = InventoryFor([], Enumerable.Range(1, 8).Select(i => Mod($"mod{i}")).ToArray());

        var first = dashboard.CheckAll(inventory, cancel);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancel);
        var second = dashboard.CheckAll(inventory, cancel);
        release.SetResult();

        foreach (var rows in await Task.WhenAll(first, second))
            Assert.All(rows, row => Assert.Equal("Current", row.Status));
        Assert.Equal(8, handler.Requests.Count);
    }

    private static InstalledModEntry Row(InstalledModEntry[] rows, string id) => Assert.Single(rows, row => row.Id == id);

    private static Inventory InventoryFor(string[] pins, Installed[] mods) =>
        new(mods, [Root], [], pins, Path.GetDirectoryName(Root)!, "1.22.7", true, 0);

    private static Installed Mod(string id, string version = "1.0.0", string? file = null) =>
        new(id, id, version, "both", Path.Combine(Root, file ?? id + ".zip"), [], true);

    private static HttpResponseMessage Catalog(string id, string version, string game) => Json(JsonSerializer.Serialize(new
    {
        mod = new
        {
            releases = new[] { new { modidstr = id, modversion = version, releaseid = 100, fileid = 200, filename = id + ".zip", tags = new[] { game } } }
        }
    }));

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body)
    };

    private sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset UtcNow = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        internal ConcurrentQueue<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!);
            return respond(request, cancellationToken);
        }
    }
}
