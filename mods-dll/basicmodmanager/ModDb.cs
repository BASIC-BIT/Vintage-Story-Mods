using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ProperVersion;

namespace BasicModManager;

internal sealed record Release(int Id, int FileId, string Version, string Tag, string? Changelog)
{
    internal string Published { get; init; } = "";
}
internal sealed record ListedRelease(Release Release, string? BlockReason, string[] Tags);

internal sealed record ReleaseCatalog(Release[] Exact, string? Advisory, ListedRelease[] Catalog, Release[] Downgrades)
{
    internal string Name { get; init; } = "";

    internal void Deconstruct(out Release[] exact, out string? advisory, out ListedRelease[] catalog) =>
        (exact, advisory, catalog) = (Exact, Advisory, Catalog);
}

internal sealed partial class ModDb : IDisposable
{
    private static readonly Uri Site = new("https://mods.vintagestory.at/");
    private const string DownloadHost = "moddbcdn.vintagestory.at";
    private const int MetadataLimit = 8 * 1024 * 1024;
    private readonly HttpClient client;

    internal ModDb(HttpMessageHandler? handler = null)
    {
        client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VintageStory-BasicModManager/0.3");
    }

    internal static bool Stable(string? version, out SemVer parsed)
    {
        parsed = null!;
        return !string.IsNullOrEmpty(version) && version.Length <= 80
            && SemVer.TryParse(version.TrimStart('v'), out parsed)
            && parsed.PreReleaseIdentifiers.Length == 0;
    }

    internal static bool ValidId(string id) => id.Length is > 0 and <= 80
        && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');

