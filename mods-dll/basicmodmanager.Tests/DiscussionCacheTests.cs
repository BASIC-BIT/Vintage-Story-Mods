using Xunit;

namespace BasicModManager.Tests;

public sealed class DiscussionCacheTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static Discussion Sample(int length = 4) =>
        new([new(1, "Author", "", new string('x', length)), new(2, "Reader", "", "OK", 1, "Author", 1)], "");

    [Fact]
    public void ReopeningKeepsTheReplyTreeButDoesNotExtendTheExpiry()
    {
        var clock = new Clock();
        var cache = new DiscussionCache(clock);
        var discussion = Sample();
        cache.Store("one", discussion);
        clock.Now = clock.Now.AddMinutes(2);
        Assert.Same(discussion, cache.Get("one"));
        Assert.Null(cache.Get("two"));
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Null(cache.Get("one"));
    }

    [Fact]
    public void ARefreshReplacesEarlierResultsAndClearingDropsAllDiscussionState()
    {
        var cache = new DiscussionCache();
        var updated = new Discussion([], "");
        cache.Store("one", Sample());
        cache.Store("one", updated);
        Assert.Same(updated, cache.Get("one"));
        cache.Store("one", Sample() with { Incomplete = true });
        Assert.Null(cache.Get("one"));
        cache.Store("two", Sample());
        cache.Clear();
        Assert.Null(cache.Get("two"));
    }

    [Fact]
    public void EntryCountAndAggregateTextLimitMemoryAndOversizeReadsAreNotRetained()
    {
        var clock = new Clock();
        var cache = new DiscussionCache(clock);
        for (var n = 0; n < 5; n++)
        {
            cache.Store(n.ToString(), Sample());
            clock.Now = clock.Now.AddSeconds(1);
        }
        Assert.Null(cache.Get("0"));
        Assert.NotNull(cache.Get("1"));
        cache.Store("large", Sample(1_100_000));
        cache.Store("second", Sample(1_100_000));
        Assert.Null(cache.Get("large"));
        Assert.NotNull(cache.Get("second"));
        cache.Store("huge", Sample(2_000_000));
        Assert.Null(cache.Get("huge"));
        Assert.NotNull(cache.Get("second"));
    }
}
