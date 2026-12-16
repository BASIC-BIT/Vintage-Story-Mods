using System.IO.Compression;
using System.Text.Json;
using Xunit;

namespace ModDbUpdater.Tests;

public sealed class UpdateFileFlowTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("updater-flow-").FullName;
    private string Root => Path.Combine(folder, "Mods");
    private string State => Path.Combine(folder, "ModConfig", UpdaterService.ModId);

    [Theory]
    [InlineData("download", "1.0.0")]
    [InlineData("plan", "1.0.0")]
    [InlineData("plan", "3.0.0")]
    [InlineData("install", null)]
    [InlineData("plan", null)]
    public async Task OneSelectionWorksThroughDownloadRestartKeepAndRollback(string action, string? version)
    {
        var before = InstalledMods(version);
        var unselected = before.Find("other")!;
        var previous = before.Find("probe");
        var otherHash = Archive.Hash(unselected.Path);
        using var server = new UpdaterService(new Catalog());
        var result = await Run(server, before, new UpdateRequest
        {
            Action = action, ModId = "probe", ReleaseId = 12,
            Targets = [new ChangeTarget { ModId = "probe", Version = "2.0.0", ReleaseId = 12,
                Kind = version switch { "3.0.0" => "downgrade", null => "install", _ => "update" } }]
        });
        Assert.Equal("Verified", result.TrialState);
        Assert.Contains("arm", result.Actions!);
        Assert.Equal(before.Mods.Length, Directory.GetFiles(Root).Length);
        var id = result.TrialId;
        var work = Path.Combine(State, (action == "plan" ? "set-" : "") + id.ToString("N"));
        Assert.Empty(Directory.GetDirectories(work));
        var staged = Assert.Single(Directory.GetFiles(work, "*.zip"));
        Assert.Equal("2.0.0", Archive.Verify(staged).Version);
        Assert.Equal("Verified", (await Run(server, before, "recheck", id)).TrialState);
        var armed = await Run(server, before, "arm", id);
        Assert.Equal("Armed", armed.TrialState);
        Assert.DoesNotContain("accept", armed.Actions!);
        Assert.False(File.Exists(staged));
        var candidate = Assert.Single(Directory.GetFiles(Root, "moddb-*.zip"));
        Assert.Contains(candidate, armed.RecoveryInstructions);
        if (previous is not null)
        {
            Assert.Contains(previous.Path, armed.RecoveryInstructions);
            Assert.Equal(version == "1.0.0", File.Exists(previous.Path));
        }
        Assert.DoesNotContain(unselected.Path, armed.RecoveryInstructions);
        var loaded = new Installed("probe", "Probe", "2.0.0", "server", candidate, [], true);
        var after = before with { Mods = version == "1.0.0"
            ? [previous! with { Ready = false }, loaded, unselected] : [loaded, unselected] };
        using var next = new UpdaterService(new Catalog());
        var status = await Run(next, after, "observe", id);
        Assert.Contains("accept", status.Actions!);
        Assert.Equal("Accepted", (await Run(next, after, "accept", id)).TrialState);
        if (previous is not null) Assert.False(File.Exists(previous.Path));
        var extra = Path.Combine(Root, "later.zip");
        File.WriteAllBytes(extra, Package("later", "1.2.3"));
        var rollback = await Run(next, after, "rollback", id);
        Assert.Equal("RollbackAwaitingRestart", rollback.TrialState);
        Assert.Contains("Restart to finish rollback", rollback.Text);
        Assert.False(File.Exists(candidate));
        Assert.True(File.Exists(staged));
        Assert.Equal(otherHash, Archive.Hash(unselected.Path));
        Assert.Equal("later", Archive.Verify(extra).Id);
        using var restored = new UpdaterService(new Catalog());
        Assert.Equal("Restored", (await Run(restored, before, "observe", id)).TrialState);
        if (previous is not null) Assert.Equal(version, Archive.Verify(previous.Path).Version);
    }

    [Fact]
    public async Task TwoDownloadsWithholdKeepUntilTheWholeSelectionIsRunning()
    {
        var before = InstalledMods("1.0.0");
        using var server = new UpdaterService(new Catalog());
        var verified = await Run(server, before, new UpdateRequest
        {
            Action = "plan", Targets = [new() { ModId = "probe", ReleaseId = 12 }, new() { ModId = "other", ReleaseId = 12 }]
        });
        var id = verified.TrialId;
        var journal = new ModSetJournal(State, [Root]);
        var selected = journal.Read()!;
        Assert.Equal("Verified", verified.TrialState);
        var denied = await server.Execute(before, new UpdateRequest { Action = "arm" }, id, () => Task.FromResult(false));
        Assert.Contains("permission", denied.Text);
        journal.RequireReady(selected);
        Assert.Equal("Armed", (await Run(server, before, "arm", id)).TrialState);

        using var next = new UpdaterService(new Catalog());
        var loaded = selected.Members.Select(item =>
            new Installed(item.ModId, item.ModId, item.CandidateVersion, "server", item.CandidatePath, [], true)).ToArray();
        var partial = before with { Mods = [loaded[0], before.Find("other")!] };
        Assert.DoesNotContain("accept", (await Run(next, partial, "observe", id)).Actions!);
        await Run(next, partial, "accept", id);
        Assert.Equal(TrialPhase.Armed, journal.Read()!.Phase);
        var after = before with { Mods = loaded };
        Assert.Equal("Accepted", (await Run(next, after, "accept", id)).TrialState);
        Assert.Equal("RollbackAwaitingRestart", (await Run(next, after, "rollback", id)).TrialState);
        Assert.True(journal.OriginalRestored(selected));
    }

    [Fact]
    public async Task BadSecondZipLeavesNoPendingRecordOrPartialDownloads()
    {
        var before = InstalledMods("1.0.0");
        using var server = new UpdaterService(new Catalog(badDownload: "other"));
        var request = new UpdateRequest
        {
            Action = "plan", Targets = [new() { ModId = "probe", ReleaseId = 12 }, new() { ModId = "other", ReleaseId = 12 }]
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => Run(server, before, request));
        Assert.Empty(Directory.GetFileSystemEntries(State));
        Assert.All(before.Mods, mod => Assert.Equal("1.0.0", Archive.Verify(mod.Path).Version));
    }

    private static Task<UpdaterResult> Run(UpdaterService service, Inventory inventory, string action, Guid id) =>
        Run(service, inventory, new UpdateRequest { Action = action }, id);

    private static Task<UpdaterResult> Run(UpdaterService service, Inventory inventory, UpdateRequest request, Guid id = default) =>
        service.Execute(inventory, request, id, () => Task.FromResult(true));

    private Inventory InstalledMods(string? version)
    {
        Directory.CreateDirectory(Root);
        var existing = new List<Installed>();
        foreach (var (name, current) in new[] { ("probe", version), ("other", "1.0.0") })
        {
            if (current is null) continue;
            var path = Path.Combine(Root, name + ".zip");
            File.WriteAllBytes(path, Package(name, current));
            existing.Add(new Installed(name, name, current, "server", path, [], true));
        }
        return new Inventory(existing.ToArray(), [Root], [], [], folder, "1.22.7", true, 0);
    }

    private static byte[] Package(string id, string version)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var content = zip.CreateEntry("modinfo.json").Open())
            JsonSerializer.Serialize(content, new { modid = id, version, side = "server" });
        return bytes.ToArray();
    }

    private sealed class Catalog(string? badDownload = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var uri = request.RequestUri!;
            var id = uri.PathAndQuery.Contains("probe", StringComparison.Ordinal) ? "probe" : "other";
            var url = $"/download/120/{id}.zip";
            HttpContent content = uri.AbsolutePath switch
            {
                "/api/mod/probe" or "/api/mod/other" => new StringContent(JsonSerializer.Serialize(new
                {
                    mod = new { releases = new[] { new { modidstr = id, modversion = "2.0.0", releaseid = 12,
                        fileid = 120, filename = id + ".zip", tags = new[] { "1.22.7" } } } }
                })),
                "/api/v2/mods/install-information" => new StringContent(JsonSerializer.Serialize(new
                {
                    data = new Dictionary<string, object> { [id] = new { fileName = id + ".zip", fileUrl = url } }
                })),
                _ when uri.AbsolutePath == url => new ByteArrayContent(id == badDownload ? [0, 1] : Package(id, "2.0.0")),
                _ => throw new InvalidOperationException("Unexpected URL " + uri)
            };
            return Task.FromResult(new HttpResponseMessage { Content = content });
        }
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