    internal async Task<ReleaseCatalog> Releases(
        string id, string? installed, string game, CancellationToken cancel, ModTarget target = ModTarget.Server)
    {
        if (!ValidId(id)) return new([], null, [], []);
        var knownInstalled = Stable(installed, out var current);
        var knownGame = Stable(game, out var gamePatch);
        using var doc = await GetJson(new Uri(Site, $"api/mod/{id}"), cancel);
        if (doc is null || StatusCode(doc.RootElement) == 404)
            return new([], null, [], []);
        if (!Property(doc.RootElement, "mod", JsonValueKind.Object, out var mod)
            || !Property(mod, "releases", JsonValueKind.Array, out var rows))
            throw new InvalidDataException("ModDB returned an invalid release list.");

        var blockedSide = target == ModTarget.Client ? "server" : "client";
        var incompatible = string.Equals(Text(mod, "side"), blockedSide, StringComparison.OrdinalIgnoreCase);
        var catalog = new Dictionary<int, (ListedRelease Listing, SemVer? Version)>();
        var older = new List<(SemVer Version, string Tag)>();
        var downgrades = new HashSet<int>();
        foreach (var row in rows.EnumerateArray())
        {
            if (Text(row, "modidstr") != id
                || !Property(row, "releaseid", JsonValueKind.Number, out var releaseId)
                || !releaseId.TryGetInt32(out var releaseKey) || releaseKey <= 0
                || Text(row, "modversion") is not { Length: > 0 and <= 80 } version)
                continue;

            var fileKey = 0;
            if (Property(row, "fileid", JsonValueKind.Number, out var fileId))
                fileId.TryGetInt32(out fileKey);
            var tags = Property(row, "tags", JsonValueKind.Array, out var tagList)
                ? tagList.EnumerateArray().Where(tag => tag.ValueKind == JsonValueKind.String)
                    .Select(tag => tag.GetString()!).Where(tag => tag.Length is > 0 and <= 80).Distinct().ToArray()
                : [];
            var parsed = SemVer.TryParse(version.TrimStart('v'), out var versionNumber) ? versionNumber : null;
            var stableTarget = parsed is not null && parsed.PreReleaseIdentifiers.Length == 0;
            int? relative = knownInstalled && parsed is not null ? parsed.CompareTo(current) : null;
            var matchingTag = knownGame && tags.Any(tag => Stable(tag, out var patch) && patch.CompareTo(gamePatch) == 0);
            var retracted = Text(row, "retractionReason") is { Length: > 0 };
            var isZip = Text(row, "filename")?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true;
            var reason = ReleaseBlockReason(retracted, installed is null ? 1 : relative, parsed, stableTarget,
                matchingTag, tags.Length, isZip ? fileKey : 0);
            if (incompatible && reason is null or "Older than installed")
                reason = target == ModTarget.Client ? "Server only" : "Client only";
            // ModDB's release timestamp is an unzoned calendar date. Never infer the server install date.
            var published = DateTime.TryParseExact(Text(row, "created"), ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
            var currentVersion = installed is not null && installed.TrimStart('v') == version.TrimStart('v');
            var release = new Release(releaseKey, fileKey, version, game,
                PlainText(Text(row, "changelog"), currentVersion ? 6_000 : 1_800)) { Published = published };
            if (!catalog.TryAdd(releaseKey, (new ListedRelease(release, reason, tags), parsed))) continue;
            if (!incompatible && relative < 0 && !retracted && stableTarget && matchingTag && fileKey > 0 && isZip)
                downgrades.Add(releaseKey);

            if (incompatible || relative <= 0 || relative is null || !stableTarget || !knownGame || matchingTag || retracted || fileKey <= 0 || !isZip)
                continue;
            foreach (var tag in tags)
                if (Stable(tag, out var patch) && patch.CompareTo(gamePatch) < 0)
                    older.Add((parsed!, tag));
        }

        var sorted = catalog.Values.OrderByDescending(item => item.Version)
            .ThenByDescending(item => item.Listing.Release.Id).Select(item => item.Listing).ToArray();
        return new ReleaseCatalog(sorted.Where(item => item.BlockReason is null).Select(item => item.Release).ToArray(),
            older.OrderByDescending(item => item.Version)
                .Select(item => $"{item.Version} tags {item.Tag}.").FirstOrDefault(), sorted,
            sorted.Where(item => downgrades.Contains(item.Release.Id)).Select(item => item.Release).ToArray())
        { Name = Literal(Text(mod, "name"), 140) };
    }

    private static string? ReleaseBlockReason(bool retracted, int? relative, SemVer? version, bool stable,
        bool matchingTag, int tagCount, int fileId)
    {
        if (retracted) return "Retracted";
        if (relative == 0) return "Installed";
        if (version is null) return "Unknown version format";
        if (!stable) return "Prerelease";
        if (relative is null) return "Unsupported installed version";
        if (!matchingTag) return tagCount == 0 ? "Game version unlisted" : "Different game version";
        if (relative < 0) return "Older than installed";
        if (fileId <= 0) return "ZIP unavailable";
        return null;
    }

    internal async Task<Uri> Resolve(string modId, Release release, CancellationToken cancel)
    {
        var spec = Uri.EscapeDataString($"{modId}@{release.Version}");
        using var doc = await GetJson(new Uri(Site, $"api/v2/mods/install-information?ids={spec}"), cancel)
            ?? throw new InvalidOperationException("ModDB did not find the selected release.");
        if (!Property(doc.RootElement, "data", JsonValueKind.Object, out var data)
            || !Property(data, modId, JsonValueKind.Object, out var exact)
            || exact.TryGetProperty("errorCode", out _) || exact.TryGetProperty("retractionReason", out _)
            || Text(exact, "fileName")?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) != true
            || !Uri.TryCreate(Site, Text(exact, "fileUrl"), out var uri))
            throw new InvalidOperationException("ModDB does not offer an eligible ZIP for the exact release.");

        if (!ValidHost(uri, Site.Host) ||
            !uri.AbsolutePath.StartsWith($"/download/{release.FileId}/", StringComparison.Ordinal))
            throw new InvalidOperationException("ModDB's release list and exact installer disagree on the download.");
        return uri;
    }

