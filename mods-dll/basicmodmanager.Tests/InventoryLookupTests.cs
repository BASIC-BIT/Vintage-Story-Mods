using Xunit;

namespace BasicModManager.Tests;

public sealed class InventoryLookupTests
{
    private static InstalledModEntry Pending(string id) =>
        new() { Id = id, Name = id, Version = "1.0.0", Status = "Unchecked", DetailsPending = true };

    [Theory]
    [InlineData(1388, 916, 509, 279, false)]
    [InlineData(853, 480, 241, 61, false)]
    [InlineData(640, 740, 135, 191, true)]
    public void PausePanelDoesNotTouchTheGameMenu(int width, int height, int left, int top, bool above)
    {
        var panel = Assert.IsType<PausePanel>(PausePanel.Place(width, height, left, top, 370, 359));
        Assert.Equal(above, panel.Horizontal);
        Assert.True(panel.X >= 8 && panel.Y >= 8);
        Assert.True(panel.X + panel.Width <= width - 8 && panel.Y + panel.Height <= height - 8);
        Assert.True(panel.X >= left + 370 + 16 || panel.Y + panel.Height <= top - 16);
    }

    [Fact]
    public void NoSpaceLeavesTheShortcutInsteadOfCoveringGameButtons() =>
        Assert.Null(PausePanel.Place(412, 385, 21, 13, 370, 359));

    [Fact]
    public void LongInventoryPrioritizesSelectionThenVisibleRowsWithoutDuplicatingWork()
    {
        var rows = Enumerable.Range(0, 500).Select(i => Pending($"mod{i}")).ToArray();
        rows[340].DetailsPending = false;
        Assert.Equal(["mod31", "mod339", "mod341", "mod342"], InventoryLookup.Next(rows, "mod31", "", 339));
        Assert.Equal(["mod44", "mod440", "mod441", "mod442"], InventoryLookup.Next(rows, "mod44", "mod44", 0));
        Assert.Equal(["mod1", "mod0", "mod2", "mod3"], InventoryLookup.Next(rows, "mod1", "none", 0));
    }

    [Fact]
    public void OnlyTheCurrentBatchAndInstalledVersionCanReplaceARow()
    {
        var stream = new InventoryLookup();
        InstalledModEntry[] installed = [Pending("a"), Pending("b"), Pending("c")];
        var old = stream.Start(["a"], 0);
        Assert.True(old.Sequence < 0);
        stream.Reset();
        var next = stream.Start(["a", "b"], 1);
        var success = new InstalledModEntry { Id = "a", Version = "1.0.0", Status = "Current", InstalledNotes = "A" };
        Assert.False(stream.Complete(installed, old.Sequence, [success]));
        Assert.True(installed[0].DetailsPending);
        Assert.True(stream.Complete(installed, next.Sequence,
            [success, new() { Id = "b", Version = "3.0.0", Status = "Current" },
                new() { Id = "c", Version = "1.0.0", Status = "Current" }]));
        Assert.Equal("A", OperatorView.Notes(installed[0]));
        Assert.Equal("Check failed", installed[1].Status);
        Assert.True(installed[2].DetailsPending);
        Assert.False(stream.InFlight);
        Assert.False(stream.Complete(installed, next.Sequence, []));
    }

    [Fact]
    public void TimeoutKeepsReadOnlyNotesAndStopsOfferingTheCachedUpdate()
    {
        var stream = new InventoryLookup();
        InstalledModEntry[] rows = [new() { Id = "example", Version = "1.0.0", DetailsPending = true, Status = "Update available",
            AvailableVersion = "2.0.0", AvailableReleaseId = 8, InstalledNotes = "Saved", CheckedAt = "2026-11-10" }];
        var request = stream.Start(["example"], 100);
        Assert.False(stream.Expire(rows, 44_999));
        Assert.True(stream.Expire(rows, 45_100));
        Assert.False(stream.Expects(request.Sequence));
        Assert.True(rows[0].Stale);
        Assert.False(rows[0].DetailsPending);
        Assert.False(OperatorView.HasUpdate(rows[0]));
        Assert.Equal("Saved", OperatorView.Notes(rows[0]));
    }

    [Fact]
    public void BatchLimitsAreEnforcedBeforeLookup()
    {
        Assert.False(InventoryLookup.ValidBatch(null));
        Assert.False(InventoryLookup.ValidBatch([]));
        Assert.False(InventoryLookup.ValidBatch(["a", "a"]));
        Assert.False(InventoryLookup.ValidBatch(["a", "b", "c", "d", "e"]));
        Assert.False(InventoryLookup.ValidBatch(["not/a/mod"]));
        Assert.True(InventoryLookup.ValidBatch(["a", "b", "c", "d"]));
    }

    [Fact]
    public void AddingAdvisoriesNeverChangesTheUnderlyingDependencyReport()
    {
        var original = new UpdatePresentation { ConflictCount = 1, Details = "A requires B." };
        var row = Pending("abc");
        row.GameAdvisory = "Older game tag";
        Assert.Same(original, Compatibility.WithAdvisories(original, [row]));
        row.DetailsPending = false;
        var rendered = Compatibility.WithAdvisories(original, [row]);
        Assert.Equal(1, rendered.ConflictCount);
        Assert.Equal(1, rendered.AdvisoryCount);
        Assert.Contains("Older game tag", rendered.Details);
        Assert.Equal("A requires B.", original.Details);
        Assert.Equal(rendered.Details, Compatibility.WithAdvisories(original, [row]).Details);
    }

    private static Inventory Scanned() => new([], [], [], [], "data", "1.22.7", true, 0);

    [Fact]
    public void AScanThatStartedBeforeAnInvalidationIsNotCached()
    {
        var cache = new InventoryCache();
        var (_, started) = cache.Read();
        cache.Invalidate();
        cache.Store(started, Scanned());
        Assert.Null(cache.Read().Value);
    }

    [Fact]
    public void AScanWithNoInvalidationSinceIsCachedUntilTheNextOne()
    {
        var cache = new InventoryCache();
        var scanned = Scanned();
        cache.Store(cache.Read().Generation, scanned);
        Assert.Same(scanned, cache.Read().Value);
        cache.Invalidate();
        Assert.Null(cache.Read().Value);
    }
}
