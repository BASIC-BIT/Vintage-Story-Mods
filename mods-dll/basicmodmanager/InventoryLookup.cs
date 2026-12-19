namespace BasicModManager;

// This is a read-only stream. Its negative sequence numbers can never finish an interactive
// request, reopen a dialog or overwrite a user's release choice.
internal sealed class InventoryLookup
{
    internal const int BatchSize = 4;
    private int sequence;
    private string[] requested = [];
    private long deadline;

    internal static bool ValidBatch(string[]? ids) => ids is { Length: > 0 and <= BatchSize }
        && ids.All(id => id is not null && ModDb.ValidId(id))
        && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;

    internal static string[] Next(InstalledModEntry[] installed, string selected, string search, int firstVisible)
    {
        var matching = OperatorView.Filter(installed, search, false);
        return installed.Where(item => item.Id == selected)
            .Concat(matching.Skip(Math.Max(0, firstVisible))).Concat(matching).Concat(installed)
            .Where(item => item.DetailsPending)
            .Select(item => item.Id).Distinct(StringComparer.Ordinal).Take(BatchSize).ToArray();
    }

    internal bool InFlight => requested.Length != 0;
    internal bool Expects(int number) => InFlight && sequence == number;

    internal UpdateRequest Start(string[] ids, long now)
    {
        if (InFlight || !ValidBatch(ids)) throw new InvalidOperationException("Invalid metadata request.");
        requested = ids;
        deadline = now + 45_000;
        return new UpdateRequest { Action = "metadata", Sequence = --sequence, LookupIds = ids };
    }

    internal bool Expire(InstalledModEntry[] installed, long now) =>
        InFlight && now >= deadline && Complete(installed, sequence, []);

    internal void Reset() => requested = [];

    internal bool Complete(InstalledModEntry[] installed, int number, InstalledModEntry[] received)
    {
        if (!Expects(number)) return false;
        for (var i = 0; i < installed.Length; i++)
        {
            var item = installed[i];
            if (!item.DetailsPending || !requested.Contains(item.Id)) continue;
            var incoming = received.FirstOrDefault(row => row.Id == item.Id && row.Version == item.Version);
            if (incoming is not null && !OperatorView.Unchecked(incoming) && !incoming.DetailsPending)
            {
                installed[i] = incoming;
                continue;
            }
            item.DetailsPending = false;
            item.Stale = item.CheckedAt.Length > 0;
            if (!item.Stale) item.Status = "Check failed";
            item.CheckDetail = "Couldn’t load release information from ModDB.";
        }
        Reset();
        return true;
    }
}
