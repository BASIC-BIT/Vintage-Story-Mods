using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace BasicModManager.Tests;

public sealed class ModDbTests
{
    private static readonly Release Candidate = new(100, 200, "2.0.0", "1.22.7", null);

    [Fact]
    public async Task ReleaseListSkipsMalformedRowsAndKeepsExactStableRelease()
    {
        const string json = """
            {"mod":{"name":"  Readable Mod Name  ","releases":[null,{"modidstr":"probe","modversion":"3.0.0","releaseid":101,"fileid":201,"tags":null},
            {"modidstr":"probe","modversion":"4.0.0","releaseid":"bad","fileid":202,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"3.0.0-rc.1","releaseid":102,"fileid":203,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"2.0.0","releaseid":100,"fileid":200,"filename":"probe.zip","tags":["1.22.7",null],"changelog":7}]}}
            """;
        using var client = new ModDb(new Handler(_ => Json(json)));
        var releases = await client.Releases("probe", "1.0.0", "1.22.7", TestContext.Current.CancellationToken);
        Assert.Equal("Readable Mod Name", releases.Name);
        Assert.Equal(100, Assert.Single(releases.Exact).Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1.0.0")]
    [InlineData("3.0.0")]
    public async Task ClientOnlyReleasesRemainReadableButCannotStartAServerTrial(string? installed)
    {
        const string json = """
            {"mod":{"side":"Client","releases":[{"modidstr":"probe","modversion":"2.0.0","releaseid":100,"fileid":200,
            "filename":"probe.zip","tags":["1.22.7"],"changelog":"New setting."}]}}
            """;
        using var client = new ModDb(new Handler(_ => Json(json)));
        var releases = await client.Releases("probe", installed, "1.22.7", TestContext.Current.CancellationToken);
        Assert.Empty(releases.Exact);
        Assert.Empty(releases.Downgrades);
        var listing = Assert.Single(releases.Catalog);
        Assert.Equal("Client only", listing.BlockReason);
        Assert.Equal("New setting.", listing.Release.Changelog);
    }

    [Fact]
    public async Task ReleaseNotesKeepParagraphsAndDisplayEscapedMarkupLiterally()
    {
        const string json = """
            {"mod":{"releases":[{"modidstr":"probe","modversion":"2.0.0","releaseid":100,"fileid":200,"filename":"probe.zip",
            "tags":["1.22.7"],"changelog":"<h3>Changes</h3><p>Supports &lt;stone&gt;.<br>Fixes <b>lighting</b>.</p>"}]}}
            """;
        using var client = new ModDb(new Handler(_ => Json(json)));
        var releases = await client.Releases("probe", "1.0.0", "1.22.7", TestContext.Current.CancellationToken);
        Assert.Equal("Changes\n\nSupports <stone>.\n\nFixes lighting.", Assert.Single(releases.Exact).Changelog);
    }

    [Fact]
    public async Task CatalogOffersAnExactNonLatestUpdateAndKeepsOtherReleasesBrowsable()
    {
        const string json = """
            {"mod":{"releases":[
            {"modidstr":"probe","modversion":"1.0.0","releaseid":1,"fileid":101,"tags":["1.22.7"],"changelog":"An older release."},
            {"modidstr":"probe","modversion":"2.0.0","releaseid":2,"fileid":102,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"3.0.0","releaseid":3,"fileid":103,"filename":"probe.zip","tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"4.0.0","releaseid":4,"fileid":104,"filename":"probe.zip","tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"5.0.0-rc.1","releaseid":5,"fileid":105,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"6.0.0","releaseid":6,"fileid":106,"tags":["1.22.6"]},
            {"modidstr":"probe","modversion":"7.0.0","releaseid":7,"fileid":107,"tags":["1.22.7"],"retractionReason":"Withdrawn"},
            {"modidstr":"probe","modversion":"8.0.0","releaseid":8,"fileid":108},
            {"modidstr":"probe","modversion":"8.1.0","releaseid":10,"fileid":110,"filename":"probe.rar","tags":["1.22.7"]},
            {"modidstr":"anothermod","modversion":"9.0.0","releaseid":9,"fileid":109,"tags":["1.22.7"]}
            ]}}
            """;
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath == "/api/mod/probe" ? Json(json)
            : Json("""{"data":{"probe":{"fileName":"probe-3.0.0.zip","fileUrl":"/download/103/probe.zip"}}}"""));
        using var client = new ModDb(handler);
        var cancellation = TestContext.Current.CancellationToken;
        var releases = await client.Releases("probe", "2.0.0", "1.22.7", cancellation);

        Assert.Equal([4, 3], releases.Exact.Select(release => release.Id));
        Assert.Equal([10, 8, 7, 6, 5, 4, 3, 2, 1], releases.Catalog.Select(item => item.Release.Id));
        Assert.Equal(["ZIP unavailable", "Game version unlisted", "Retracted", "Different game version", "Prerelease", null, null, "Installed", "Older than installed"],
            releases.Catalog.Select(item => item.BlockReason));
        Assert.Equal("An older release.", releases.Catalog[^1].Release.Changelog);

        var choice = releases.Exact.Single(release => release.Id == 3);
        var uri = await client.Resolve("probe", choice, cancellation);
        Assert.Equal("/download/103/probe.zip", uri.AbsolutePath);
        Assert.Equal("?ids=probe%403.0.0", handler.Requests[^1].Query);
    }

    [Theory]
    [InlineData("/download/201/probe.zip")]
    [InlineData("https://example.invalid/download/200/probe.zip")]
    [InlineData("http://mods.vintagestory.at/download/200/probe.zip")]
    [InlineData("https://guest@mods.vintagestory.at/download/200/probe.zip")]
    [InlineData("https://mods.vintagestory.at:444/download/200/probe.zip")]
    public async Task ExactInstallRejectsWrongFileOrOrigin(string url)
    {
        var row = new { data = new { probe = new { fileName = "probe.zip", fileUrl = url } } };
        using var client = new ModDb(new Handler(_ => Json(JsonSerializer.Serialize(row))));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Resolve("probe", Candidate, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExactInstallerMayReturnTheOfficialRelativeDownload()
    {
        using var handler = new Handler(_ => Json("""
            {"data":{"probe":{"fileName":"probe.zip","fileUrl":"/download/200/probe.zip"}}}
            """));
        using var client = new ModDb(handler);
        var release = await client.Resolve("probe", Candidate, TestContext.Current.CancellationToken);
        Assert.Equal("https://mods.vintagestory.at/download/200/probe.zip", release.AbsoluteUri);
        Assert.Equal("?ids=probe%402.0.0", Assert.Single(handler.Requests).Query);
    }

    [Theory]
    [InlineData("https://example.invalid/candidate.zip")]
    [InlineData("http://moddbcdn.vintagestory.at/candidate.zip")]
    [InlineData("https://guest@moddbcdn.vintagestory.at/candidate.zip")]
    [InlineData("https://moddbcdn.vintagestory.at:9999/candidate.zip")]
    public async Task DownloadRejectsUnsafeRedirectBeforeIssuingAnotherRequest(string target)
    {
        using var handler = new Handler(_ => Redirect(target));
        using var client = new ModDb(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Download(new Uri("https://mods.vintagestory.at/download/200/probe.zip"),
                "unused-test-path", TestContext.Current.CancellationToken));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DownloadRejectsOversizedContentBeforeCreatingAStagedFile()
    {
        using var handler = new Handler(_ =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentLength = Archive.DownloadLimit + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var client = new ModDb(handler);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.zip");
        await Assert.ThrowsAsync<IOException>(() =>
            client.Download(new Uri("https://mods.vintagestory.at/download/200/probe.zip"),
                path, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(path));
    }


    [Fact]
    public async Task DownloadStopsAtRedirectLimit()
    {
        using var handler = new Handler(_ => Redirect("https://moddbcdn.vintagestory.at/candidate.zip"));
        using var client = new ModDb(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Download(new Uri("https://mods.vintagestory.at/download/200/probe.zip"),
                "unused-test-path", TestContext.Current.CancellationToken));
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task SearchUsesVerifiedFiltersAndPagesTheReturnedRows()
    {
        using var handler = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/tags")
                return Json("""{"statuscode":"200","tags":[{"tagid":42,"name":"Utility"}]}""");
            if (request.RequestUri.AbsolutePath == "/api/gameversions")
                return Json("""{"statuscode":"200","gameversions":[{"tagid":-281569466515455,"name":"1.22.7"}]}""");
            var rows = Enumerable.Range(1, 14).Select(i => new
            {
                modid = i,
                assetid = 100 + i,
                name = $"Probe {i}",
                modidstrs = new[] { $"probe{i}" },
                author = "Builder",
                summary = "Literal <name>",
                side = "both",
                tags = new[] { "Utility" }
            });
            return Json(JsonSerializer.Serialize(new { statuscode = "200", mods = rows }));
        });
        using var client = new ModDb(handler);
        var cancel = TestContext.Current.CancellationToken;

        var query = new UpdateRequest { SearchText = "probe & more", TagIds = [42, 42], Sort = "Follows" };
        var first = await client.Search(query, "1.22.7", cancel);
        Assert.True(first.HasMore);
        Assert.Equal(12, first.Mods.Length);
        query.Cursor = first.NextCursor;
        query.Page = 2;
        var result = await client.Search(query, "1.22.7", cancel);

        Assert.Equal(1, result.Page);
        Assert.Equal(14, result.Total);
        Assert.Equal(["probe13", "probe14"], result.Mods.Select(mod => mod.Id));
        Assert.Equal("https://mods.vintagestory.at/show/mod/113", result.Mods[0].PublicUrl);
        Assert.Equal("Literal <name>", result.Mods[0].Summary);
        Assert.False(result.HasMore);
        Assert.False(result.Truncated);
        Assert.Equal(["?limit=13&orderby=follows&orderdirection=desc&gv=1.22.7&tagids%5B%5D=42&text=probe%20%26%20more",
            "?limit=25&orderby=follows&orderdirection=desc&gv=1.22.7&tagids%5B%5D=42&text=probe%20%26%20more"],
            handler.Requests.Where(uri => uri.AbsolutePath == "/api/mods").Select(uri => uri.Query));
        Assert.DoesNotContain(handler.Requests, uri => uri.Query.Contains("gameversion="));
    }

    [Fact]
    public async Task ExactDependencyIdAndNameComeFirstAcrossPagesWithoutReorderingOtherMatches()
    {
        var rows = Enumerable.Range(1, 14).Select(i => new
        {
            modid = i,
            assetid = 100 + i,
            name = i == 13 ? "Sample" : $"Related result {i}",
            modidstrs = new[] { i == 14 ? "sample" : $"related{i}" }
        });
        using var handler = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/mods")
                return Json(JsonSerializer.Serialize(new { statuscode = "200", mods = rows }));
            var next = request.RequestUri.Query.Contains("cursor%5B%5D=");
            return Cards(next ? [113, 114] : Enumerable.Range(101, 12), next ? 0 : 12);
        });
        using var client = new ModDb(handler);
        var cancel = TestContext.Current.CancellationToken;
        var first = await client.Search(new() { SearchText = "  SAMPLE  ", AllGameVersions = true }, "", cancel);
        var second = await client.Search(new() { SearchText = "sample", AllGameVersions = true, Page = 2, Cursor = first.NextCursor }, "", cancel);
        var downloads = await client.Search(new() { SearchText = "sample", AllGameVersions = true, Sort = "Downloads" }, "", cancel);

        Assert.Equal(["sample", "related13", "related1"], first.Mods.Take(3).Select(mod => mod.Id));
        Assert.Equal(["related11", "related12"], second.Mods.Select(mod => mod.Id));
        Assert.Equal(14, first.Mods.Concat(second.Mods).Select(mod => mod.Id).Distinct().Count());
        Assert.Equal("related1", downloads.Mods[0].Id);
    }

    [Fact]
    public async Task CatalogPagesBeyond240FetchOnlyRequestedPagesWithoutGameLookup()
    {
        var rows = Enumerable.Range(1, 241).Select(i => new
        {
            modid = i,
            assetid = i,
            name = $"Probe {i}",
            modidstrs = new[] { $"probe{i}" }
        }).ToArray();
        using var handler = new Handler(request =>
        {
            var uri = request.RequestUri!;
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            if (uri.AbsolutePath == "/list/mod")
            {
                Assert.Equal("12", query["limit"]);
                var start = int.Parse(query.GetValues("cursor[]")?[1] ?? "0");
                return Cards(rows.Skip(start).Take(12).Select(item => item.assetid), start < 240 ? start + 12 : 0);
            }
            Assert.Equal("/api/mods", uri.AbsolutePath);
            var limit = int.Parse(query["limit"]!);
            Assert.InRange(limit, 1, 24);
            var matches = rows.Where(item => query["text"] is not { } text || item.name == text).Take(limit);
            return Json(JsonSerializer.Serialize(new { statuscode = "200", mods = matches }));
        });
        using var client = new ModDb(handler);
        var query = new UpdateRequest { AllGameVersions = true, Sort = "Newest" };
        var cancel = TestContext.Current.CancellationToken;
        var seen = new List<string>();
        for (var page = 1; page <= 21; page++)
        {
            query.Page = page;
            var result = await client.Search(query, "", cancel);
            Assert.Equal(page - 1, result.Page);
            Assert.Equal(page < 21 ? -1 : 241, result.Total);
            Assert.Equal(page < 21, result.HasMore);
            Assert.False(result.Truncated);
            Assert.Equal(page, handler.Requests.Count(uri => uri.AbsolutePath == "/list/mod"));
            seen.AddRange(result.Mods.Select(mod => mod.Id));
            var count = handler.Requests.Count;
            Assert.Same(result, await client.Search(query, "", cancel));
            Assert.Equal(count, handler.Requests.Count);
            query.Cursor = result.NextCursor;
        }
        Assert.Equal(Enumerable.Range(1, 241).Select(i => $"probe{i}"), seen);
    }

    [Fact]
    public async Task ContinuationsAreBoundToOneQueryAndCannotSkipAhead()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath == "/list/mod"
            ? Cards([11], 1) : Json("""{"statuscode":200,"mods":[{"modid":1,"assetid":11,"name":"First"}]}"""));
        using var client = new ModDb(handler);
        var query = new UpdateRequest { AllGameVersions = true };
        Task<ModDbCatalogPage> Search() => client.Search(query, "", TestContext.Current.CancellationToken);
        var first = await Search();
        Assert.Equal(-1, first.Total);
        var count = handler.Requests.Count;
        query.Page = 2;
        await Assert.ThrowsAsync<InvalidOperationException>(Search);
        query.Cursor = "&cursor[]=x&cursor[]=1&cursor[]=0";
        await Assert.ThrowsAsync<InvalidOperationException>(Search);
        query.Cursor = first.NextCursor;
        query.Side = "server";
        await Assert.ThrowsAsync<InvalidOperationException>(Search);
        query.Side = "";
        query.Page = 300;
        await Assert.ThrowsAsync<InvalidOperationException>(Search);
        query.Page = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(Search);
        query.Cursor = "";
        Assert.Same(first, await Search());
        Assert.Equal(count, handler.Requests.Count);
    }

    [Fact]
    public async Task MovingListingsDoNotRepeatAndAnEmptyLastPageClosesThePager()
    {
        var pages = 0;
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath == "/list/mod"
            ? ++pages switch { 1 => Cards([11, 12], 2), 2 => Cards([12, 13], 3), _ => Cards([]) }
            : Json("""
                {"statuscode":200,"mods":[{"modid":1,"assetid":11,"name":"First"},
                 {"modid":2,"assetid":12,"name":"Middle"},{"modid":3,"assetid":13,"name":"Last"}]}
                """));
        using var client = new ModDb(handler);
        var query = new UpdateRequest { AllGameVersions = true };
        Task<ModDbCatalogPage> Search() => client.Search(query, "", TestContext.Current.CancellationToken);
        var first = await Search();
        query.Cursor = first.NextCursor;
        query.Page = 2;
        var middle = await Search();
        Assert.Equal(3, Assert.Single(middle.Mods).ModId);
        query.Cursor = middle.NextCursor;
        query.Page = 3;
        var last = await Search();
        Assert.Equal(middle.Page, last.Page);
        Assert.Equal(middle.Mods, last.Mods);
        Assert.False(last.HasMore);
        Assert.Empty(last.NextCursor);
        query.Cursor = first.NextCursor;
        query.Page = 2;
        Assert.Same(last, await Search());
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task CatalogPrefersAnOfficialEmbedOverAFullWebsiteImage()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath == "/list/mod" ? Json("""
            <div class="mod published"><a href="/example"><img src="https://moddbcdn.vintagestory.at/full.gif" alt="Mod Thumbnail" loading="lazy"></a><h4>Example</h4></div>
            """) : Json("""
            {"statuscode":200,"mods":[{"modid":1,"assetid":11,"name":"Example","urlalias":"example",
              "logo":"https://moddbcdn.vintagestory.at/preview.gif"}]}
            """));
        using var client = new ModDb(handler);
        var page = await client.Search(new() { AllGameVersions = true }, "", TestContext.Current.CancellationToken);
        Assert.Equal("https://moddbcdn.vintagestory.at/preview.gif", Assert.Single(page.Mods).LogoUrl);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task ThrottledTitleLookupKeepsVerifiedCardsAndStopsRequestingMoreTitles()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/list/mod" => Cards(Enumerable.Range(11, 12)),
            "/api/mods" when request.RequestUri.Query.Contains("text=") => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            _ => Json("""{"statuscode":200,"mods":[{"modid":1,"assetid":11,"modidstrs":["verified"],"name":"One"}]}""")
        });
        using var client = new ModDb(handler);
        var page = await client.Search(new() { AllGameVersions = true }, "", TestContext.Current.CancellationToken);
        Assert.Equal("verified", page.Mods[0].Id);
        Assert.Equal(11, page.Mods.Count(item => item.Category == "link"));
        Assert.InRange(handler.Requests.Count, 3, 5);
    }

    [Fact]
    public async Task LegacyCardsResolveShortenedTitlesAndDoNotTrustAnUnrelatedApiIdOrImage()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/list/mod" => Json("""
                <div class="mod published legacy"><a href="/matches"><img src="https://moddbcdn.vintagestory.at/card.png" alt="Mod Thumbnail" loading="lazy"></a><h4>One &amp; Two...</h4></div>
                <div class="mod published"><a href="/missing"><img src="https://elsewhere.example/other.png" alt="Mod Thumbnail" loading="lazy"></a><h4>Unlisted</h4></div>
                """),
            "/api/mods" when request.RequestUri.Query.Contains("text=One%20%26%20Two") => Json("""
                {"statuscode":200,"mods":[{"modid":2,"assetid":23,"modidstrs":["verified"],
                   "name":"One & Two and More","urlalias":"matches"}]}
                """),
            "/api/mods" => Json("""
                {"statuscode":200,"mods":[{"modid":1,"assetid":11,"modidstrs":["wrong"],"name":"Unlisted","urlalias":"elsewhere"}]}
                """),
            _ => throw new InvalidOperationException("Unexpected lookup.")
        });
        using var client = new ModDb(handler);
        var cancel = TestContext.Current.CancellationToken;
        var result = await client.Search(new() { AllGameVersions = true }, "", cancel);
        var shown = await client.WithArtwork(result.Mods, cancel);
        Assert.Equal("verified", shown[0].Id);
        Assert.Equal("https://moddbcdn.vintagestory.at/card.png", shown[0].LogoUrl);
        Assert.Equal("link", shown[1].Category);
        Assert.False(ModDb.ValidId(shown[1].Id));
        Assert.Null(shown[1].LogoUrl);
        Assert.Equal("https://mods.vintagestory.at/missing", shown[1].PublicUrl);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Theory]
    [InlineData("1.22.7", "both", "alias", 1)]
    [InlineData("1.22.6", "both", "alias", 0)]
    [InlineData("1.22.7", "client", "alias", 0)]
    [InlineData("1.22.7", "both", "another", 0)]
    public async Task ExactIdFallbackRequiresMatchingReleaseAndFilters(string game, string side, string alias, int count)
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/list/mod" => Cards([]),
            "/api/gameversions" => Json("""{"statuscode":200,"gameversions":[{"name":"1.22.7"}]}"""),
            "/api/mods" => Json("""{"statuscode":200,"mods":[]}"""),
            "/api/mod/alias" => Json(JsonSerializer.Serialize(new
            {
                mod = new
                {
                    modid = 1,
                    assetid = 11,
                    name = "Alias Mod",
                    text = "<p>First sentence.</p><p>More detail.</p>",
                    side,
                    releases = new[] { new { modidstr = alias, tags = new[] { game } } }
                }
            })),
            "/api/authors" => Json("""{"statuscode":200,"authors":[]}"""),
            "/api/tags" => Json("""{"statuscode":200,"tags":[]}"""),
            _ => throw new InvalidOperationException("Unexpected lookup.")
        });
        using var client = new ModDb(handler);
        var result = await client.Search(new() { SearchText = "Alias", Side = "both" }, "1.22.7",
            TestContext.Current.CancellationToken);
        Assert.Equal(count, result.Total);
        if (count > 0)
        {
            var match = Assert.Single(result.Mods);
            Assert.Equal("alias", match.Id);
            Assert.Equal("First sentence. More detail.", match.Summary);
        }
        else Assert.Empty(result.Mods);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicPagesAcceptGzipAndBoundTheDecodedSize(bool oversized)
    {
        using var handler = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/mods")
            {
                Assert.Empty(request.Headers.AcceptEncoding);
                return Json("""{"statuscode":200,"mods":[{"modid":1,"assetid":11,"name":"Example"}]}""");
            }
            Assert.Equal("gzip", Assert.Single(request.Headers.AcceptEncoding).Value);
            using var data = new MemoryStream();
            using (var gzip = new System.IO.Compression.GZipStream(data, System.IO.Compression.CompressionMode.Compress, true))
            {
                gzip.Write(Encoding.UTF8.GetBytes("""<div class="mod published"><a href="/show/mod/11"></a></div>"""));
                if (oversized) gzip.Write(new byte[512 * 1024]);
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data.ToArray()) };
            response.Content.Headers.ContentEncoding.Add("gzip");
            return response;
        });
        using var client = new ModDb(handler);
        Task<ModDbCatalogPage> Search() => client.Search(new() { AllGameVersions = true }, "",
            TestContext.Current.CancellationToken);
        if (oversized)
        {
            await Assert.ThrowsAsync<IOException>(Search);
            Assert.Single(handler.Requests);
        }
        else Assert.Equal("Example", Assert.Single((await Search()).Mods).Name);
    }

    [Fact]
    public async Task UnknownGameVersionDoesNotFallBackToAllVersions()
    {
        using var handler = new Handler(_ => Json("""{"statuscode":"200","gameversions":[]}"""));
        using var client = new ModDb(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Search(new(), "1.22.7", TestContext.Current.CancellationToken));

        Assert.Equal("/api/gameversions", Assert.Single(handler.Requests).AbsolutePath);
    }

    [Theory]
    [InlineData("https://moddbcdn.vintagestory.at/cover.png", true)]
    [InlineData("https://mods.vintagestory.at/web/img/example.JPG", true)]
    [InlineData("https://moddbcdn.vintagestory.at/gallery.webp", true)]
    [InlineData("https://other.example/cover.jpg", false)]
    [InlineData("http://moddbcdn.vintagestory.at/cover.png", false)]
    [InlineData("https://mods.vintagestory.at/download/123/file.zip", false)]
    [InlineData("https://mods.vintagestory.at:444/cover.png", false)]
    public void AutomaticArtworkUsesOfficialImageUrlsOnly(string url, bool allowed)
    {
        Assert.Equal(allowed, ModDb.ImageUri(url) is not null);
    }

    [Fact]
    public async Task CatalogDetailsUseLiteralDescriptionAndOfficialMedia()
    {
        const string json = """
            {"statuscode":"200","mod":{"name":"Probe","assetid":9551,"urlalias":"../bad","author":"Builder",
            "text":"<p>For &lt;stone&gt;.</p><p><a href='https://other.example/'>Guide</a></p>","side":"both",
            "tags":["Utility","Utility"],"logofile":"https://other.example/logo.png",
            "screenshots":[{"thumbnailfilename":"http://moddbcdn.vintagestory.at/insecure.png"},
            {"thumbnailfilename":"https://moddbcdn.vintagestory.at:444/bad.png"},
            {"thumbnailfilename":"https://moddbcdn.vintagestory.at/thumb.png","mainfile":"https://moddbcdn.vintagestory.at/main.png"}]}}
            """;
        using var client = new ModDb(new Handler(_ => Json(json)));

        var detail = await client.Details("probe", TestContext.Current.CancellationToken);

        Assert.NotNull(detail);
        Assert.Equal("For <stone>.\n\nGuide", detail.Description);
        Assert.Equal("https://mods.vintagestory.at/show/mod/9551", detail.PublicUrl);
        Assert.Null(detail.LogoUrl);
        Assert.Equal(["https://moddbcdn.vintagestory.at/main.png"], detail.ImageUrls);
        Assert.Equal(["Utility"], detail.Tags);
    }

    [Fact]
    public async Task MissingCatalogImagesUseOfficialCardOrScreenshotOnlyForTheCurrentPage()
    {
        var rows = Enumerable.Range(1, 13).Select(id => new
        {
            modid = id,
            assetid = id + 20,
            name = $"Artwork {id}",
            logo = id is 2 or 6 or 7 or 9 or 12 or 13 ? null : "https://moddbcdn.vintagestory.at/index.jpg"
        });
        var handler = new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/list/mod" => Cards(Enumerable.Range(21, 12), 12),
            "/api/mods" => Json(JsonSerializer.Serialize(new { statuscode = 200, mods = rows })),
            "/api/mod/2" => Json("""
                {"mod":{"modid":2,"logofiledb":"https://moddbcdn.vintagestory.at/card.png",
                  "screenshots":[{"mainfile":"https://moddbcdn.vintagestory.at/unused.jpg"}]}}
                """),
            "/api/mod/6" => Json("""
                {"mod":{"modid":6,"logofile":"https://other.example/missing.jpg",
                  "screenshots":[{"mainfile":"https://other.example/shot.jpg"},{"mainfile":"https://moddbcdn.vintagestory.at/game.png","thumbnailfilename":"https://moddbcdn.vintagestory.at/small.png"}]}}
                """),
            "/api/mod/7" => Json("""{"mod":{"modid":7,"screenshots":[]}}"""),
            "/api/mod/9" => Json("""{"mod":{"modid":90,"logofiledb":"https://moddbcdn.vintagestory.at/wrong.png"}}"""),
            "/api/mod/12" => Json("not JSON"),
            _ => throw new InvalidOperationException("Fetched artwork for an unexpected listing.")
        });
        using var client = new ModDb(handler);
        var cancel = TestContext.Current.CancellationToken;
        var page = await client.Search(new() { AllGameVersions = true }, "", cancel);
        var enriched = await client.WithArtwork(page.Mods, cancel);

        Assert.Equal(12, enriched.Length);
        Assert.Equal("https://moddbcdn.vintagestory.at/index.jpg", enriched[0].LogoUrl);
        Assert.Equal("https://moddbcdn.vintagestory.at/card.png", enriched[1].LogoUrl);
        Assert.Equal("https://moddbcdn.vintagestory.at/small.png", enriched[5].LogoUrl);
        Assert.Null(enriched[6].LogoUrl);
        Assert.Null(enriched[8].LogoUrl);
        Assert.Null(enriched[11].LogoUrl);
        Assert.Null(page.Mods[1].LogoUrl);
        Assert.Equal(7, handler.Requests.Count);
        var repeated = await client.WithArtwork(page.Mods, cancel);
        Assert.Equal(enriched, repeated);
        Assert.Equal(9, handler.Requests.Count);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.WithArtwork(page.Mods, stopped.Token));
    }

    [Fact]
    public async Task CatalogMatchesIdsAuthorsTagsAndSideWithoutDuplicatingAListing()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/tags" => Json("""{"statuscode":200,"tags":[{"tagid":7,"name":"Map"},{"tagid":9,"name":"Utility"}]}"""),
            "/api/gameversions" => Json("""{"statuscode":"200","gameversions":[{"name":"1.22.6"},{"name":"1.22.7"}]}"""),
            "/list/mod" when request.RequestUri.Query.Contains("userid=123") => Cards([12, 11]),
            "/list/mod" when request.RequestUri.Query.Contains("text=") => Cards([]),
            "/list/mod" => request.RequestUri.Query.Contains("c=e") ? Cards([13]) : Cards([11]),
            "/api/authors" => Json("""{"statuscode":200,"authors":[{"userid":123,"name":"Rain"}]}"""),
            "/api/mod/rightid" => Json("""
                {"mod":{"modid":1,"assetid":11,"name":"Zebra","author":"Rain","tags":["Map"],"side":"server",
                  "releases":[{"modidstr":"oldid"},{"modidstr":"rightid","tags":["1.22.6"]}]}}
                """),
            "/api/mod/map" or "/api/mod/rain" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ when request.RequestUri.Query.Contains("text=") => Json("""{"statuscode":200,"mods":[]}"""),
            _ when request.RequestUri.Query.Contains("tagids%5B%5D=7") => Json("""
                {"statuscode":200,"mods":[
                  {"modid":1,"assetid":11,"modidstrs":["oldid","rightid"],"name":"Zebra","author":"Rain","tags":["Map"],"side":"server"}]}
                """),
            _ => Json("""
                {"statuscode":200,"mods":[
                  {"modid":1,"assetid":11,"modidstrs":["oldid","rightid"],"name":"Zebra","author":"Rain","tags":["Map"],"side":"server","downloads":15},
                  {"modid":2,"assetid":12,"modidstrs":["other"],"name":"Alpha","author":"Rain","tags":["Utility"],"side":"both","downloads":22},
                  {"modid":3,"assetid":13,"modidstrs":[],"name":"Editor","type":"externaltool","author":"Storm","side":"client"}]}
                """)
        });
        using var client = new ModDb(handler);
        var query = new UpdateRequest
        {
            SearchText = "Rain",
            GameVersions = ["1.22.7", "1.22.6"],
            TagIds = [7, 9],
            Sort = "Name",
            Ascending = true
        };
        Task<ModDbCatalogPage> Search() => client.Search(query, "1.22.7", TestContext.Current.CancellationToken);
        var authors = await Search();
        Assert.Equal(["Alpha", "Zebra"], authors.Mods.Select(item => item.Name));
        Assert.Contains(handler.Requests, uri => uri.Query.Contains("gameversions%5B%5D=1.22.6&gameversions%5B%5D=1.22.7"));
        query.SearchText = "RIGHTID";
        Assert.Equal("rightid", Assert.Single((await Search()).Mods).Id);
        query.SearchText = "map";
        query.Side = "both";
        Assert.Empty((await Search()).Mods);
        query.Side = "server";
        Assert.Equal("Zebra", Assert.Single((await Search()).Mods).Name);
        query.Category = "e";
        query.Side = query.SearchText = "";
        query.TagIds = [];
        var tool = Assert.Single((await Search()).Mods);
        Assert.False(ModDb.ValidId(tool.Id));
        Assert.Equal("https://mods.vintagestory.at/show/mod/13", tool.PublicUrl);
    }

    [Fact]
    public async Task ContributorAndFileTypeUsePublicCardOrderAndOnlyIdsInTheApi()
    {
        using var handler = new Handler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/v2/users/by-name/Rain") return Json("""{"CAFE":"Rain","FEED":"Rain2"}""");
            if (uri.AbsolutePath == "/api/mods")
                return Json("""
                    {"statuscode":200,"mods":[{"modid":1,"assetid":11,"modidstrs":["forest"],"name":"Forest","urlalias":"forest"},
                      {"modid":2,"assetid":12,"modidstrs":["sky"],"name":"Sky"}]}
                    """);
            Assert.Equal("mods.vintagestory.at", uri.Host);
            Assert.Contains("a=CAFE", uri.Query);
            Assert.Contains("t=d", uri.Query);
            Assert.Contains("side=server", uri.Query);
            var next = uri.Query.Contains("cursor%5B%5D=");
            var href = next ? "/forest" : "/show/mod/12";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"<div class=\"mod published\">\n<a href=\"{href}\"></a></div>")
            };
            if (!next) response.Headers.Add("X-Fetch-Cursor", "&cursor[]=Air%20B&cursor[]=12&cursor[]=0");
            return response;
        });
        using var client = new ModDb(handler);
        var query = new UpdateRequest { Contributor = "Rain", Category = "d", Side = "server", AllGameVersions = true };
        var cancel = TestContext.Current.CancellationToken;
        var first = await client.Search(query, "", cancel);
        Assert.Equal("sky", Assert.Single(first.Mods).Id);
        Assert.True(first.HasMore);
        query.Cursor = first.NextCursor;
        query.Page = 2;
        var last = await client.Search(query, "", cancel);
        Assert.Equal("forest", Assert.Single(last.Mods).Id);
        Assert.False(last.HasMore);
        Assert.Contains("cursor%5B%5D=Air%20B", handler.Requests[^1].Query);
    }

    [Fact]
    public async Task AnUnrecognizedListingCannotTurnAFileTypeFilterIntoUnfilteredResults()
    {
        using var client = new ModDb(new Handler(request => request.RequestUri!.AbsolutePath == "/api/mods"
            ? Json("""{"statuscode":200,"mods":[]}""") : Json("""{"unknown":"response"}""")));
        await Assert.ThrowsAsync<IOException>(() => client.Search(new() { Category = "c", AllGameVersions = true }, "",
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CatalogTagsUseProviderIds()
    {
        using var client = new ModDb(new Handler(_ => Json("""
            {"statuscode":"200","tags":[{"tagid":77,"name":"Utility"},{"tagid":10,"name":"Gameplay"},
            {"tagid":77,"name":"Duplicate"},{"tagid":-99,"name":"Game version"}]}
            """)));

        var tags = await client.Tags(TestContext.Current.CancellationToken);

        Assert.Equal([new ModDbTag(10, "Gameplay"), new ModDbTag(77, "Utility")], tags);
    }

    [Fact]
    public async Task CatalogOffersInstallAndOlderCandidatesWhenExplicitlyRequested()
    {
        const string json = """
            {"mod":{"releases":[
            {"modidstr":"probe","modversion":"1.1.0","releaseid":1,"fileid":101,"tags":["1.22.7"],"filename":"probe.zip"},
            {"modidstr":"probe","modversion":"1.0.0","releaseid":2,"fileid":102,"tags":["1.22.6"],"filename":"probe.zip"},
            {"modidstr":"probe","modversion":"1.0.1","releaseid":3,"fileid":103,"tags":["1.22.7"],"filename":"probe.zip","retractionReason":"Withdrawn"},
            {"modidstr":"probe","modversion":"1.0.2","releaseid":4,"fileid":104,"tags":["1.22.7"],"filename":"probe.dll"},
            {"modidstr":"probe","modversion":"2.0.0","releaseid":5,"fileid":105,"tags":["1.22.7"],"filename":"probe.zip"},
            {"modidstr":"probe","modversion":"3.0.0","releaseid":6,"fileid":106,"tags":["1.22.7"],"filename":"probe.zip"},
            {"modidstr":"probe","modversion":"3.1.0-rc.1","releaseid":7,"fileid":107,"tags":["1.22.7"],"filename":"probe.zip"}
            ]}}
            """;
        using var client = new ModDb(new Handler(_ => Json(json)));
        var cancel = TestContext.Current.CancellationToken;

        var install = await client.Releases("probe", null, "1.22.7", cancel);
        var installed = await client.Releases("probe", "2.0.0", "1.22.7", cancel);
        var unknown = await client.Releases("probe", "custom", "1.22.7", cancel);

        Assert.Equal([6, 5, 1], install.Exact.Select(release => release.Id));
        Assert.Empty(install.Downgrades);
        Assert.Equal(6, Assert.Single(installed.Exact).Id);
        Assert.Equal(1, Assert.Single(installed.Downgrades).Id);
        Assert.Empty(unknown.Exact);
        Assert.Empty(unknown.Downgrades);
    }

    [Fact]
    public async Task ReleaseListDistinguishesMissingModFromMalformedUpstreamData()
    {
        using var missing = new ModDb(new Handler(_ => Json("""{"statuscode":"404"}""")));
        using var malformed = new ModDb(new Handler(_ => Json("""{"statuscode":"200","mod":{}}""")));
        var cancel = TestContext.Current.CancellationToken;

        Assert.Empty((await missing.Releases("probe", "1.0.0", "1.22.7", cancel)).Catalog);
        await Assert.ThrowsAsync<InvalidDataException>(() => malformed.Releases("probe", "1.0.0", "1.22.7", cancel));
    }

    [Fact]
    public async Task DiscussionMatchesPublicCommentsByAssetAndExplicitReplyLinks()
    {
        var handler = new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/mod/probe" => Json("""{"statuscode":"200","mod":{"modid":202,"assetid":18}}"""),
            "/api/comments/18" => Json("""
                {"statuscode":200,"comments":[
                  {"commentid":22,"assetid":18,"text":"<p>Fixed &amp; tested</p>","created":"2026-11-30 12:00:00"},
                  {"commentid":23,"assetid":18,"text":"<img src='https://example.org/irrelevant' />"},
                  {"commentid":9,"assetid":18,"text":"<p>@First</p><p>New topic</p>"},
                  {"commentid":12,"assetid":18,"text":"Reply"},
                  {"commentid":10,"assetid":18,"text":"Question?"}]}
                """),
            "/show/mod/18" => Json("""
                <div class="comments threaded">
                 <div id="cmt-10" class="editbox comment" data-d="0"><a href="/show/user/abc">First</a><div class="body">ignored</div></div>
                 <div id="cmt-12" class="editbox comment rsp" data-d="1"><a href="/show/user/def">Jane &amp; Co</a><a class="reference" href="#cmt-10">First</a><div class="body"></div></div>
                 <div id="cmt-22" class="editbox comment rsp" data-d="2"><a href="/show/user/abc">First</a><small class="flair flair-author"></small><a class="reference" href="#cmt-12">Jane</a><div class="body"></div></div>
                 <div id="cmt-23" class="editbox comment rsp" data-d="1"><a href="/show/user/xyz">Other</a><a class="reference" href="#cmt-10">First</a><div class="body"></div></div>
                 <div id="cmt-9" class="editbox comment"><a href="/show/user/xyz">Other</a><div class="body"><a class="reference" href="#cmt-10">First</a></div></div>
                </div>
                """),
            _ => throw new InvalidOperationException("Unexpected URL")
        });
        using var db = new ModDb(handler);
        var result = await db.Comments("probe", TestContext.Current.CancellationToken);
        Assert.False(result.Incomplete);
        Assert.Equal([10, 12, 22, 23, 9], result.Comments.Select(c => c.Id));
        Assert.Equal([0, 1, 2, 1, 0], result.Comments.Select(c => c.Depth));
        Assert.Equal([0, 10, 12, 10, 0], result.Comments.Select(c => c.ParentId));
        var reply = result.Comments[2];
        Assert.True(reply.IsModAuthor);
        Assert.Equal("Jane & Co", reply.ReplyTo);
        Assert.Equal("Nov 30, 2026", reply.Date);
        Assert.Equal("Fixed & tested", reply.Body);
        Assert.Equal("[Media on ModDB]", result.Comments[3].Body);
        Assert.All(handler.Requests, url => Assert.Equal("mods.vintagestory.at", url.Host));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task MissingThreadMarkupStillShowsEveryCommentForTheChosenAsset()
    {
        var rows = Enumerable.Range(1, 151).Select(i => new
        {
            commentid = i,
            assetid = i == 150 ? 55 : 45,
            userid = 7,
            text = i == 10 ? new string('a', 15000) : "Comment"
        });
        var handler = new Handler(request => request.RequestUri!.AbsolutePath == "/api/comments/45"
            ? Json(JsonSerializer.Serialize(new { statuscode = 200, comments = rows }))
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var db = new ModDb(handler);
        var result = await db.Comments("@45", TestContext.Current.CancellationToken);
        Assert.True(result.Incomplete);
        Assert.Equal(150, result.Comments.Length);
        Assert.DoesNotContain(result.Comments, item => item.Id == 150);
        Assert.Equal(15000, result.Comments.Single(c => c.Id == 10).Body.Length);
        Assert.All(result.Comments, item => Assert.True(item.ParentId == 0 && item.Author == "User 7"));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public void DiscussionPagesKeepThreadsTogetherAndRetainAllRepliesAcrossLongThreads()
    {
        var items = Enumerable.Range(1, 83).Select(i => new ModComment(i, "Author", "", "Body",
            Depth: i < 17 || i == 22 ? 0 : i < 22 ? i - 17 : i - 22)).ToArray();
        var discussion = new Discussion(items, "");
        var pages = discussion.Pages();
        Assert.Equal(21, items[pages[0]].Length);
        Assert.All(pages, page => Assert.InRange(items[page].Length, 1, 24));
        Assert.Equal(items, pages.SelectMany(page => items[page]).ToArray());
        Assert.Empty(new Discussion([], "").Pages());
    }

    [Fact]
    public async Task HiddenReplyReferenceDoesNotAttachToAnUnrelatedComment()
    {
        using var db = new ModDb(new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/comments/12" => Json("""
                {"statuscode":"200","comments":[{"commentid":5,"assetid":12,"text":"Another thread"},
                  {"commentid":6,"assetid":12,"text":"Answer"}]}
                """),
            _ => Json("""
                <div class="comments threaded">
                 <div id="cmt-5" class="editbox comment"><div class="body"></div></div>
                 <div id="cmt-6" class="editbox comment rsp"><span class="reference">[Reference Hidden]</span><div class="body"></div></div>
                </div>
                """)
        }));
        var discussion = await db.Comments("@12", TestContext.Current.CancellationToken);
        Assert.False(discussion.Incomplete);
        Assert.True(discussion.Comments[1].HiddenParent);
        Assert.Equal(0, discussion.Comments[1].ParentId);
    }

    [Fact]
    public async Task EmptyDiscussionAvoidsAnUnnecessaryPageRequest()
    {
        var handler = new Handler(_ => Json("""{"statuscode":200,"comments":[]}"""));
        using var db = new ModDb(handler);
        var result = await db.Comments("@45", TestContext.Current.CancellationToken);
        Assert.Empty(result.Comments);
        Assert.False(result.Incomplete);
        Assert.Single(handler.Requests);
    }

    private static HttpResponseMessage Cards(IEnumerable<int> assets, int more = 0)
    {
        var html = string.Concat(assets.Select(id =>
            $"<div class=\"mod published{(id % 2 == 0 ? " legacy" : "")}\"><a href=\"/show/mod/{id}\"></a><h4>Probe {id}</h4></div>"));
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) };
        if (more > 0) response.Headers.Add("X-Fetch-Cursor", $"&cursor[]=2026-01-01&cursor[]={more}&cursor[]=0");
        return response;
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Redirect(string target)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(target);
        return response;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }
}
