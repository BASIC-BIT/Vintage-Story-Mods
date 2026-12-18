using System.Text.Json;
using System.Text.RegularExpressions;

namespace BasicModManager;

internal sealed partial class ModDb
{
    // The website supplies order, filters and a cursor. Only the API can supply a mod ID.
    private sealed record Card(string Path, string Title, string? Thumbnail);
    private static readonly Regex CardLink = new(
        """<div class="mod published(?: legacy)?">\s*<a href="(/(?:show/mod/[0-9]{1,12}|[a-zA-Z0-9_-]{1,100}))">""",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex CardTitle = new(@"<h4>([^<]{1,1024})</h4>", RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));
    private static readonly Regex CardImage = new("""<img src="([^"]{1,1024})" alt="Mod Thumbnail" """,
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex CursorPattern = new(
        @"\A&cursor\[\]=([a-zA-Z0-9.~_%+\-]{0,800})&cursor\[\]=([0-9]{1,12})&cursor\[\]=([0-9]{1,12})\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private async Task<Batch> ListingPage(UpdateRequest query, SearchRun run, string[] versions, int[] tagIds,
        string[] tags, CatalogSort sort, CancellationToken cancel)
    {
        if (run.Alternate is { } alternate)
            return await AlternatePage(alternate, query, run.Cursor, versions, tagIds, tags, sort, cancel);
        var (cards, next) = await FetchListing(query, versions, tagIds, sort, run.Cursor, null, cancel);
        var term = query.SearchText.Trim().ToLowerInvariant();
        var first = run.Pages.Count == 0;
        var supplement = first && term.Length > 0 && query.Category is not ("s" or "c" or "d" or "v")
            && query.Contributor.Trim().Length == 0;
        ModDbEntry[] hints = [];
        var full = false;
        if (supplement || first && cards.Any(card => !Known(card)))
        {
            // One small overlapping API window usually resolves all first-page identities.
            // It is never enlarged when paging. Subsequent lookups target visible titles.
            (hints, full) = await ReadCatalogRows(CatalogPageSize * 2, sort, query.Ascending,
                ApiFilters(versions, tagIds, term), cancel);
            Remember(hints);
        }
        var items = await ResolveCards(cards, versions, sort, cancel);
        if (supplement)
        {
            var extra = hints.Where(item => MatchesFilters(item, query, tags)).ToList();
            if (ValidId(term) && !term.All(char.IsAsciiDigit)
                && !items.Concat(extra).Any(item => item.Aliases.Contains(term))
                && await ExactListing(term, versions, cancel) is { } exact && MatchesFilters(exact, query, tags))
                extra.Add(exact);
            if (next.Length == 0)
            {
                if (extra.Count == 0 && items.Length == 0 && await AuthorOrTag(term, cancel) is { } filter)
                    return await AlternatePage(filter, query, "", versions, tagIds, tags, sort, cancel);
                items = items.Concat(extra).DistinctBy(item => item.ListingKey).ToArray();
            }
            else if (sort == CatalogSort.RecentlyUpdated && !query.Ascending)
            {
                items = items.Concat(extra.Where(item => item.Aliases.Contains(term)
                    || item.Name.Equals(term, StringComparison.OrdinalIgnoreCase))).DistinctBy(item => item.ListingKey).ToArray();
            }
        }
        if (term.Length > 0)
        {
            items = items.Select(item => item.Aliases.Contains(term) ? item with { Id = term } : item).ToArray();
            if (first && sort == CatalogSort.RecentlyUpdated && !query.Ascending)
                items = items.OrderByDescending(item => item.Id == term)
                    .ThenByDescending(item => item.Name.Equals(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        return new(items, next.Length > 0, next, Truncated: supplement && next.Length == 0 && full);
    }

    private async Task<ModDbEntry?> ExactListing(string term, string[] versions, CancellationToken cancel)
    {
        using var doc = await GetJson(new Uri(Site, "api/mod/" + term), cancel);
        if (doc is null || !Property(doc.RootElement, "mod", JsonValueKind.Object, out var row)
            || !Property(row, "releases", JsonValueKind.Array, out var releases)) return null;
        var family = versions.Length == 1 && versions[0].Count(c => c == '.') == 1;
        foreach (var release in releases.EnumerateArray())
        {
            if (Text(release, "modidstr") != term) continue;
            if (versions.Length == 0 || Property(release, "tags", JsonValueKind.Array, out var list)
                && list.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() is { } tag
                    && (versions.Contains(tag) || family && GameFamily(tag) == versions[0]))) return ReadEntry(row, term);
        }
        return null;
    }

    private sealed record AlternateSearch(int Tag = 0, int Author = 0);

    private async Task<AlternateSearch?> AuthorOrTag(string term, CancellationToken cancel)
    {
        var tag = (await Tags(cancel)).FirstOrDefault(item => item.Name.Equals(term, StringComparison.OrdinalIgnoreCase));
        if (tag is not null) return new(Tag: tag.Id);
        using var doc = await GetJson(new Uri(Site, "api/authors?name=" + Uri.EscapeDataString(term)), cancel, 128 * 1024);
        var author = CatalogRows(doc, "authors").EnumerateArray()
            .Where(row => string.Equals(Text(row, "name"), term, StringComparison.OrdinalIgnoreCase))
            .Select(row => Integer(row, "userid")).FirstOrDefault();
        return author > 0 ? new(Author: author) : null;
    }

    private async Task<Batch> AlternatePage(AlternateSearch filter, UpdateRequest query, string cursor,
        string[] versions, int[] tagIds, string[] tags, CatalogSort sort, CancellationToken cancel)
    {
        var selected = filter.Tag > 0 ? [filter.Tag] : tagIds;
        var (cards, next) = await FetchListing(query, versions, selected, sort, cursor, filter, cancel);
        if (cursor.Length == 0 && cards.Any(card => !Known(card)))
        {
            var api = ApiFilters(versions, selected, "") + (filter.Author > 0 ? $"&author={filter.Author}" : "");
            var (hints, _) = await ReadCatalogRows(CatalogPageSize, sort, query.Ascending, api, cancel);
            Remember(hints);
        }
        var items = await ResolveCards(cards, versions, sort, cancel);
        return new(items.Where(item => MatchesFilters(item, query, tags)).ToArray(), next.Length > 0, next,
            Alternate: filter);
    }

    private void Remember(IEnumerable<ModDbEntry> entries)
    {
        var expiry = DateTimeOffset.UtcNow.AddMinutes(3);
        foreach (var item in entries)
        {
            if (item.ModId == 0) continue;
            if (metadata.Count >= 512) metadata.Remove(metadata.Keys.First());
            metadata[new Uri(item.PublicUrl).AbsolutePath] = (expiry, item);
        }
    }

    private bool Known(Card card) => metadata.TryGetValue(card.Path, out var cached)
        && cached.Expiry > DateTimeOffset.UtcNow;

    private async Task<ModDbEntry[]> ResolveCards(Card[] cards, string[] versions, CatalogSort sort,
        CancellationToken cancel)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        var result = new List<ModDbEntry>();
        foreach (var batch in cards.Chunk(3))
        {
            var matches = await Task.WhenAll(batch.Select(ResolveCard));
            Remember(matches);
            result.AddRange(matches);
        }
        return result.ToArray();

        async Task<ModDbEntry> ResolveCard(Card card)
        {
            if (Known(card)) return WithImage(metadata[card.Path].Entry);
            var title = card.Title.EndsWith("...", StringComparison.Ordinal) ? card.Title[..^3].Trim() : card.Title;
            if (title.Length > 0 && !budget.IsCancellationRequested)
            {
                try
                {
                    var search = VersionQuery(versions) + "&text=" + Uri.EscapeDataString(title);
                    var order = sort is CatalogSort.Downloads or CatalogSort.Comments ? sort : CatalogSort.RecentlyUpdated;
                    var (options, full) = await ReadCatalogRows(6, order, false, search, budget.Token);
                    if (options.FirstOrDefault(SamePath) is { } found) return WithImage(found);
                    if (full)
                    {
                        var other = order == CatalogSort.Downloads ? CatalogSort.RecentlyUpdated : CatalogSort.Downloads;
                        (options, _) = await ReadCatalogRows(CatalogPageSize, other, false, search, budget.Token);
                        if (options.FirstOrDefault(SamePath) is { } second) return WithImage(second);
                    }
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested
                    && ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
                {
                    if (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests })
                        budget.Cancel();
                }
            }

            // A missing or retracted API row must not suppress its neighbors. The synthetic
            // key cannot be used for a version, download, artwork lookup or discussion.
            return new("~" + card.Path[1..], 0, title.Length > 0 ? title : "ModDB listing", "",
                "ModDB couldn’t confirm this listing. Open the ModDB page to see details.", "", [],
                card.Thumbnail, new Uri(Site, card.Path).AbsoluteUri, 0, 0, 0, 0, "", "link", []);

            bool SamePath(ModDbEntry item) => new Uri(item.PublicUrl).AbsolutePath
                .Equals(card.Path, StringComparison.OrdinalIgnoreCase);
            // The API often provides a much smaller 480 × 320 embed image for the same
            // listing. Keep the website card as fallback when no official embed is present.
            ModDbEntry WithImage(ModDbEntry item) => item.LogoUrl is not null || card.Thumbnail is null
                ? item : item with { LogoUrl = card.Thumbnail };
        }
    }

    private async Task<(Card[] Cards, string Next)> FetchListing(UpdateRequest query, string[] versions, int[] tags,
        CatalogSort sort, string cursorValue, AlternateSearch? alternate, CancellationToken cancel)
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
        if (alternate is { Author: > 0 }) parameters.Add($"userid={alternate.Author}");
        if (alternate is null && query.SearchText.Trim().Length > 0)
            parameters.Add("text=" + Uri.EscapeDataString(query.SearchText.Trim()));
        if (query.Side.Length > 0) parameters.Add("side=" + query.Side);
        if (query.Category is "c" or "d" or "v") parameters.Add("t=" + query.Category);
        else if (query.Category.Length > 0) parameters.Add("c=" + query.Category);
        if (versions.Length == 1 && versions[0].Count(c => c == '.') == 1) parameters.Add("mv=" + versions[0]);
        else parameters.AddRange(versions.Select(version => "gv%5B%5D=" + Uri.EscapeDataString(version)));
        parameters.AddRange(tags.Select(id => $"tagids%5B%5D={id}"));
        if (query.Contributor.Trim() is { Length: > 0 } name)
            parameters.Add("a=" + await FindContributor(name, cancel));
        if (cursorValue.Length > 0)
        {
            var cursor = CursorPattern.Match(cursorValue);
            if (!cursor.Success) throw new ArgumentException("Invalid ModDB page. Search again.");
            for (var i = 1; i <= 3; i++)
                parameters.Add("cursor%5B%5D=" + Uri.EscapeDataString(System.Net.WebUtility.UrlDecode(cursor.Groups[i].Value)));
        }

        var uri = new Uri(Site, "list/mod?" + string.Join('&', parameters));
        var (body, next) = await ReadPage(uri, 512 * 1024, cancel);
        var html = body.Trim();
        var links = CardLink.Matches(html);
        if (links.Count > CatalogPageSize || html.Length > 0 && links.Count == 0
            || html.Split("<div class=\"mod published", StringSplitOptions.None).Length - 1 != links.Count
            || next.Length > 0 && (links.Count == 0 || !CursorPattern.IsMatch(next) || next == cursorValue))
            throw new IOException("ModDB returned an unfamiliar results page. Search again later.");

        var cards = new Card[links.Count];
        for (var i = 0; i < cards.Length; i++)
        {
            var end = i + 1 == cards.Length ? html.Length : links[i + 1].Index;
            var card = html[links[i].Index..end];
            var title = System.Net.WebUtility.HtmlDecode(CardTitle.Match(card).Groups[1].Value);
            var logo = System.Net.WebUtility.HtmlDecode(CardImage.Match(card).Groups[1].Value);
            cards[i] = new(links[i].Groups[1].Value, Literal(title, 140), MediaUrl(logo));
        }
        return (cards, next);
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
