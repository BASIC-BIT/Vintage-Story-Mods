using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Xunit;

namespace BasicModManager.Tests;

public sealed class UpdateDashboardTests
{
    private static readonly string Root = Path.GetFullPath("dashboard-test-mods");

    [Fact]
    public void InstalledPatchTagsAreAdvisoryAndAnyMatchingReleaseIsSufficient()
    {
        ListedRelease Listing(string version, params string[] tags) =>
            new(new Release(7, 77, version, "1.22.7", null), "Installed", tags);
        var older = Listing("v1.2.0", "1.22.3", "1.22.6", "1.22.5");
        var note = UpdateDashboard.GameAdvisory([older], "1.2.0", "1.22.7");
        Assert.Contains("ModDB doesn’t list 1.22.7", note);
        Assert.Contains("Listed for 1.22.6", note);
        Assert.Empty(UpdateDashboard.GameAdvisory([older, Listing("1.2.0", "1.22.7")], "1.2.0", "1.22.7"));
        Assert.Empty(UpdateDashboard.GameAdvisory([older], "1.3.0", "1.22.7"));
        var inventory = new Inventory([], [], [], [], "", "1.22.7", true, 0);
        var audit = Compatibility.Audit(inventory, [new() { Name = "Example", Version = "1.2.0", GameAdvisory = note },
            new() { Name = "Stale", GameAdvisory = note, Stale = true }]);
        Assert.Equal(1, audit.AdvisoryCount);
        Assert.Equal(0, audit.ConflictCount);
        Assert.Contains("Example 1.2.0", audit.Details);
        Assert.DoesNotContain("Stale", audit.Details);
    }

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
        var rows = await dashboard.Refresh(inventory, TestContext.Current.CancellationToken);

        Assert.Equal("Current", Row(rows, "current").Status);
        Assert.Equal("Different game version", Row(rows, "incompatible").CheckDetail);
        var available = Row(rows, "available");
        Assert.Equal("Update available", available.Status);
        Assert.Equal("2.0.0", available.AvailableVersion);
        Assert.Empty(available.CheckDetail);
        Assert.Equal("available", available.Name);
        Assert.Equal("1.0.0", available.Version);
        Assert.Equal(100, available.AvailableReleaseId);
        Assert.Equal("Release notes\nA fix", available.ReleasePreview);
        Assert.Empty(Row(rows, "current").ReleasePreview);
        Assert.True(DateTimeOffset.TryParse(available.CheckedAt, out _));
        Assert.Equal("Check failed", Row(rows, "fails").Status);
        Assert.Equal("Pinned", Row(rows, "pinned").Status);
        Assert.All(rows.Where(row => row.Id == "duplicate"), row => Assert.Equal("Blocked", row.Status));
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public void DashboardExcerptsAreBoundedAndDoNotSplitUnicodePairs()
    {
        Assert.Empty(UpdateDashboard.Preview(null));
        Assert.Equal("One\nTwo", UpdateDashboard.Preview(" One\n\nTwo "));
        var first = new string('a', 298);
        Assert.Equal(first + "…", UpdateDashboard.Preview(first + "🌳more"));
        Assert.Equal(new string('x', 266) + "…", UpdateDashboard.Preview(new string('x', 266) + " " + new string('a', 54)));
    }

