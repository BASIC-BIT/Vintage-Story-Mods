namespace BasicModManager;

// Lives on the operator's game thread. Only completed, public discussions are retained.
// A four-entry limit alone would allow four unusually large comment logs to accumulate.
internal sealed class DiscussionCache(TimeProvider? clock = null)
{
    private sealed record Entry(Discussion Value, DateTimeOffset Expiry, long Size);
    private readonly Dictionary<string, Entry> saved = new(StringComparer.Ordinal);
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private const int MaxEntries = 4;
    private const int MaxCharacters = 2_000_000;

    internal Discussion? Get(string id)
    {
        if (!saved.TryGetValue(id, out var entry)) return null;
        if (entry.Expiry > time.GetUtcNow()) return entry.Value;
        saved.Remove(id);
        return null;
    }

    internal void Store(string id, Discussion value)
    {
        saved.Remove(id);
        if (value.Incomplete) return;
        var size = value.Comments.Sum(comment =>
            96L + comment.Author.Length + comment.Body.Length + comment.Date.Length + comment.ReplyTo.Length);
        if (size > MaxCharacters) return;
        while (saved.Count >= MaxEntries || saved.Values.Sum(entry => entry.Size) + size > MaxCharacters)
            saved.Remove(saved.MinBy(pair => pair.Value.Expiry).Key);
        saved[id] = new(value, time.GetUtcNow().AddMinutes(3), size);
    }

    internal void Clear() => saved.Clear();
}
