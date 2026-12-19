using System.Runtime.CompilerServices;

namespace BasicModManager;

// Edits the game's live disabled list on its main thread and saves it once if it changed.
// Null means access ended before the edit. A missing editor means this game hides the list.
internal delegate Task<bool?> DisabledListEditor(Func<List<string>, bool> edit);

// The game's own entries: "id@version" disables one ZIP, a bare "id" every copy. Matching is ordinal, like the loader.
internal static class DisabledList
{
    internal static bool Disables(IEnumerable<string> entries, string id, string version) =>
        entries.Any(key => key == id || key == $"{id}@{version}");

    // A version a disable request may name. Rows offer Disable only for one.
    internal static bool Nameable(string? version) => version is { Length: > 0 and <= 80 } && !version.Contains('@');

    internal static bool Mentions(IEnumerable<string> entries, string id) => entries.Any(key => Matches(key, id));

    internal static bool Disable(List<string> entries, string id, string version)
    {
        if (Disables(entries, id, version)) return false;
        entries.Add($"{id}@{version}");
        return true;
    }

    // Stale entries for versions no longer installed go too.
    internal static bool Enable(List<string> entries, string id) => entries.RemoveAll(key => Matches(key, id)) > 0;

    // Runs on the game's main thread, right after the access check.
    internal static bool? Apply(Func<bool> allowed, Func<List<string>?> read, Action<List<string>> save,
        Func<List<string>, bool> edit)
    {
        if (!allowed()) return null;
        var entries = read() ?? [];
        if (!edit(entries)) return false;
        save(entries);
        return true;
    }

    // What a wait that gave up reports. A list edit withdrew its only change. A permission check
    // inside a file change can't say that, because downloads and journal writes may have happened.
    internal const string EditBusy = "The server was busy, so nothing was changed. Try again.";
    internal const string PermissionBusy = "The server didn’t confirm permission in time.";

    // Queues work for the game thread and waits a bounded time. Exactly one side claims the work:
    // once the wait gives up, the queued work never runs, and work that has started is always awaited.
    internal static async Task<T> OnGameThread<T>(Action<Action> enqueue, Func<T> work, TimeSpan wait, string busy)
    {
        var claim = new StrongBox<int>(); // 0 queued, 1 started, 2 abandoned
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        enqueue(() =>
        {
            if (Interlocked.CompareExchange(ref claim.Value, 1, 0) != 0) return;
            try { completion.TrySetResult(work()); }
            catch (Exception error) { completion.TrySetException(error); }
        });
        using var timer = new CancellationTokenSource(wait);
        if (await Task.WhenAny(completion.Task, Task.Delay(Timeout.Infinite, timer.Token)) != completion.Task
            && Interlocked.CompareExchange(ref claim.Value, 2, 0) == 0)
            throw new TimeoutException(busy);
        return await completion.Task;
    }

    private static bool Matches(string? key, string id) =>
        key is not null && (key == id || key.StartsWith(id + "@", StringComparison.Ordinal));
}