    [Fact]
    public async Task RetryRefreshesOnlyTheFailedRowAndPreservesTheOtherRows()
    {
        var offline = true;
        using var handler = new Handler((request, _) => Task.FromResult(offline
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Catalog("probe", "1.0.0", "1.22.7")));
        using var modDb = new ModDb(handler);
        var dashboard = new UpdateDashboard(modDb, new TestClock());
        var inventory = InventoryFor([], [Mod("probe"), Mod("other")]);
        var cancel = TestContext.Current.CancellationToken;
        var failed = await dashboard.Refresh(inventory, cancel, "probe");
        Assert.Equal("Check failed", Row(failed, "probe").Status);
        Assert.Equal("Unchecked", Row(failed, "other").Status);
        offline = false;
        var retried = await dashboard.Refresh(inventory, cancel, "probe");
        Assert.Equal("Current", Row(retried, "probe").Status);
        Assert.Equal("Current", Row(dashboard.Snapshot(inventory), "probe").Status);
        Assert.Equal("Unchecked", Row(retried, "other").Status);
        Assert.DoesNotContain(retried, item => item.ReusedCheck);
        Assert.Equal(2, handler.Requests.Count);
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

        var first = Assert.Single(await dashboard.Refresh(inventory, cancel));
        offline = true;
        Assert.False(first.ReusedCheck);
        var reused = Assert.Single(await dashboard.Refresh(inventory, cancel));
        Assert.True(reused.ReusedCheck);
        Assert.Equal(first.CheckedAt, reused.CheckedAt);
        Assert.False(Assert.Single(dashboard.Snapshot(inventory)).ReusedCheck);
        Assert.Single(handler.Requests);
        clock.UtcNow += TimeSpan.FromSeconds(31);
        var stale = Assert.Single(await dashboard.Refresh(inventory, cancel));

        Assert.Equal("Current", stale.Status);
        Assert.Equal(first.CheckedAt, stale.CheckedAt);
        Assert.Equal("The last successful result is out of date.", stale.CheckDetail);
        Assert.True(stale.Stale);
        Assert.False(stale.ReusedCheck);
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

        var first = dashboard.Refresh(inventory, cancel);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancel);
        var second = dashboard.Refresh(inventory, cancel);
        release.SetResult();

