using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ModDbUpdater.Tests;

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
            if (request.RequestUri!.AbsolutePath == "/api/gameversions")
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

        var result = await client.Search("probe & more", "1.22.7", [42, 42], CatalogSort.Follows, 1, cancel);

        Assert.Equal(1, result.Page);
        Assert.Equal(14, result.Total);
        Assert.Equal(["probe13", "probe14"], result.Mods.Select(mod => mod.Id));
        Assert.Equal("https://mods.vintagestory.at/show/mod/113", result.Mods[0].PublicUrl);
        Assert.Equal("Literal <name>", result.Mods[0].Summary);
        Assert.False(result.HasMore);
        Assert.False(result.Truncated);
        Assert.Equal("?limit=241&orderby=follows&orderdirection=desc&text=probe%20%26%20more&gameversion=-281569466515455&tagids%5B%5D=42",
            handler.Requests[^1].Query);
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
        using var handler = new Handler(_ => Json(JsonSerializer.Serialize(new { statuscode = "200", mods = rows })));
        using var client = new ModDb(handler);
        var cancel = TestContext.Current.CancellationToken;
        var first = await client.Search("  SAMPLE  ", null, [], CatalogSort.RecentlyUpdated, 0, cancel);
        var second = await client.Search("sample", null, [], CatalogSort.RecentlyUpdated, 1, cancel);
        var downloads = await client.Search("sample", null, [], CatalogSort.Downloads, 0, cancel);

        Assert.Equal(["sample", "related13", "related1"], first.Mods.Take(3).Select(mod => mod.Id));
        Assert.Equal(["related11", "related12"], second.Mods.Select(mod => mod.Id));
        Assert.Equal(14, first.Mods.Concat(second.Mods).Select(mod => mod.Id).Distinct().Count());
        Assert.Equal("related1", downloads.Mods[0].Id);
    }

    [Fact]
    public async Task SearchReportsTruncationAndAllVersionsOmitsGameLookup()
    {
        var rows = Enumerable.Range(1, 241).Select(i => new
        {
            modid = i,
            assetid = i,
            name = $"Probe {i}",
            modidstrs = new[] { $"probe{i}" }
        });
        using var handler = new Handler(_ => Json(JsonSerializer.Serialize(new { statuscode = "200", mods = rows })));
        using var client = new ModDb(handler);

        var result = await client.Search(null, null, [], CatalogSort.Newest, 19,
            TestContext.Current.CancellationToken);

        Assert.Equal(240, result.Total);
        Assert.Equal("probe240", result.Mods[^1].Id);
        Assert.False(result.HasMore);
        Assert.True(result.Truncated);
        Assert.Equal("?limit=241&orderby=asset.created&orderdirection=desc", Assert.Single(handler.Requests).Query);
    }

    [Fact]
    public async Task UnknownGameVersionDoesNotFallBackToAllVersions()
    {
        using var handler = new Handler(_ => Json("""{"statuscode":"200","gameversions":[]}"""));
        using var client = new ModDb(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Search(null, "1.22.7", [], CatalogSort.RecentlyUpdated, 0, TestContext.Current.CancellationToken));

        Assert.Equal("/api/gameversions", Assert.Single(handler.Requests).AbsolutePath);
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
        Assert.Equal(["https://moddbcdn.vintagestory.at/thumb.png"], detail.ImageUrls);
        Assert.Equal(["Utility"], detail.Tags);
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
