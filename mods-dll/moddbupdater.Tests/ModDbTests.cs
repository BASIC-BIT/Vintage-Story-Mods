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
            {"mod":{"releases":[null,{"modidstr":"probe","modversion":"3.0.0","releaseid":101,"fileid":201,"tags":null},
            {"modidstr":"probe","modversion":"4.0.0","releaseid":"bad","fileid":202,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"3.0.0-rc.1","releaseid":102,"fileid":203,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"2.0.0","releaseid":100,"fileid":200,"tags":["1.22.7",null],"changelog":7}]}}
            """;
        using var client = new ModDb(new Handler(_ => Json(json)));
        var releases = await client.Releases("probe", "1.0.0", "1.22.7", TestContext.Current.CancellationToken);
        Assert.Equal(100, Assert.Single(releases.Exact).Id);
    }

    [Fact]
    public async Task ReleaseNotesKeepParagraphsAndDisplayEscapedMarkupLiterally()
    {
        const string json = """
            {"mod":{"releases":[{"modidstr":"probe","modversion":"2.0.0","releaseid":100,"fileid":200,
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
            {"modidstr":"probe","modversion":"3.0.0","releaseid":3,"fileid":103,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"4.0.0","releaseid":4,"fileid":104,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"5.0.0-rc.1","releaseid":5,"fileid":105,"tags":["1.22.7"]},
            {"modidstr":"probe","modversion":"6.0.0","releaseid":6,"fileid":106,"tags":["1.22.6"]},
            {"modidstr":"probe","modversion":"7.0.0","releaseid":7,"fileid":107,"tags":["1.22.7"],"retractionReason":"Withdrawn"},
            {"modidstr":"probe","modversion":"8.0.0","releaseid":8,"fileid":108},
            {"modidstr":"anothermod","modversion":"9.0.0","releaseid":9,"fileid":109,"tags":["1.22.7"]}
            ]}}
            """;
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath == "/api/mod/probe" ? Json(json)
            : Json("""{"data":{"probe":{"fileName":"probe-3.0.0.zip","fileUrl":"/download/103/probe.zip"}}}"""));
        using var client = new ModDb(handler);
        var cancellation = TestContext.Current.CancellationToken;
        var releases = await client.Releases("probe", "2.0.0", "1.22.7", cancellation);

        Assert.Equal([4, 3], releases.Exact.Select(release => release.Id));
        Assert.Equal([8, 7, 6, 5, 4, 3, 2, 1], releases.Catalog.Select(item => item.Release.Id));
        Assert.Equal(["Game version unlisted", "Retracted", "Different game version", "Prerelease", null, null, "Installed", "Older than installed"],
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
    public async Task DownloadStopsAtRedirectLimit()
    {
        using var handler = new Handler(_ => Redirect("https://moddbcdn.vintagestory.at/candidate.zip"));
        using var client = new ModDb(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Download(new Uri("https://mods.vintagestory.at/download/200/probe.zip"),
                "unused-test-path", TestContext.Current.CancellationToken));
        Assert.Equal(4, handler.Requests.Count);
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
