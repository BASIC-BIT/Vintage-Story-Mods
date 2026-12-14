using System.Globalization;
using System.Text.Json;

namespace ModDbUpdater;

internal enum CatalogSort { RecentlyUpdated, Newest, Downloads, Follows, Trending, Comments }

internal sealed record ModDbTag(int Id, string Name);
internal sealed record ModDbEntry(string Id, int ModId, string Name, string Author, string Summary, string Side,
    string[] Tags, string? LogoUrl, string PublicUrl, int Downloads);
internal sealed record ModDbCatalogPage(ModDbEntry[] Mods, int Page, int Total, bool HasMore, bool Truncated);
internal sealed record ModDbDetail(string Name, string Author, string Description, string Side, string[] Tags,
    string? LogoUrl, string[] ImageUrls, string PublicUrl);

internal sealed partial class ModDb
{
    internal const int CatalogPageSize = 12;
    private const int CatalogResultLimit = 240;
    internal const int CatalogQueryLimit = 120;
    internal const int CatalogTagLimit = 8;

    internal async Task<ModDbCatalogPage> Search(string? text, string? game, int[] tagIds, CatalogSort sort,
        int page, CancellationToken cancel)
    {
        text = text?.Trim() ?? "";
        if (text.Length > CatalogQueryLimit || text.Any(char.IsControl)
            || tagIds.Length > CatalogTagLimit || tagIds.Any(id => id <= 0)
            || page < 0 || page >= CatalogResultLimit / CatalogPageSize)
            throw new ArgumentException("Invalid ModDB catalog query.");

        var order = sort switch
        {
            CatalogSort.RecentlyUpdated => "lastreleased",
            CatalogSort.Newest => "asset.created",
            CatalogSort.Downloads => "downloads",
            CatalogSort.Follows => "follows",
            CatalogSort.Trending => "trendingpoints",
            CatalogSort.Comments => "comments",
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
        // ModDB honors limit and ignores offset/page. Read one extra result to report truncation.
        var query = new List<string> { $"limit={CatalogResultLimit + 1}", $"orderby={order}", "orderdirection=desc" };
        if (text.Length > 0) query.Add($"text={Uri.EscapeDataString(text)}");
        if (game is not null)
        {
            var versionId = await GameVersionId(game, cancel);
            query.Add($"gameversion={versionId.ToString(CultureInfo.InvariantCulture)}");
        }
        foreach (var id in tagIds.Distinct())
            query.Add($"tagids%5B%5D={id.ToString(CultureInfo.InvariantCulture)}");

        using var doc = await GetJson(new Uri(Site, "api/mods?" + string.Join('&', query)), cancel);
        var rows = CatalogRows(doc, "mods");
        var matches = new List<ModDbEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var truncated = rows.GetArrayLength() > CatalogResultLimit;
        foreach (var row in rows.EnumerateArray().Take(CatalogResultLimit))
        {
            var modId = Integer(row, "modid");
            var assetId = Integer(row, "assetid");
            var name = Literal(Text(row, "name"), 140);
            if (modId <= 0 || assetId <= 0 || name.Length == 0
                || !Property(row, "modidstrs", JsonValueKind.Array, out var ids))
                continue;
            foreach (var id in ids.EnumerateArray())
            {
                if (id.ValueKind != JsonValueKind.String || id.GetString() is not { } value
                    || !ValidId(value) || !seen.Add(value))
                    continue;
                if (matches.Count == CatalogResultLimit)
                {
                    truncated = true;
                    break;
                }
                matches.Add(new ModDbEntry(value, modId, name, Literal(Text(row, "author"), 100),
                    Literal(Text(row, "summary"), 240), Literal(Text(row, "side"), 24), ReadTags(row),
                    MediaUrl(Text(row, "logo")), PublicUrl(row, assetId), Math.Max(0, Integer(row, "downloads"))));
            }
            if (matches.Count == CatalogResultLimit && truncated) break;
        }

        // A dependency ID often appears in many other descriptions. Surface the precise match
        // before paging and preserve ModDB's ordering for all remaining results and explicit sorts.
        IEnumerable<ModDbEntry> ordered = matches;
        if (sort == CatalogSort.RecentlyUpdated && text.Length > 0)
            ordered = matches.OrderByDescending(entry => entry.Id.Equals(text, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(entry => entry.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
        var slice = ordered.Skip(page * CatalogPageSize).Take(CatalogPageSize).ToArray();
        return new ModDbCatalogPage(slice, page, matches.Count, (page + 1) * CatalogPageSize < matches.Count, truncated);
    }

    internal async Task<ModDbTag[]> Tags(CancellationToken cancel)
    {
        using var doc = await GetJson(new Uri(Site, "api/tags"), cancel);
        return CatalogRows(doc, "tags").EnumerateArray()
            .Select(row => new ModDbTag(Integer(row, "tagid"), Literal(Text(row, "name"), 60)))
            .Where(tag => tag.Id > 0 && tag.Name.Length > 0)
            .DistinctBy(tag => tag.Id).OrderBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal async Task<ModDbDetail?> Details(string id, CancellationToken cancel)
    {
        if (!ValidId(id)) return null;
        using var doc = await GetJson(new Uri(Site, $"api/mod/{id}"), cancel);
        if (doc is null || StatusCode(doc.RootElement) == 404) return null;
        if (!Property(doc.RootElement, "mod", JsonValueKind.Object, out var row)
            || Integer(row, "assetid") is not (> 0) || Text(row, "name") is null)
            throw new IOException("ModDB returned invalid mod details.");

        var images = Property(row, "screenshots", JsonValueKind.Array, out var gallery)
            ? gallery.EnumerateArray().Select(image => MediaUrl(Text(image, "thumbnailfilename"))
                ?? MediaUrl(Text(image, "mainfile"))).OfType<string>().Distinct().Take(8).ToArray()
            : [];
        return new ModDbDetail(Literal(Text(row, "name"), 140), Literal(Text(row, "author"), 100),
            PlainText(Text(row, "text")), Literal(Text(row, "side"), 24), ReadTags(row),
            MediaUrl(Text(row, "logofile")), images, PublicUrl(row, Integer(row, "assetid")));
    }

    private async Task<long> GameVersionId(string game, CancellationToken cancel)
    {
        using var doc = await GetJson(new Uri(Site, "api/gameversions"), cancel);
        foreach (var row in CatalogRows(doc, "gameversions").EnumerateArray())
        {
            if (string.Equals(Text(row, "name"), game.TrimStart('v'), StringComparison.OrdinalIgnoreCase)
                && Property(row, "tagid", JsonValueKind.Number, out var value)
                && value.TryGetInt64(out var id) && id != 0)
                return id;
        }
        throw new InvalidOperationException("ModDB has no tag for this server game version.");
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

    private static string? MediaUrl(string? value) =>
        value is { Length: > 0 and <= 1024 } && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (ValidHost(uri, Site.Host) || ValidHost(uri, DownloadHost)) ? uri.AbsoluteUri : null;

    private static string PublicUrl(JsonElement row, int assetId)
    {
        var alias = Text(row, "urlalias");
        var path = alias is { Length: > 0 and <= 100 }
            && alias.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? alias : $"show/mod/{assetId.ToString(CultureInfo.InvariantCulture)}";
        return new Uri(Site, path).AbsoluteUri;
    }
}