        foreach (var rows in await Task.WhenAll(first, second))
            Assert.All(rows, row => Assert.Equal("Current", row.Status));
        Assert.Equal(8, handler.Requests.Count);
    }

    [Fact]
    public async Task InstalledReleaseUsesItsOwnDateAndChangelogEvenWhenThereIsAnUpdate()
    {
        using var handler = new Handler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/api/mod/probe" => Json("""
                {"mod":{"releases":[
                  {"modidstr":"probe","modversion":"2.0.0","releaseid":100,"fileid":200,"filename":"probe.zip",
                   "created":"2026-12-08 22:39:07","tags":["1.22.7"],"changelog":"Upcoming changes."},
                  {"modidstr":"probe","modversion":"1.0.0","releaseid":99,"fileid":199,"filename":"old.zip",
                   "created":"2026-11-27 23:59:59","tags":["1.22.7"],"changelog":"<p>Already installed.</p>"}
                ]}}
                """),
            "/api/v2/mods/install-information" => Json("""
                {"data":{"probe":{"fileName":"probe.zip","fileUrl":"/download/200/probe.zip"}}}
                """),
            _ => throw new InvalidOperationException("Out of scope")
        }));
        using var source = new ModDb(handler);
        var clock = new TestClock();
        var dashboard = new UpdateDashboard(source, clock);
        var inventory = InventoryFor(["pinned"], [Mod("probe"), Mod("pinned"), Mod("unseen")]);
        var initial = dashboard.Snapshot(inventory, queueDetails: true);
        Assert.True(Row(initial, "probe").DetailsPending);
        Assert.False(Row(initial, "pinned").DetailsPending);
        Assert.Empty(handler.Requests);
        var cancel = TestContext.Current.CancellationToken;
        var item = Assert.Single(await dashboard.Lookup(inventory, ["probe"], cancel));
        Assert.Equal(99, item.InstalledReleaseId);
        Assert.Equal("2026-11-27", item.Published);
        Assert.Equal("Already installed.", OperatorView.Notes(item));
        Assert.Equal(100, item.AvailableReleaseId);
        Assert.Equal("Upcoming changes.", item.ReleasePreview);
        Assert.Equal("1.0.0", item.Version);
        Assert.Equal("1.0.0  ·  Update 2.0.0", OperatorView.InstalledStatus(item));
        Assert.False(item.DetailsPending);
        Assert.True(OperatorView.HasUpdate(item));

        clock.UtcNow += TimeSpan.FromMinutes(2);
        Assert.False(Row(dashboard.Snapshot(inventory, true), "probe").DetailsPending);
        Assert.Empty(await dashboard.Lookup(inventory, ["notinstalled"], cancel));
        await dashboard.Lookup(inventory, ["probe"], cancel);
        Assert.Equal(2, handler.Requests.Count);
        clock.UtcNow += TimeSpan.FromMinutes(4);
        var pending = Row(dashboard.Snapshot(inventory, true), "probe");
        Assert.True(pending.DetailsPending);
        Assert.False(OperatorView.HasUpdate(pending));
        Assert.Equal("1.0.0", OperatorView.InstalledStatus(pending));
        Assert.Equal("Already installed.", OperatorView.Notes(pending));
        Assert.Empty(OperatorView.SuggestedUpdates([pending], new Dictionary<string, ChangeTarget>()));
    }

    [Fact]
    public async Task UnparseableDatesAndAmbiguousBuildsNeverBorrowNewerReleaseInformation()
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json("""
            {"mod":{"releases":[
              {"modidstr":"probe","modversion":"1.0.0","releaseid":1,"created":"yesterday","changelog":"A"},
              {"modidstr":"probe","modversion":"1.0.0+local","releaseid":2,"created":"2026-02-31","changelog":"B"}
            ]}}
            """)));
        using var source = new ModDb(handler);
        var list = await source.Releases("probe", "1.0.0", "1.22.7", TestContext.Current.CancellationToken);
        Assert.All(list.Catalog, item => Assert.Empty(item.Release.Published));
        Assert.Equal("A", UpdateDashboard.InstalledRelease(list.Catalog, "v1.0.0")?.Changelog);
        Assert.Null(UpdateDashboard.InstalledRelease(list.Catalog, "1.0.0+other"));
        Assert.Null(UpdateDashboard.InstalledRelease([.. list.Catalog, .. list.Catalog], "1.0.0"));
    }

    [Fact]
    public async Task RetryCanRecoverOneFailedLookupWithoutRefetchingTheInventory()
    {
        var offline = true;
        using var handler = new Handler((_, _) => Task.FromResult(offline
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Catalog("probe", "1.0.0", "1.22.7")));
        using var source = new ModDb(handler);
        var dashboard = new UpdateDashboard(source, new TestClock());
        var inventory = InventoryFor([], [Mod("probe"), Mod("other")]);
        var cancel = TestContext.Current.CancellationToken;
        var first = Assert.Single(await dashboard.Lookup(inventory, ["probe"], cancel));
        Assert.Equal("Check failed", first.Status);
        Assert.False(first.DetailsPending);
        offline = false;
        var second = Assert.Single(await dashboard.Lookup(inventory, ["probe"], cancel, retry: true));
        Assert.Equal("Current", second.Status);
        Assert.Equal("Release notes\n\nA fix", second.InstalledNotes);
        Assert.True(Row(dashboard.Snapshot(inventory, true), "other").DetailsPending);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task FailedCandidateLookupStillShowsTheFullInstalledChangelog()
    {
        var notes = new string('a', 2_300);
        using var handler = new Handler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/mod/probe" ? Json($$"""
            {"mod":{"releases":[
              {"modidstr":"probe","modversion":"2.0.0","releaseid":2,"fileid":10,"filename":"new.zip","tags":["1.22.7"]},
              {"modidstr":"probe","modversion":"1.0.0","releaseid":1,"fileid":9,"created":"2025-11-10","changelog":"{{notes}}"}
            ]} }
            """) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var source = new ModDb(handler);
        var result = Assert.Single(await new UpdateDashboard(source).Lookup(InventoryFor([], [Mod("probe")]),
            ["probe"], TestContext.Current.CancellationToken));
        Assert.Equal("2025-11-10", result.Published);
        Assert.Equal(notes, result.InstalledNotes);
        Assert.False(OperatorView.HasUpdate(result));
        Assert.Equal("Check failed", result.Status);
    }

    private static InstalledModEntry Row(InstalledModEntry[] rows, string id) => Assert.Single(rows, row => row.Id == id);

    private static Inventory InventoryFor(string[] pins, Installed[] mods) =>
        new(mods, [Root], [], pins, Path.GetDirectoryName(Root)!, "1.22.7", true, 0);

    private static Installed Mod(string id, string version = "1.0.0", string? file = null) =>
        new(id, id, version, "universal", Path.Combine(Root, file ?? id + ".zip"), [], true);

    private static HttpResponseMessage Catalog(string id, string version, string game) => Json(JsonSerializer.Serialize(new
    {
        mod = new
        {
            releases = new[] { new { modidstr = id, modversion = version, releaseid = 100, fileid = 200, filename = id + ".zip", tags = new[] { game }, changelog = "<p>Release notes</p><p>A fix</p>" } }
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
