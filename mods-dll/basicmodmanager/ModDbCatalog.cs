using System.Globalization;
using System.Text.Json;

namespace BasicModManager;

internal enum CatalogSort { RecentlyUpdated, Newest, Downloads, Follows, Trending, Comments, Name }

internal sealed record ModDbTag(int Id, string Name);
internal sealed record ModDbEntry(string Id, int ModId, string Name, string Author, string Summary, string Side,
    string[] Tags, string? LogoUrl, string PublicUrl, int Downloads, int Follows, int Comments, int Trending,
    string LastReleased, string Category, string[] Aliases)
{
    // A website-only card can be viewed while its API listing is unavailable.
    internal string ListingKey => ModId > 0 ? ModId.ToString(CultureInfo.InvariantCulture) : PublicUrl;
}
internal sealed record ModDbCatalogPage(ModDbEntry[] Mods, int Page, int Total, bool HasMore, bool Truncated,
    string NextCursor = "");
internal sealed record ModDbDetail(string Name, string Author, string Description, string Side, string[] Tags,
    string? LogoUrl, string[] ImageUrls, string PublicUrl, int Downloads, int Follows, int Comments);

internal sealed partial class ModDb
{
    internal const int CatalogPageSize = 12;
    private const int CatalogResultLimit = 16384;
    internal const int CatalogQueryLimit = 120;
    internal const int CatalogTagLimit = 8;
    internal const int CatalogVersionLimit = 8;

    // The service serializes browse requests. A continuation belongs to one specific set of
    // filters and results. Only the server ever forwards a cursor to the website.
    private sealed class SearchRun(string key)
    {
        public readonly string Key = key;
        public readonly List<ModDbCatalogPage> Pages = [];
        public readonly HashSet<string> Seen = [];
        public readonly Queue<ModDbEntry> Pending = [];
        public DateTimeOffset Expiry;
        public string Cursor = "";
        public int ApiLimit;
        public AlternateSearch? Alternate;
        public bool More = true;
        public bool Truncated;
    }

    private readonly List<SearchRun> searches = [];
    private readonly Dictionary<string, (DateTimeOffset Expiry, ModDbEntry Entry)> metadata =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, (DateTimeOffset Expiry, string? Url)> extraArtwork = [];
    private (DateTimeOffset Expiry, ModDbTag[] Values) tagsCache;
    private (DateTimeOffset Expiry, string[] Values) versionsCache;