    internal async Task Download(Uri uri, string path, CancellationToken cancel)
    {
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        transfer.CancelAfter(TimeSpan.FromMinutes(10));
        cancel = transfer.Token;
        for (var hop = 0; hop < 4; hop++)
        {
            if (!ValidHost(uri, Site.Host) && !ValidHost(uri, DownloadHost))
                throw new InvalidOperationException("ModDB redirected the ZIP outside its official download hosts.");
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                uri = new Uri(uri, next);
                continue;
            }
            response.EnsureSuccessStatusCode();
            var declaredLength = response.Content.Headers.ContentLength;
            if (declaredLength > Archive.DownloadLimit)
                throw new IOException("ModDB response exceeds the size limit.");
            if (OperatingSystem.IsLinux() && Environment.Is64BitProcess)
                Paths.RequireCapacity(Path.GetDirectoryName(Path.GetFullPath(path))!,
                    [(ulong)(declaredLength ?? Archive.DownloadLimit)]);
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await CopyBounded(response, target, declaredLength ?? Archive.DownloadLimit, cancel);
            target.Flush(flushToDisk: true);
            return;
        }
        throw new InvalidOperationException("Too many ModDB download redirects.");
    }

    private async Task<JsonDocument?> GetJson(Uri uri, CancellationToken cancel, int limit = MetadataLimit)
    {
        using var metadata = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        metadata.CancelAfter(TimeSpan.FromSeconds(15));
        cancel = metadata.Token;
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var memory = new MemoryStream();
        await CopyBounded(response, memory, limit, cancel);
        memory.Position = 0;
        return await JsonDocument.ParseAsync(memory, cancellationToken: cancel);
    }

    // Only the public website serves compressed pages. Keep the ZIP transfer byte-for-byte
    // and enforce the page limit on the decoded HTML as well as the declared response.
    private async Task<(string Html, string Cursor)> ReadPage(Uri uri, int limit, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        var cursor = response.Headers.TryGetValues("X-Fetch-Cursor", out var values) ? values.FirstOrDefault() ?? "" : "";
        var encoding = response.Content.Headers.ContentEncoding;
        if (encoding.Count > 0 && (encoding.Count != 1 || !encoding.Contains("gzip", StringComparer.OrdinalIgnoreCase)))
            throw new IOException("Unsupported ModDB page encoding.");
        using var memory = new MemoryStream();
        await CopyBounded(response, memory, limit, timeout.Token, gzip: encoding.Count > 0);
        return (Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length), cursor);
    }

    private static async Task CopyBounded(HttpResponseMessage response, Stream output, long limit,
        CancellationToken cancel, bool gzip = false)
    {
        if (response.Content.Headers.ContentLength > limit) throw new IOException("ModDB response exceeds the size limit.");
        await using var raw = await response.Content.ReadAsStreamAsync(cancel);
        await using var decoded = gzip ? new GZipStream(raw, CompressionMode.Decompress, leaveOpen: true) : null;
        var stream = decoded ?? raw;
        var buffer = new byte[65536];
        long total = 0;
        int count;
        while ((count = await stream.ReadAsync(buffer, cancel)) > 0)
        {
            total += count;
            if (total > limit) throw new IOException("ModDB response exceeds the size limit.");
            await output.WriteAsync(buffer.AsMemory(0, count), cancel);
        }
    }

    private static bool Property(JsonElement value, string key, JsonValueKind kind, out JsonElement property)
    {
        property = default;
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out property)
            && property.ValueKind == kind;
    }

    private static string? Text(JsonElement value, string key) =>
        Property(value, key, JsonValueKind.String, out var property) ? property.GetString() : null;

    private static bool ValidHost(Uri uri, string host) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.IdnHost == host;

    private static string PlainText(string? html, int limit = 1_800, int markupLimit = 12_000)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var markup = html[..Math.Min(html.Length, markupLimit)];
        var lines = Regex.Replace(markup, @"<(?:br\b[^>]*|/(?:p|h[1-6]|li|div|blockquote|pre)\s*)>", "\n",
            RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
        var text = WebUtility.HtmlDecode(Regex.Replace(lines, "<[^>]*>", "", RegexOptions.NonBacktracking));
        text = string.Join("\n\n", text.Split('\n')
            .Select(line => Regex.Replace(line, @"\s+", " ", RegexOptions.NonBacktracking).Trim())
            .Where(line => line.Length > 0));
        if (text.Length <= limit && markup.Length == html.Length) return text;
        var end = Math.Min(limit - 1, text.Length);
        if (end > 0 && char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end].TrimEnd() + "…";
    }

    public void Dispose() => client.Dispose();
}
