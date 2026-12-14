using System.Globalization;
using System.Text.Json;

namespace ModDbUpdater;

internal enum CatalogSort { RecentlyUpdated, Newest, Downloads, Follows, Trending, Comments, Name }

internal sealed record ModDbTag(int Id, string Name);
internal sealed record ModDbEntry(string Id, int ModId, string Name, string Author, string Summary, string Side,
    string[] Tags, string? LogoUrl, string PublicUrl, int Downloads, int Follows, int Comments, int Trending,
    string LastReleased, string Category, string[] Aliases);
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

    // Browsing runs under the updater service's request lock. The caches contain public metadata
    // only. Review and download always fetch a fresh release and never authorize from an index.
    private sealed record Index(string Key, DateTimeOffset Expiry, ModDbEntry[] Entries, bool Truncated);
    private readonly List<Index> indexes = [];
    private readonly Dictionary<int, (DateTimeOffset Expiry, string? Url)> extraArtwork = [];
    private (DateTimeOffset Expiry, ModDbTag[] Values) tagsCache;
    private (DateTimeOffset Expiry, string[] Values) versionsCache;
    private (string Key, DateTimeOffset Expiry, HashSet<int> Ids) textMatches;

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
        var filter = VersionQuery(versions);
        var index = await CatalogIndex(filter, cancel);
        var tagIds = query.TagIds.Append(query.TagId).Where(id => id > 0).Distinct().ToArray();
        if (tagIds.Length > CatalogTagLimit) throw new ArgumentException("Too many ModDB tags.");
        if (query.Category is "c" or "d" or "v" or "s" || query.Contributor.Trim().Length > 0)
            return await ListingPage(query, versions, tagIds, sort, index.Entries, cancel);

        IEnumerable<ModDbEntry> rows = index.Entries;
        if (query.Side.Length > 0) rows = rows.Where(item => item.Side == query.Side);
        if (query.Category.Length > 0) rows = rows.Where(item => item.Category == query.Category);
        if (tagIds.Length > 0)
        {
            var tags = (await Tags(cancel)).Where(tag => tagIds.Contains(tag.Id)).Select(tag => tag.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (tags.Count != tagIds.Length) throw new InvalidOperationException("A selected ModDB tag is no longer available.");
            rows = rows.Where(item => item.Tags.Any(tags.Contains));
        }
        if (text.Length > 0)
        {
            var matches = await DescriptionMatches(filter, text, cancel);
            bool Contains(string value) => value.Contains(text, StringComparison.OrdinalIgnoreCase);
            rows = rows.Where(item => matches.Contains(item.ModId) || Contains(item.Name) || Contains(item.Summary)
                || item.Aliases.Any(Contains) || Contains(item.Author) || item.Tags.Any(Contains))
                .Select(item => item.Aliases.FirstOrDefault(alias => alias.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } id
                    ? item with { Id = id } : item);
        }

        var ascending = query.Ascending;
        IEnumerable<ModDbEntry> Order<TKey>(Func<ModDbEntry, TKey> key, IComparer<TKey>? comparer = null) =>
            ascending ? rows.OrderBy(key, comparer) : rows.OrderByDescending(key, comparer);
        IEnumerable<ModDbEntry> ordered = sort switch
        {
            CatalogSort.Name => Order(item => item.Name, StringComparer.OrdinalIgnoreCase),
            CatalogSort.Downloads => Order(item => item.Downloads),
            CatalogSort.Follows => Order(item => item.Follows),
            CatalogSort.Comments => Order(item => item.Comments),
            CatalogSort.Trending => Order(item => item.Trending),
            CatalogSort.Newest => ascending ? rows.Reverse() : rows,
            _ => Order(item => item.LastReleased, StringComparer.Ordinal)
        };
        if (sort == CatalogSort.RecentlyUpdated && text.Length > 0 && !ascending)
            ordered = ordered.OrderByDescending(item => item.Id.Equals(text, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(item => item.Name.Equals(text, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(item => item.Name.Contains(text, StringComparison.OrdinalIgnoreCase));

        var results = ordered.ToArray();
        var slice = results.Skip(page * CatalogPageSize).Take(CatalogPageSize).ToArray();
        return new(slice, page, results.Length, (page + 1) * CatalogPageSize < results.Length, index.Truncated);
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

    private async Task<Index> CatalogIndex(string filter, CancellationToken cancel)
    {
        indexes.RemoveAll(index => index.Expiry <= DateTimeOffset.UtcNow);
        if (indexes.FirstOrDefault(index => index.Key == filter) is { } cached) return cached;
        // v1 ignores offset. Index one bounded response and slice it locally, one row per listing.
        var url = $"api/mods?limit={CatalogResultLimit + 1}&orderby=asset.created&orderdirection=desc{filter}";
        using var doc = await GetJson(new Uri(Site, url), cancel);
        var rows = CatalogRows(doc, "mods");
        var entries = new List<ModDbEntry>();
        var seen = new HashSet<int>();
        foreach (var row in rows.EnumerateArray().Take(CatalogResultLimit))
        {
            var modId = Integer(row, "modid");
            var assetId = Integer(row, "assetid");
            var name = Literal(Text(row, "name"), 140);
            if (modId <= 0 || assetId <= 0 || name.Length == 0 || !seen.Add(modId)) continue;
            var category = Text(row, "type") switch { "externaltool" => "e", "other" => "o", _ => "m" };
            var aliases = category == "m" && Property(row, "modidstrs", JsonValueKind.Array, out var ids)
                ? ids.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.String)
                    .Select(entry => entry.GetString()!).Where(ValidId).Distinct().Take(32).ToArray() : [];
            // Listings without a server mod ID (tools, resources) can be viewed, never installed.
            var key = aliases.FirstOrDefault() ?? $"@{assetId}";
            entries.Add(new(key, modId, name, Literal(Text(row, "author"), 100),
                Literal(Text(row, "summary"), 240), Literal(Text(row, "side"), 24), ReadTags(row),
                MediaUrl(Text(row, "logo")), PublicUrl(row, assetId), Math.Max(0, Integer(row, "downloads")),
                Integer(row, "follows"), Integer(row, "comments"), Integer(row, "trendingpoints"),
                Literal(Text(row, "lastreleased"), 32), category, aliases));
        }

        var result = new Index(filter, DateTimeOffset.UtcNow.AddMinutes(3), entries.ToArray(),
            rows.GetArrayLength() > CatalogResultLimit);
        if (indexes.Count >= 3) indexes.RemoveAt(0);
        indexes.Add(result);
        return result;
    }

    private async Task<HashSet<int>> DescriptionMatches(string filter, string text, CancellationToken cancel)
    {
        var key = filter + "&text=" + Uri.EscapeDataString(text);
        if (textMatches.Key == key && textMatches.Expiry > DateTimeOffset.UtcNow) return textMatches.Ids;
        using var doc = await GetJson(new Uri(Site, $"api/mods?limit={CatalogResultLimit + 1}{key}"), cancel);
        var matches = CatalogRows(doc, "mods").EnumerateArray().Take(CatalogResultLimit)
            .Select(row => Integer(row, "modid")).ToHashSet();
        textMatches = (key, DateTimeOffset.UtcNow.AddMinutes(3), matches);
        return matches;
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

    private static IEnumerable<string> Screenshots(JsonElement row) =>
        Property(row, "screenshots", JsonValueKind.Array, out var gallery)
            ? gallery.EnumerateArray().Select(image => MediaUrl(Text(image, "mainfile"))
                ?? MediaUrl(Text(image, "thumbnailfilename"))).OfType<string>()
            : [];

    // /api/mods omits the card logo and screenshots. Fill only missing art on the visible page.
    // A slow or malformed detail response must not turn a successful search into a failed search.
    internal async Task<ModDbEntry[]> WithArtwork(ModDbEntry[] page, CancellationToken cancel)
    {
        var now = DateTimeOffset.UtcNow;
        if (extraArtwork.Count > 256) extraArtwork.Clear();
        var missing = page.Take(CatalogPageSize).Where(item => item.LogoUrl is null).Select(item => item.ModId)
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
                    return (id, CardLogo(row) ?? Screenshots(row).FirstOrDefault());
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
