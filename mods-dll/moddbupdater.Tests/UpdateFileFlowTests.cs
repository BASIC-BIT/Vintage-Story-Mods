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
    [InlineData("download", "1.0.0", "server")]
    [InlineData("download", "1.0.0", "client")]
    [InlineData("plan", "1.0.0", "server")]
    [InlineData("plan", "1.0.0", "client")]
    [InlineData("plan", "3.0.0", "server")]
    [InlineData("plan", "3.0.0", "client")]
    [InlineData("install", null, "server")]
    [InlineData("install", null, "client")]
    [InlineData("plan", null, "server")]
    [InlineData("plan", null, "client")]
    [InlineData("plan", "1.0.0", "universal")]
    [InlineData("install", null, "universal")]
    public async Task OneSelectionWorksThroughDownloadRestartKeepAndRollback(string action, string? version, string side)
    {
        var before = InstalledMods(version, side);
        var unselected = before.Find("other")!;
        var previous = before.Find("probe");
        var otherHash = Archive.Hash(unselected.Path);
        using var server = new UpdaterService(new Catalog(side: side));
        var result = await Run(server, before, new UpdateRequest
        {
            Action = action,
            ModId = "probe",
            ReleaseId = 12,
            Targets = [new ChangeTarget { ModId = "probe", Version = "2.0.0", ReleaseId = 12,
                Kind = version switch { "3.0.0" => "downgrade", null => "install", _ => "update" } }]
        });
        Assert.Equal("Verified", result.TrialState);
        Assert.Contains("arm", result.Actions!);
        Assert.Equal(before.Mods.Length, Directory.GetFiles(Root).Length);
        var id = result.TrialId;
        var work = Path.Combine(before.StatePath, (action == "plan" ? "set-" : "") + id.ToString("N"));
        if (before.Local)
        {
            Assert.False(Directory.Exists(State));
            Assert.DoesNotContain("server", result.RecoveryInstructions, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Exit Vintage Story", result.RecoveryInstructions);
        }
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
        var loaded = new Installed("probe", "Probe", "2.0.0", side, candidate, [], true);
        var after = before with
        {
            Mods = version == "1.0.0"
            ? [previous! with { Ready = false }, loaded, unselected] : [loaded, unselected]
        };
        using var next = new UpdaterService(new Catalog());
        if (before.Local)
        {
            var snapshot = after with { Mods = [loaded, unselected] };
            after = ClientInventory.IncludeInactive(snapshot, CancellationToken.None);
            Assert.Equal(loaded, Assert.Single(after.Mods, mod => mod.Id == loaded.Id));
            if (version == "1.0.0")
            {
                var unexpected = Path.Combine(Root, "duplicate.zip");
                File.Copy(previous!.Path, unexpected);
                var duplicate = ClientInventory.IncludeInactive(snapshot, CancellationToken.None);
                Assert.Equal(2, duplicate.Mods.Count(mod => mod.Id == loaded.Id));
                var rows = await Run(next, duplicate, new UpdateRequest { Action = "installed" });
                Assert.All(rows.InstalledMods!.Where(mod => mod.Id == loaded.Id), mod => Assert.Equal("Blocked", mod.Status));
                File.Delete(unexpected);
                var original = File.ReadAllBytes(previous.Path);
                using (var zip = ZipFile.Open(previous.Path, ZipArchiveMode.Update)) zip.CreateEntry("changed.txt");
                var changed = ClientInventory.IncludeInactive(snapshot, CancellationToken.None);
                Assert.Equal(2, changed.Mods.Count(mod => mod.Id == loaded.Id));
                File.WriteAllBytes(previous.Path, original);
            }
        }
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

    [Theory]
    [InlineData("server")]
    [InlineData("client")]
    public async Task TwoDownloadsWithholdKeepUntilTheWholeSelectionIsRunning(string side)
    {
        var before = InstalledMods("1.0.0", side);
        using var server = new UpdaterService(new Catalog(side: side));
        var verified = await Run(server, before, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "probe", ReleaseId = 12 }, new() { ModId = "other", ReleaseId = 12 }]
        });
        var id = verified.TrialId;
        var journal = new ModSetJournal(before.StatePath, [Root]);
        var selected = journal.Read()!;
        Assert.Equal("Verified", verified.TrialState);
        var denied = await server.Execute(before, new UpdateRequest { Action = "arm" }, id, () => Task.FromResult(false));
        Assert.Contains(before.Local ? "world closed" : "permission", denied.Text);
        journal.RequireReady(selected);
        Assert.Equal("Armed", (await Run(server, before, "arm", id)).TrialState);

        using var next = new UpdaterService(new Catalog());
        var loaded = selected.Members.Select(item =>
            new Installed(item.ModId, item.ModId, item.CandidateVersion!, side, item.CandidatePath!, [], true)).ToArray();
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
            Action = "plan",
            Targets = [new() { ModId = "probe", ReleaseId = 12 }, new() { ModId = "other", ReleaseId = 12 }]
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => Run(server, before, request));
        Assert.Empty(Directory.GetFileSystemEntries(State));
        Assert.All(before.Mods, mod => Assert.Equal("1.0.0", Archive.Verify(mod.Path).Version));
    }

    [Theory]
    [InlineData("server", "client")]
    [InlineData("client", "server")]
    public async Task OppositeSideBlocksNewInstallsUpdatesAndDowngradesEvenWhenListingIsMisleading(string side, string other)
    {
        var inventory = InstalledMods(null, side);
        using var service = new UpdaterService(new Catalog(side: other));
        foreach (var version in new[] { null, "1.0.0", "3.0.0" })
        {
            var current = version is null ? inventory : inventory with
            {
                Mods = [new Installed("probe", "Probe", version, side, Path.Combine(Root, "probe.zip"), [], true)]
            };
            var versions = await Run(service, current, new UpdateRequest { Action = "versions", ModId = "probe" });
            Assert.Equal(other == "server" ? "Server only" : "Client only", Assert.Single(versions.Releases!).Status);
        }
        using var inaccurate = new UpdaterService(new Catalog(side: other, listing: "both"));
        var result = await Run(inaccurate, inventory, new UpdateRequest { Action = "install", ModId = "probe", ReleaseId = 12 });
        Assert.True(result.Presentation?.ConflictCount > 0);
        Assert.Empty(Directory.GetFileSystemEntries(inventory.StatePath));
        Assert.Equal("other.zip", Path.GetFileName(Assert.Single(Directory.GetFiles(Root))));
    }

    [Fact]
    public async Task MyModsIgnoresServerDownloadsKeepsInactiveZipsAndProtectsAnotherRoot()
    {
        var active = InstalledMods("1.0.0", "client");
        var hidden = active.Find("probe")!;
        var live = active.Find("other")!;
        var cache = Directory.CreateDirectory(Path.Combine(folder, "Cache", "servermods", "fixture")).FullName;
        var downloaded = new Installed("remote", "Remote", "2.0.0", "universal", Path.Combine(cache, "remote.zip"), [], true);
        File.WriteAllBytes(downloaded.Path, Package(downloaded.Id, downloaded.Version, downloaded.Side));
        var originalHash = Archive.Hash(downloaded.Path);
        var local = ClientInventory.FromLoader([live, downloaded], [Root, cache], ["probe@1.0.0"], [], folder, active.Game, 0);
        var profile = ClientInventory.IncludeInactive(local, CancellationToken.None);
        Assert.Equal([Root], profile.Roots);
        Assert.Equal([downloaded.Id], profile.OtherSources);
        Assert.False(profile.Find(hidden.Id)!.Ready);
        Assert.Null(profile.Find(downloaded.Id));
        Assert.NotEqual(State, profile.StatePath);

        using var service = new UpdaterService(new Catalog(side: "client"));
        var installed = await Run(service, profile, new UpdateRequest { Action = "installed" });
        Assert.Equal("Blocked", installed.InstalledMods!.Single(m => m.Id == hidden.Id).Status);
        Assert.DoesNotContain(installed.InstalledMods!, m => m.Id == downloaded.Id);
        var request = new UpdateRequest { Action = "install", ModId = downloaded.Id, ReleaseId = 12 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(service, profile, request));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(service, profile with { Roots = [cache] }, request));
        Assert.Throws<InvalidOperationException>(() => ClientInventory.FromLoader([], [cache], [], [], folder, active.Game, 0));
        Assert.Equal(originalHash, Archive.Hash(downloaded.Path));
        Assert.True(File.Exists(hidden.Path));
        Assert.False(Directory.Exists(State));
    }

    [Fact]
    public async Task ClientUpdateCanLeaveADisabledZipAndServerStateAlone()
    {
        var inventory = InstalledMods("1.0.0", "client");
        var disabled = inventory.Find("other")!;
        var hash = Archive.Hash(disabled.Path);
        var profile = ClientInventory.IncludeInactive(inventory with
        {
            Mods = [inventory.Find("probe")!],
            Disabled = ["other@1.0.0"]
        }, CancellationToken.None);
        var serverRecord = Path.Combine(Directory.CreateDirectory(State).FullName, "pending.json");
        File.WriteAllText(serverRecord, "Separate server record");
        using var service = new UpdaterService(new Catalog(side: "client"));
        var verified = await Run(service, profile, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "probe", ReleaseId = 12 }]
        });
        Assert.Equal("Verified", verified.TrialState);
        Assert.Equal("Armed", (await Run(service, profile, "arm", verified.TrialId)).TrialState);
        Assert.Equal(hash, Archive.Hash(disabled.Path));
        Assert.Equal("Separate server record", File.ReadAllText(serverRecord));
    }

    [Fact]
    public async Task ServerBatchLeavesAConfigDisabledZipAloneButStillRejectsAnUnknownOne()
    {
        // The server loader lists only enabled mods, so a disabled ZIP is absent from its inventory.
        var inventory = InstalledMods("1.0.0");
        var disabled = inventory.Find("other")!;
        var hash = Archive.Hash(disabled.Path);
        var running = inventory with { Mods = [inventory.Find("probe")!] };
        var plan = new UpdateRequest { Action = "plan", Targets = [new() { ModId = "probe", ReleaseId = 12 }] };
        using var service = new UpdaterService(new Catalog());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(service, running, plan));

        var server = running with { Disabled = ["other@1.0.0"] };
        var verified = await Run(service, server, plan);
        Assert.Equal("Verified", verified.TrialState);
        Assert.Equal("Armed", (await Run(service, server, "arm", verified.TrialId)).TrialState);
        Assert.Equal(hash, Archive.Hash(disabled.Path));
    }

    [Theory]
    [InlineData("server")]
    [InlineData("client")]
    public async Task ARemovalDownloadsNothingAndWorksThroughVerifyArmAndKeep(string side)
    {
        var before = InstalledMods("1.0.0", side);
        var removed = before.Find("probe")!;
        var other = before.Find("other")!;
        var hash = Archive.Hash(removed.Path);
        var otherHash = Archive.Hash(other.Path);
        using var server = new UpdaterService(new Offline());
        var verified = await Run(server, before, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "probe", Kind = "remove", Version = "1.0.0" }]
        });
        Assert.Equal("Verified", verified.TrialState);
        Assert.Contains("probe · 1.0.0 → Removed", verified.Text);
        Assert.Contains("Removed mod. Restore if missing", verified.RecoveryInstructions);
        Assert.Contains(removed.Path, verified.RecoveryInstructions);
        Assert.Equal(hash, Archive.Hash(removed.Path));
        var journal = new ModSetJournal(before.StatePath, [Root]);
        var member = Assert.Single(journal.Read()!.Members);
        Assert.Equal((removed.Path, hash, "1.0.0"), (member.OriginalPath, member.OriginalHash, member.OriginalVersion));
        Assert.True(member.Removal);
        Assert.Empty(Directory.GetFiles(journal.TrialDirectory(verified.TrialId)));

        var id = verified.TrialId;
        Assert.Equal("Verified", (await Run(server, before, "recheck", id)).TrialState);
        Assert.Equal("Armed", (await Run(server, before, "arm", id)).TrialState);
        Assert.False(File.Exists(removed.Path));
        Assert.Equal(hash, Archive.Hash(journal.Archived(id, "probe")));

        var after = before with { Mods = [other] };
        using var next = new UpdaterService(new Offline());
        Assert.Contains("accept", (await Run(next, after, "observe", id)).Actions!);
        Assert.Equal("Accepted", (await Run(next, after, "accept", id)).TrialState);
        Assert.False(File.Exists(removed.Path));
        Assert.Equal(hash, Archive.Hash(journal.Archived(id, "probe")));
        Assert.Equal(otherHash, Archive.Hash(other.Path));
    }

    [Fact]
    public async Task AnUpdateAndARemovalRollBackTogetherAfterRestart()
    {
        var before = InstalledMods("1.0.0");
        var previous = before.Find("probe")!;
        var removed = before.Find("other")!;
        var hash = Archive.Hash(removed.Path);
        using var server = new UpdaterService(new Catalog());
        var verified = await Run(server, before, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "probe", ReleaseId = 12 }, new() { ModId = "other", Kind = "remove" }]
        });
        Assert.Equal("Verified", verified.TrialState);
        var id = verified.TrialId;
        Assert.Equal("Armed", (await Run(server, before, "arm", id)).TrialState);
        var candidate = Assert.Single(Directory.GetFiles(Root, "moddb-*.zip"));
        Assert.True(File.Exists(previous.Path));
        Assert.False(File.Exists(removed.Path));

        var loaded = new Installed("probe", "Probe", "2.0.0", "server", candidate, [], true);
        using var next = new UpdaterService(new Catalog());
        var after = before with { Mods = [previous with { Ready = false }, loaded] };
        var rollback = await Run(next, after, "rollback", id);
        Assert.Equal("RollbackAwaitingRestart", rollback.TrialState);
        Assert.Contains("other · Removed → 1.0.0", rollback.Text);
        Assert.False(File.Exists(candidate));
        Assert.Equal(hash, Archive.Hash(removed.Path));
        Assert.Equal("1.0.0", Archive.Verify(previous.Path).Version);
        using var restored = new UpdaterService(new Catalog());
        Assert.Equal("Restored", (await Run(restored, before, "observe", id)).TrialState);
    }

    [Theory]
    [InlineData("pinned")]
    [InlineData(UpdaterService.ModId)]
    [InlineData("game")]
    public async Task ProtectedModsCannotBeRemoved(string id)
    {
        var before = InstalledMods("1.0.0") with { Pins = ["pinned"] };
        using var service = new UpdaterService(new Offline());
        var request = new UpdateRequest { Action = "plan", Targets = [new() { ModId = id, Kind = "remove" }] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(service, before, request));
        Assert.Null(new ModSetJournal(before.StatePath, [Root]).Read());
    }

    [Fact]
    public async Task MyModsCanRemoveAnInactiveDisabledZipButStillRefusesToUpdateIt()
    {
        var inventory = InstalledMods("1.0.0", "client");
        var disabled = inventory.Find("other")!;
        var hash = Archive.Hash(disabled.Path);
        var profile = ClientInventory.IncludeInactive(inventory with
        {
            Mods = [inventory.Find("probe")!],
            Disabled = ["other@1.0.0"]
        }, CancellationToken.None);
        using var service = new UpdaterService(new Catalog(side: "client"));
        var update = new UpdateRequest { Action = "plan", Targets = [new() { ModId = "other", ReleaseId = 12 }] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(service, profile, update));

        var verified = await Run(service, profile, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "other", Kind = "remove", Version = "1.0.0" }]
        });
        Assert.Equal("Verified", verified.TrialState);
        Assert.Equal("Armed", (await Run(service, profile, "arm", verified.TrialId)).TrialState);
        Assert.False(File.Exists(disabled.Path));
        var journal = new ModSetJournal(profile.StatePath, [Root]);
        Assert.Equal(hash, Archive.Hash(journal.Archived(verified.TrialId, "other")));
        Assert.Equal("Cancelled", (await Run(service, profile, "cancel", verified.TrialId)).TrialState);
        Assert.Equal(hash, Archive.Hash(disabled.Path));
    }

    [Fact]
    public async Task AStaleRemovalIsRefusedBeforeAnyRecordIsWritten()
    {
        var before = InstalledMods("1.0.0");
        using var service = new UpdaterService(new Offline());
        var stale = await Run(service, before, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "probe", Kind = "remove", Version = "0.9.0" }]
        });
        Assert.Contains("changed since review", stale.Text);
        Assert.Null(new ModSetJournal(before.StatePath, [Root]).Read());
        Assert.True(File.Exists(before.Find("probe")!.Path));
    }

    private static Task<UpdaterResult> Run(UpdaterService service, Inventory inventory, string action, Guid id) =>
        Run(service, inventory, new UpdateRequest { Action = action }, id);

    private static Task<UpdaterResult> Run(UpdaterService service, Inventory inventory, UpdateRequest request, Guid id = default) =>
        service.Execute(inventory, request, id, () => Task.FromResult(true));

    private Inventory InstalledMods(string? version, string side = "server")
    {
        Directory.CreateDirectory(Root);
        var existing = new List<Installed>();
        foreach (var (name, current) in new[] { ("probe", version), ("other", "1.0.0") })
        {
            if (current is null) continue;
            var path = Path.Combine(Root, name + ".zip");
            File.WriteAllBytes(path, Package(name, current, side));
            existing.Add(new Installed(name, name, current, side, path, [], true));
        }
        return new Inventory(existing.ToArray(), [Root], [], [], folder, "1.22.7", true, 0,
            side == "server" ? ModTarget.Server : ModTarget.Client);
    }

    private static byte[] Package(string id, string version, string side = "server")
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var content = zip.CreateEntry("modinfo.json").Open())
            JsonSerializer.Serialize(content, new { modid = id, version, side });
        return bytes.ToArray();
    }

    private sealed class Catalog(string? badDownload = null, string side = "server", string? listing = null) : HttpMessageHandler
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
                    mod = new
                    {
                        side = listing ?? side,
                        releases = new[] { new { modidstr = id, modversion = "2.0.0", releaseid = 12,
                        fileid = 120, filename = id + ".zip", tags = new[] { "1.22.7" } } }
                    }
                })),
                "/api/v2/mods/install-information" => new StringContent(JsonSerializer.Serialize(new
                {
                    data = new Dictionary<string, object> { [id] = new { fileName = id + ".zip", fileUrl = url } }
                })),
                _ when uri.AbsolutePath == url => new ByteArrayContent(id == badDownload ? [0, 1] : Package(id, "2.0.0", side)),
                _ => throw new InvalidOperationException("Unexpected URL " + uri)
            };
            return Task.FromResult(new HttpResponseMessage { Content = content });
        }
    }

    // A removal must not reach ModDB at all.
    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            throw new InvalidOperationException("Unexpected request " + request.RequestUri);
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
