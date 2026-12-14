using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModDbUpdater;

internal sealed partial class ModDb
{
    // The public JSON index lacks team membership and package type. For these filters read only
    // the public listing's relative card links and cursor, then intersect with the API index.
    // A card is never a source of a mod ID, release, download URL, image, or executable markup.
    private static readonly Regex CardLink = new(
        """<div class="mod published">\s*<a href="(/[^"?#\s]{1,180})">""", RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));
    private static readonly Regex CursorPattern = new(
        @"\A&cursor\[\]=([a-zA-Z0-9.~_%+\-]{0,800})&cursor\[\]=([0-9]{1,12})&cursor\[\]=([0-9]{1,12})\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private async Task<ModDbCatalogPage> ListingPage(UpdateRequest query, string[] versions, int[] tags,
        CatalogSort sort, ModDbEntry[] index, CancellationToken cancel)
    {
        var order = sort switch
        {
            CatalogSort.Newest => "created",
            CatalogSort.Downloads => "downloads",
            CatalogSort.Comments => "comments",
            CatalogSort.Name => "name",
            CatalogSort.Trending => "trendingPoints",
            CatalogSort.Follows => throw new InvalidOperationException("Choose a different sort for contributor or file type searches."),
            _ => "lastReleased"
        };
        var parameters = new List<string> { "paging=1", $"limit={CatalogPageSize}", "sortby=" + order,
            query.Ascending ? "sortdir=asc" : "sortdir=desc" };
        if (query.SearchText.Trim().Length > 0) parameters.Add("text=" + Uri.EscapeDataString(query.SearchText.Trim()));
        if (query.Side.Length > 0) parameters.Add("side=" + query.Side);
        if (query.Category is "c" or "d" or "v") parameters.Add("t=" + query.Category);
        else if (query.Category.Length > 0) parameters.Add("c=" + query.Category);
        if (versions.Length == 1 && versions[0].Count(c => c == '.') == 1) parameters.Add("mv=" + versions[0]);
        else parameters.AddRange(versions.Select(version => "gv%5B%5D=" + Uri.EscapeDataString(version)));
        parameters.AddRange(tags.Select(id => $"tagids%5B%5D={id}"));
        if (query.Contributor.Trim() is { Length: > 0 } name)
            parameters.Add("a=" + await FindContributor(name, cancel));
        if (query.Cursor.Length > 0)
        {
            var cursor = CursorPattern.Match(query.Cursor);
            if (!cursor.Success) throw new ArgumentException("Invalid ModDB page. Search again.");
            for (var i = 1; i <= 3; i++)
                parameters.Add("cursor%5B%5D=" + Uri.EscapeDataString(Uri.UnescapeDataString(cursor.Groups[i].Value)));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var uri = new Uri(Site, "list/mod?" + string.Join('&', parameters));
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        using var bytes = new MemoryStream();
        await CopyBounded(response, bytes, 512 * 1024, timeout.Token);
        var html = Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length).Trim();
        var links = CardLink.Matches(html).Select(match => match.Groups[1].Value).ToArray();
        var next = response.Headers.TryGetValues("X-Fetch-Cursor", out var values) ? values.FirstOrDefault() ?? "" : "";
        if (links.Length > CatalogPageSize || html.Length > 0 && links.Length == 0
            || next.Length > 0 && (!CursorPattern.IsMatch(next) || next == query.Cursor))
            throw new IOException("ModDB changed its filter results. Remove the contributor or file type filter and search again.");

        var byPath = index.ToLookup(entry => entry.PublicUrl[Site.GetLeftPart(UriPartial.Authority).Length..],
            StringComparer.OrdinalIgnoreCase);
        var results = links.Select(link => byPath[link].FirstOrDefault()).OfType<ModDbEntry>().DistinctBy(entry => entry.ModId).ToArray();
        if (links.Length != results.Length)
            throw new IOException("The ModDB listing and catalog disagree. Refresh the search in a few minutes.");
        return new(results, Math.Max(0, query.Page - 1), query.Page <= 1 && next.Length == 0 ? results.Length : -1,
            next.Length > 0, false, next);
    }

    private async Task<string> FindContributor(string name, CancellationToken cancel)
    {
        if (name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0)
            throw new ArgumentException("Enter a ModDB contributor name.");
        var uri = new Uri(Site, "api/v2/users/by-name/" + Uri.EscapeDataString(name) + "?contributors-only=1");
        using var doc = await GetJson(uri, cancel);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new IOException("Couldn’t look up ModDB contributors.");
        var matches = doc.RootElement.EnumerateObject().Where(entry => entry.Value.ValueKind == JsonValueKind.String
            && entry.Name.Length is > 0 and <= 128 && entry.Name.All(Uri.IsHexDigit)).Take(12).ToArray();
        foreach (var match in matches)
            if (name.Equals(match.Value.GetString(), StringComparison.OrdinalIgnoreCase)) return match.Name;
        if (matches.Length == 1) return matches[0].Name;
        if (matches.Length == 0) throw new InvalidOperationException("No ModDB contributor matches that name.");
        var examples = string.Join(", ", matches.Take(3).Select(entry => Literal(entry.Value.GetString(), 50)));
        throw new InvalidOperationException($"Several contributors match. Enter a full name such as {examples}.");
    }
}