    internal static bool ValidSearch(UpdateRequest query) =>
        query.SearchText is { Length: <= CatalogQueryLimit } && !query.SearchText.Any(char.IsControl)
        && query.Sort is { Length: <= 32 } && query.TagId >= 0
        && query.TagIds is { Length: <= CatalogTagLimit } && query.TagIds.All(id => id > 0)
        && query.Page is >= 0 and <= (CatalogResultLimit + CatalogPageSize - 1) / CatalogPageSize
        && query.Side is "" or "both" or "server" or "client"
        && query.Category is "" or "m" or "e" or "o" or "s" or "c" or "d" or "v"
        && query.Contributor is { Length: <= 64 } && !query.Contributor.Any(char.IsControl)
        && query.GameVersions is { Length: <= CatalogVersionLimit }
        && query.GameVersions.All(tag => tag is { Length: > 0 and <= 48 } && tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
        && query.Cursor is { Length: <= 1024 };

    internal async Task<ModDbCatalogPage> Search(UpdateRequest query, string game, CancellationToken cancel)
    {
        if (!ValidSearch(query)) throw new ArgumentException("Invalid ModDB catalog query.");
        var text = query.SearchText.Trim();
        var sort = Enum.TryParse<CatalogSort>(query.Sort, out var parsed) && Enum.IsDefined(parsed)
            ? parsed : CatalogSort.RecentlyUpdated;
        var page = Math.Max(0, query.Page - 1);
        string[] versions = query.GameVersions.Length > 0 ? query.GameVersions.Distinct().Order().ToArray()
            : query.AllGameVersions ? [] : [game.TrimStart('v')];
        if (versions.Length > 0)
        {
            var names = await GameVersions(cancel);
            if (!(versions.Length == 1 && versions[0] == GameFamily(game))
                && !versions.All(name => names.Contains(name, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("ModDB has no tag for this game version. Choose another version or browse all.");
        }
        var tagIds = query.TagIds.Append(query.TagId).Where(id => id > 0).Distinct().Order().ToArray();
        if (tagIds.Length > CatalogTagLimit) throw new ArgumentException("Too many ModDB tags.");
        var key = JsonSerializer.Serialize(new
        {
            Term = text.ToLowerInvariant(), sort, versions, tagIds, query.Ascending, query.Side, query.Category,
            Contributor = query.Contributor.Trim()
        });
        var now = DateTimeOffset.UtcNow;
        foreach (var path in metadata.Where(item => item.Value.Expiry <= now).Select(item => item.Key).ToArray())
            metadata.Remove(path);
        searches.RemoveAll(run => run.Expiry <= now);
        var run = searches.Find(item => item.Key == key) ?? new SearchRun(key);
        if (page > run.Pages.Count || (page == 0 ? query.Cursor.Length != 0 :
            !run.Pages[page - 1].HasMore || query.Cursor != run.Pages[page - 1].NextCursor))
            throw new InvalidOperationException("These results have expired. Search again to start at the first page.");
        if (page < run.Pages.Count) return run.Pages[page];

        var tags = tagIds.Length == 0 ? [] : (await Tags(cancel)).Where(tag => tagIds.Contains(tag.Id))
            .Select(tag => tag.Name).ToArray();
        if (tags.Length != tagIds.Length) throw new InvalidOperationException("A selected ModDB tag is no longer available.");
        if (run.More && run.Pending.Count < CatalogPageSize)
        {
            var batch = sort == CatalogSort.Follows
                ? await FollowsPage(query, run, versions, tagIds, tags, cancel)
                : await ListingPage(query, run, versions, tagIds, tags, sort, cancel);
            cancel.ThrowIfCancellationRequested();
            foreach (var item in batch.Entries)
                if (run.Seen.Add(item.ListingKey)) run.Pending.Enqueue(item);
            run.Cursor = batch.Next;
            run.ApiLimit = batch.ApiLimit;
            run.Alternate = batch.Alternate;
            run.More = batch.More;
            run.Truncated = batch.Truncated;
        }
        var rows = run.Pending.Take(CatalogPageSize).ToArray();
        foreach (var _ in rows) run.Pending.Dequeue();
        var more = run.More || run.Pending.Count > 0;
        // ModDB may return a continuation for an exactly full last page, or the only
        // matches on that page may have been promoted to the first page already.
        if (!more && rows.Length == 0 && page > 0)
        {
            var last = run.Pages[^1];
            return run.Pages[^1] = last with { HasMore = false, Total = KnownTotal(last.Page), NextCursor = "" };
        }

        // A sparse filtered page cannot be numbered by dividing the match count by 12.
        int KnownTotal(int number) => run.More || number > 0 && run.Seen.Count <= number * CatalogPageSize
            ? -1 : run.Seen.Count;
        var result = new ModDbCatalogPage(rows, page, KnownTotal(page), more, run.Truncated,
            more ? Guid.NewGuid().ToString("N") : "");
        run.Pages.Add(result);
        run.Expiry = DateTimeOffset.UtcNow.AddMinutes(3);
        searches.Remove(run);
        while (searches.Count > 0 && (searches.Count >= 8 || searches.Sum(s => s.Seen.Count) + run.Seen.Count > 4096))
            searches.RemoveAt(0);
        searches.Add(run);
        return result;
    }

    private sealed record Batch(ModDbEntry[] Entries, bool More, string Next = "", int ApiLimit = 0,
        bool Truncated = false, AlternateSearch? Alternate = null);

    private static bool MatchesFilters(ModDbEntry item, UpdateRequest query, string[] tags) =>
        (query.Side.Length == 0 || query.Side == item.Side)
        && (query.Category.Length == 0 || query.Category == item.Category)
        && (tags.Length == 0 || item.Tags.Intersect(tags, StringComparer.OrdinalIgnoreCase).Any());

    private static string ApiFilters(string[] versions, int[] tags, string text) =>
        VersionQuery(versions) + (tags.Length == 1 ? $"&tagids%5B%5D={tags[0]}" : "")
        + (text.Length > 0 ? "&text=" + Uri.EscapeDataString(text) : "");

    // The website has no follows sort and v1 has no offset. Only request a longer prefix
    // when the operator moves past the cached matches. Never let a page number set the limit.
    private async Task<Batch> FollowsPage(UpdateRequest query, SearchRun run, string[] versions,
        int[] tagIds, string[] tags, CancellationToken cancel)
    {
        if (query.Category is "c" or "d" or "v" or "s" || query.Contributor.Trim().Length > 0)
            throw new InvalidOperationException("Choose a different sort for contributor or file type searches.");
        var limit = run.ApiLimit == 0 ? CatalogPageSize + 1 : Math.Min(CatalogResultLimit + 1, 2 * run.ApiLimit - 1);
        var filter = ApiFilters(versions, tagIds, query.SearchText.Trim());
        var (entries, full) = await ReadCatalogRows(limit, CatalogSort.Follows, query.Ascending, filter, cancel);
        var rows = entries.Take(full ? limit - 1 : limit).Where(entry => MatchesFilters(entry, query, tags)).ToArray();
        return new(rows, full && limit <= CatalogResultLimit, ApiLimit: limit, Truncated: full && limit > CatalogResultLimit);
    }

    internal static string GameFamily(string version)
    {
        var parts = version.TrimStart('v').Split('.');
        return parts.Length >= 3 && parts[0].All(char.IsAsciiDigit) && parts[1].All(char.IsAsciiDigit)
            ? $"{parts[0]}.{parts[1]}" : "";
    }

    private static string VersionQuery(string[] versions) => versions.Length switch
    {
        0 => "",
        1 when versions[0].Count(c => c == '.') == 1 => "&gameversion=" + versions[0],
        // v1's singular 'gameversion' includes the entire major.minor line. gv means exact patch.
        1 => "&gv=" + Uri.EscapeDataString(versions[0]),
        _ => string.Concat(versions.Select(name => "&gameversions%5B%5D=" + Uri.EscapeDataString(name)))
    };

    private async Task<(ModDbEntry[] Entries, bool Full)> ReadCatalogRows(int limit, CatalogSort sort,
        bool ascending, string filter, CancellationToken cancel)
    {
        var order = sort switch
        {
            CatalogSort.Downloads => "downloads",
            CatalogSort.Comments => "comments",
            CatalogSort.Trending => "trendingpoints",
            CatalogSort.Follows => "follows",
            CatalogSort.Newest => "asset.created",
            _ => "lastreleased"
        };
        var direction = ascending ? "asc" : "desc";
        var path = $"api/mods?limit={limit}&orderby={order}&orderdirection={direction}{filter}";
        using var doc = await GetJson(new Uri(Site, path), cancel, limit <= 64 ? 512 * 1024 : MetadataLimit);
        var rows = CatalogRows(doc, "mods");
        var entries = rows.EnumerateArray().Take(limit).Select(row => ReadEntry(row))
            .OfType<ModDbEntry>().DistinctBy(entry => entry.ModId).ToArray();
        return (entries, rows.GetArrayLength() >= limit);
    }

    private static ModDbEntry? ReadEntry(JsonElement row, string? exactId = null)
    {
        var modId = Integer(row, "modid");
        var assetId = Integer(row, "assetid");
        var name = Literal(Text(row, "name"), 140);
        if (modId <= 0 || assetId <= 0 || name.Length == 0) return null;
        var category = Text(row, "type") switch { "externaltool" => "e", "other" => "o", _ => "m" };
        string[] aliases = category != "m" ? [] : exactId is not null ? [exactId]
            : Property(row, "modidstrs", JsonValueKind.Array, out var ids)
            ? ids.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.String)
                .Select(entry => entry.GetString()!).Where(ValidId).Distinct().Take(32).ToArray() : [];
        var key = aliases.FirstOrDefault() ?? $"@{assetId}";
        var summary = exactId is null ? Text(row, "summary") : PlainText(Text(row, "text")).Replace("\n\n", " ");
        return new(key, modId, name, Literal(Text(row, "author"), 100),
            Literal(summary, 240), Literal(Text(row, "side"), 24), ReadTags(row),
            MediaUrl(Text(row, "logo")) ?? CardLogo(row), PublicUrl(row, assetId), Math.Max(0, Integer(row, "downloads")),
            Integer(row, "follows"), Integer(row, "comments"), Integer(row, "trendingpoints"),
            Literal(Text(row, "lastreleased"), 32), category, aliases);
    }

    internal async Task<ModDbTag[]> Tags(CancellationToken cancel)
    {
        if (tagsCache.Expiry > DateTimeOffset.UtcNow) return tagsCache.Values;
        using var doc = await GetJson(new Uri(Site, "api/tags"), cancel);
        var tags = CatalogRows(doc, "tags").EnumerateArray()
            .Select(row => new ModDbTag(Integer(row, "tagid"), Literal(Text(row, "name"), 60)))
            .Where(tag => tag.Id > 0 && tag.Name.Length > 0)
            .DistinctBy(tag => tag.Id).OrderBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase).Take(512).ToArray();
        tagsCache = (DateTimeOffset.UtcNow.AddMinutes(30), tags);
        return tags;
    }

    internal async Task<ModDbDetail?> Details(string id, CancellationToken cancel)
    {
        if (!ValidId(id)) return null;
        using var doc = await GetJson(new Uri(Site, $"api/mod/{id}"), cancel);
        if (doc is null || StatusCode(doc.RootElement) == 404) return null;
        if (!Property(doc.RootElement, "mod", JsonValueKind.Object, out var row)
            || Integer(row, "assetid") is not (> 0) || Text(row, "name") is null)
            throw new IOException("ModDB returned invalid mod details.");

        return new ModDbDetail(Literal(Text(row, "name"), 140), Literal(Text(row, "author"), 100),
            PlainText(Text(row, "text")), Literal(Text(row, "side"), 24), ReadTags(row),
            CardLogo(row), Screenshots(row).Distinct().Take(32).ToArray(), PublicUrl(row, Integer(row, "assetid")),
            Integer(row, "downloads"), Integer(row, "follows"), Integer(row, "comments"));
    }

    private static string? CardLogo(JsonElement row) =>
        MediaUrl(Text(row, "logofiledb")) ?? MediaUrl(Text(row, "logofile"));

    private static IEnumerable<string> Screenshots(JsonElement row, bool thumbnail = false) =>
        Property(row, "screenshots", JsonValueKind.Array, out var gallery)
            ? gallery.EnumerateArray().Select(image => MediaUrl(Text(image, thumbnail ? "thumbnailfilename" : "mainfile"))
                ?? MediaUrl(Text(image, thumbnail ? "mainfile" : "thumbnailfilename"))).OfType<string>()
            : [];

    // /api/mods omits the card logo and screenshots. Fill only missing art on the visible page.
    // A slow or malformed detail response must not turn a successful search into a failed search.
    internal async Task<ModDbEntry[]> WithArtwork(ModDbEntry[] page, CancellationToken cancel)
    {
        var now = DateTimeOffset.UtcNow;
        if (extraArtwork.Count > 256) extraArtwork.Clear();
        var missing = page.Take(CatalogPageSize).Where(item => item.ModId > 0 && item.LogoUrl is null).Select(item => item.ModId)
            .Distinct().Where(id => !extraArtwork.TryGetValue(id, out var found) || found.Expiry <= now);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        foreach (var batch in missing.Chunk(3))
        {
            if (budget.IsCancellationRequested) break;
            foreach (var item in await Task.WhenAll(batch.Select(Fetch)))
                if (item.Id > 0) extraArtwork[item.Id] = (now.AddMinutes(3), item.Url);
        }
        cancel.ThrowIfCancellationRequested();
        return page.Select(item => item.LogoUrl is null && extraArtwork.TryGetValue(item.ModId, out var found)
            && found.Expiry > now ? item with { LogoUrl = found.Url } : item).ToArray();

        async Task<(int Id, string? Url)> Fetch(int id)
        {
            try
            {
                var uri = new Uri(Site, "api/mod/" + id.ToString(CultureInfo.InvariantCulture));
                using var doc = await GetJson(uri, budget.Token, 1024 * 1024);
                if (doc is not null && Property(doc.RootElement, "mod", JsonValueKind.Object, out var row)
                    && Integer(row, "modid") == id)
                    return (id, CardLogo(row) ?? Screenshots(row, thumbnail: true).FirstOrDefault());
            }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
            {
                // Leave the package icon in place. Failed lookups can be retried on the next search.
            }
            return default;
        }
    }

    internal async Task<string[]> GameVersions(CancellationToken cancel)
    {
        if (versionsCache.Expiry > DateTimeOffset.UtcNow) return versionsCache.Values;
        using var doc = await GetJson(new Uri(Site, "api/gameversions"), cancel);
        var versions = CatalogRows(doc, "gameversions").EnumerateArray().Select(row => Text(row, "name"))
            .OfType<string>().Where(name => name.Length is > 0 and <= 48 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            .Distinct().Reverse().Take(512).ToArray();
        versionsCache = (DateTimeOffset.UtcNow.AddMinutes(30), versions);
        return versions;
    }

    private static JsonElement CatalogRows(JsonDocument? doc, string name)
    {
        if (doc is null || StatusCode(doc.RootElement) != 200
            || !Property(doc.RootElement, name, JsonValueKind.Array, out var rows))
            throw new IOException("ModDB returned an invalid catalog response.");
        return rows;
    }

    private static int StatusCode(JsonElement row) =>
        int.TryParse(Text(row, "statuscode"), NumberStyles.None, CultureInfo.InvariantCulture, out var status)
            ? status : Integer(row, "statuscode");

    private static int Integer(JsonElement row, string field) =>
        Property(row, field, JsonValueKind.Number, out var value) && value.TryGetInt32(out var number) ? number : 0;

    private static string[] ReadTags(JsonElement row) => Property(row, "tags", JsonValueKind.Array, out var tags)
        ? tags.EnumerateArray().Where(tag => tag.ValueKind == JsonValueKind.String)
            .Select(tag => Literal(tag.GetString(), 60)).Where(tag => tag.Length > 0).Distinct().Take(24).ToArray()
        : [];

    private static string Literal(string? text, int limit)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return string.Concat(text.Take(limit).Where(c => !char.IsControl(c))).Trim();
    }

    private static string? MediaUrl(string? value) => ImageUri(value)?.AbsoluteUri;

    internal static Uri? ImageUri(string? value)
    {
        if (value is not { Length: > 0 and <= 1024 } || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !(ValidHost(uri, Site.Host) || ValidHost(uri, DownloadHost))) return null;
        return Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif"
            ? uri : null;
    }

    private static string PublicUrl(JsonElement row, int assetId)
    {
        var alias = Text(row, "urlalias");
        var path = alias is { Length: > 0 and <= 100 }
            && alias.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? alias : $"show/mod/{assetId.ToString(CultureInfo.InvariantCulture)}";
        return new Uri(Site, path).AbsoluteUri;
    }
}
