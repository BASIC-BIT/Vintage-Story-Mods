using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ProperVersion;

namespace ModDbUpdater;

internal sealed record Release(int Id, int FileId, string Version, string Tag, string? Changelog);

internal sealed class ModDb : IDisposable
{
    private static readonly Uri Site = new("https://mods.vintagestory.at/");
    private const string DownloadHost = "moddbcdn.vintagestory.at";
    private const int MetadataLimit = 8 * 1024 * 1024;
    private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    internal ModDb() => client.DefaultRequestHeaders.UserAgent.ParseAdd("VintageStory-ModDBUpdater/0.1");

    internal static bool Stable(string? version, out SemVer parsed)
    {
        parsed = null!;
        return !string.IsNullOrEmpty(version) && version.Length <= 80
            && SemVer.TryParse(version.TrimStart('v'), out parsed)
            && parsed.PreReleaseIdentifiers.Length == 0;
    }

    internal static bool ValidId(string id) => id.Length is > 0 and <= 80
        && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');

    internal async Task<(Release[] Exact, string? Advisory)> Releases(string id, string installed, string game,
        CancellationToken cancel)
    {
        if (!ValidId(id) || !Stable(installed, out var current) || !Stable(game, out var gamePatch))
            return ([], null);
        using var doc = await GetJson(new Uri(Site, $"api/mod/{id}"), cancel);
        if (doc is null) return ([], null);

        var exact = new List<(Release Release, SemVer Version)>();
        var older = new List<(SemVer Version, string Tag)>();
        foreach (var row in doc.RootElement.GetProperty("mod").GetProperty("releases").EnumerateArray())
        {
            if (row.GetProperty("modidstr").GetString() != id) continue;
            var version = row.GetProperty("modversion").GetString();
            if (!Stable(version, out var parsed) || parsed.CompareTo(current) <= 0) continue;
            var tags = row.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()).ToArray();
            if (tags.Any(tag => Stable(tag, out var candidate) && candidate.CompareTo(gamePatch) == 0))
            {
                exact.Add((new Release(row.GetProperty("releaseid").GetInt32(),
                    row.GetProperty("fileid").GetInt32(), version!, game,
                    row.TryGetProperty("changelog", out var notes) ? PlainText(notes.GetString()) : null), parsed));
                continue;
            }
            foreach (var tag in tags)
                if (Stable(tag, out var patch) && patch.CompareTo(gamePatch) < 0)
                    older.Add((parsed, tag!));
        }
        return (exact.OrderByDescending(item => item.Version).Select(item => item.Release).ToArray(),
            older.OrderByDescending(item => item.Version)
                .Select(item => $"{item.Version} tags {item.Tag}.").FirstOrDefault());
    }

    internal async Task<Uri> Resolve(string modId, Release release, CancellationToken cancel)
    {
        var spec = Uri.EscapeDataString($"{modId}@{release.Version}");
        using var doc = await GetJson(new Uri(Site, $"api/v2/mods/install-information?ids={spec}"), cancel)
            ?? throw new InvalidOperationException("ModDB did not find the selected release.");
        if (!doc.RootElement.GetProperty("data").TryGetProperty(modId, out var exact)
            || exact.TryGetProperty("errorCode", out _) || exact.TryGetProperty("retractionReason", out _)
            || !exact.TryGetProperty("fileUrl", out var fileUrl) || fileUrl.ValueKind != JsonValueKind.String
            || !exact.TryGetProperty("fileName", out var name)
            || name.GetString()?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidOperationException("ModDB does not offer an eligible ZIP for the exact release.");

        var uri = new Uri(Site, fileUrl.GetString()!);
        if (!ValidHost(uri, Site.Host) ||
            !uri.AbsolutePath.StartsWith($"/download/{release.FileId}/", StringComparison.Ordinal))
            throw new InvalidOperationException("ModDB's release list and exact installer disagree on the download.");
        return uri;
    }

    internal async Task Download(Uri uri, string path, CancellationToken cancel)
    {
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
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await CopyBounded(response, target, Archive.DownloadLimit, cancel);
            target.Flush(flushToDisk: true);
            return;
        }
        throw new InvalidOperationException("Too many ModDB download redirects.");
    }

    private async Task<JsonDocument?> GetJson(Uri uri, CancellationToken cancel)
    {
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var memory = new MemoryStream();
        await CopyBounded(response, memory, MetadataLimit, cancel);
        memory.Position = 0;
        return await JsonDocument.ParseAsync(memory, cancellationToken: cancel);
    }

    private static async Task CopyBounded(HttpResponseMessage response, Stream output, long limit, CancellationToken cancel)
    {
        if (response.Content.Headers.ContentLength > limit) throw new IOException("ModDB response exceeds the size limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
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

    private static bool ValidHost(Uri uri, string host) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.IdnHost == host;

    private static string PlainText(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var markup = html[..Math.Min(html.Length, 12000)];
        var decoded = WebUtility.HtmlDecode(markup);
        var text = Regex.Replace(decoded, "<[^>]*>", " ", RegexOptions.NonBacktracking);
        text = Regex.Replace(text, @"\s+", " ", RegexOptions.NonBacktracking).Trim();
        return text[..Math.Min(text.Length, 1800)];
    }

    public void Dispose() => client.Dispose();
}
