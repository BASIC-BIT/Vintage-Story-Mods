using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModDbUpdater;

internal sealed record ModComment(int Id, string Author, string Date, string Body, int ParentId = 0,
    string ReplyTo = "", int Depth = 0, bool IsModAuthor = false, bool HiddenParent = false);

internal sealed record Discussion(ModComment[] Comments, string PageUrl, bool Incomplete = false)
{
    // Prefer page breaks between conversations. A single long thread can continue onto the next page.
    internal Range[] Pages()
    {
        const int pageSize = 24;
        var pages = new List<Range>();
        for (var start = 0; start < Comments.Length;)
        {
            var end = Math.Min(start + pageSize, Comments.Length);
            if (end < Comments.Length && Comments[end].Depth > 0)
            {
                var root = end;
                while (root > start && Comments[root].Depth > 0) root--;
                if (root > start) end = root;
            }
            pages.Add(start..end);
            start = end;
        }
        return pages.ToArray();
    }
}

internal sealed partial class ModDb
{
    // V1 returns the full text for an asset but omits names and parent IDs. The public page
    // supplies those in each comment header. Never infer a reply from a mention in the body.
    private const RegexOptions Markup = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex CommentBox = new("""<div id="cmt-(\d+)" class="editbox comment( rsp)?"[^>]*>""", Markup);
    private static readonly Regex CommentAuthor = new("""<a [^>]*href="/show/user/[^"]+"[^>]*>([^<]+)</a>""", Markup);
    private static readonly Regex ReplyReference = new("""<a class="reference" href="#cmt-(\d+)">""", Markup);
    private static readonly Regex CommentMedia = new("""<(?:img|iframe|video)\b[^>]*>""", Markup | RegexOptions.IgnoreCase);

    internal async Task<Discussion> Comments(string id, CancellationToken cancel)
    {
        int asset;
        // Catalog entries without an installable mod ID use @assetid.
        if (id.StartsWith('@'))
        {
            if (!int.TryParse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out asset) || asset <= 0)
                throw new ArgumentException("Invalid ModDB asset.");
        }
        else
        {
            if (!ValidId(id)) throw new ArgumentException("Invalid mod ID.");
            using var info = await GetJson(new Uri(Site, "api/mod/" + id), cancel);
            if (info is null || StatusCode(info.RootElement) != 200 ||
                !Property(info.RootElement, "mod", JsonValueKind.Object, out var mod) || (asset = Integer(mod, "assetid")) <= 0)
                throw new IOException("This mod has no public listing.");
        }
        var key = asset.ToString(CultureInfo.InvariantCulture);
        var page = new Uri(Site, "show/mod/" + key);
        using var doc = await GetJson(new Uri(Site, "api/comments/" + key), cancel);
        var rows = CatalogRows(doc, "comments");
        var comments = new Dictionary<int, ModComment>();
        var incomplete = false;
        foreach (var row in rows.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            var number = Integer(row, "commentid");
            if (number <= 0 || Integer(row, "assetid") != asset || comments.ContainsKey(number))
            {
                incomplete = true;
                continue;
            }
            var author = Integer(row, "userid") is > 0 and var user ? $"User {user}" : "Unknown user";
            var date = DateTime.TryParseExact(Text(row, "created"), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time) ? time.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) : "";
            var markup = CommentMedia.Replace(Text(row, "text") ?? "", " [Media on ModDB] ");
            var body = PlainText(markup, MetadataLimit, MetadataLimit);
            comments.Add(number, new(number, author, date, body.Length == 0 ? "No text." : body));
        }
        if (comments.Count == 0 && incomplete) throw new InvalidDataException("Unexpected comment data.");
        if (comments.Count == 0) return new([], page.AbsoluteUri);

        string html;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await client.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var memory = new MemoryStream();
            await CopyBounded(response, memory, MetadataLimit, timeout.Token);
            html = Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
        }
        catch (Exception ex) when (!cancel.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return new(comments.Values.ToArray(), page.AbsoluteUri, true);
        }
        cancel.ThrowIfCancellationRequested();
        return LinkReplies(comments, html, page.AbsoluteUri, incomplete);
    }

    private static Discussion LinkReplies(Dictionary<int, ModComment> comments, string html, string url, bool incomplete)
    {
        var ordered = new Dictionary<int, ModComment>();
        var section = html.IndexOf("""<div class="comments threaded">""", StringComparison.Ordinal);
        if (section < 0) return new(comments.Values.ToArray(), url, true);
        foreach (Match box in CommentBox.Matches(html, section))
        {
            if (!int.TryParse(box.Groups[1].Value, out var id) || !comments.Remove(id, out var comment))
            {
                incomplete = true;
                continue;
            }

            var start = box.Index + box.Length;
            var length = Math.Min(html.Length - start, 4096);
            var end = html.IndexOf("""<div class="body">""", start, length, StringComparison.Ordinal);
            var header = end < 0 ? "" : html[start..end];
            var author = Literal(WebUtility.HtmlDecode(CommentAuthor.Match(header).Groups[1].Value), 100);
            if (author.Length > 0) comment = comment with { Author = author };
            comment = comment with { IsModAuthor = header.Contains("flair-author", StringComparison.Ordinal) };
            if (box.Groups[2].Success)
            {
                var reference = ReplyReference.Match(header);
                if (int.TryParse(reference.Groups[1].Value, out var parentId) && ordered.TryGetValue(parentId, out var parent))
                    comment = comment with { ParentId = parentId, ReplyTo = parent.Author, Depth = parent.Depth + 1 };
                else if (header.Contains("""<span class="reference">""", StringComparison.Ordinal))
                    comment = comment with { HiddenParent = true };
                else incomplete = true;
            }
            ordered.Add(id, comment);
        }
        // The page and API may have been cached at different times. Keep unmatched text readable.
        return new(ordered.Values.Concat(comments.Values).ToArray(), url, incomplete || comments.Count > 0);
    }
}
