using System.IO.Compression;
using System.Text.Json;
using Xunit;

namespace BasicModManager.Tests;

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
        // The server loader lists only enabled mods. Its disk scan adds the disabled ZIP, never an unknown one.
        var inventory = InstalledMods("1.0.0");
        var disabled = inventory.Find("other")!;
        var hash = Archive.Hash(disabled.Path);
        var running = inventory with { Mods = [inventory.Find("probe")!] };
        var plan = new UpdateRequest { Action = "plan", Targets = [new() { ModId = "probe", ReleaseId = 12 }] };
        using var service = new UpdaterService(new Catalog());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Run(service, ClientInventory.IncludeInactive(running, CancellationToken.None), plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(service, running with { Disabled = ["other@1.0.0"] }, plan));

        var server = ClientInventory.IncludeInactive(running with { Disabled = ["other@1.0.0"] }, CancellationToken.None);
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

    [Theory]
    [InlineData("2.0.0-pre.3", "server")]
    [InlineData("2.0.0-pre.3", "client")]
    [InlineData("nightly-7", "server")]
    public async Task APrereleaseOrNonSemverModCanBeRemovedKeptAndRolledBack(string version, string side)
    {
        var before = InstalledMods(version, side);
        var removed = before.Find("probe")!;
        var hash = Archive.Hash(removed.Path);
        using var server = new UpdaterService(new Offline());
        var row = (await Run(server, before, new UpdateRequest { Action = "installed" })).InstalledMods!.Single(mod => mod.Id == "probe");
        Assert.True(row.CanRemove);
        var verified = await Run(server, before, new UpdateRequest
        {
            Action = "plan",
            Targets = [OperatorView.Removal(row)]
        });
        Assert.Equal("Verified", verified.TrialState);
        Assert.Contains($"probe · {version} → Removed", verified.Text);
        var id = verified.TrialId;
        Assert.Equal("Verified", (await Run(server, before, "recheck", id)).TrialState);
        Assert.Equal("Armed", (await Run(server, before, "arm", id)).TrialState);
        Assert.False(File.Exists(removed.Path));

        var after = before with { Mods = [before.Find("other")!] };
        using var next = new UpdaterService(new Offline());
        Assert.Equal("Accepted", (await Run(next, after, "accept", id)).TrialState);
        var rollback = await Run(next, after, "rollback", id);
        Assert.Equal("RollbackAwaitingRestart", rollback.TrialState);
        Assert.Contains($"probe · Removed → {version}", rollback.Text);
        Assert.Equal(hash, Archive.Hash(removed.Path));
        using var restored = new UpdaterService(new Offline());
        Assert.Equal("Restored", (await Run(restored, before, "observe", id)).TrialState);
    }

    [Theory]
    [InlineData("plan")]
    [InlineData("download")]
    public async Task RollingBackAnUpdateDisabledAsItsNewVersionWarnsThatTheOldOneWillLoad(string action)
    {
        var before = InstalledMods("1.0.0");
        using var server = new UpdaterService(new Catalog());
        var id = (await Run(server, before, new UpdateRequest
        {
            Action = action,
            ModId = "probe",
            ReleaseId = 12,
            Targets = [new() { ModId = "probe", ReleaseId = 12 }]
        })).TrialId;
        Assert.Equal("Armed", (await Run(server, before, "arm", id)).TrialState);
        var candidate = Assert.Single(Directory.GetFiles(Root, "moddb-*.zip"));
        var loaded = new Installed("probe", "Probe", "2.0.0", "server", candidate, [], true);
        var after = before with { Mods = [before.Find("probe")! with { Ready = false }, loaded, before.Find("other")!] };
        using var next = new UpdaterService(new Catalog());
        Assert.Equal("Accepted", (await Run(next, after, "accept", id)).TrialState);
        var off = after with { Disabled = ["probe@2.0.0"] };
        var kept = await Run(next, off, "status", id);
        Assert.Contains("Rolling back restores 1.0.0, which will load.", kept.Presentation!.Summary);
        Assert.Contains("The restored 1.0.0 will load.", kept.Presentation.RollbackChanges);
        var rollback = await Run(next, off, "rollback", id);
        Assert.Contains("The restored 1.0.0 will load.", rollback.Text);
        Assert.DoesNotContain("will load", (await Run(next, after, "status", id)).Text);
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
            Targets = [new() { ModId = "probe", ReleaseId = 12 }, new() { ModId = "other", Kind = "remove", Version = "1.0.0" }]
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
        var request = new UpdateRequest { Action = "plan", Targets = [new() { ModId = id, Kind = "remove", Version = "1.0.0" }] };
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

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("")]
    public async Task AStaleRemovalIsRefusedBeforeAnyRecordIsWritten(string reviewed)
    {
        var before = InstalledMods("1.0.0");
        using var service = new UpdaterService(new Offline());
        // A removal without a version is never taken on trust.
        var stale = await Run(service, before, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "probe", Kind = "remove", Version = reviewed }]
        });
        Assert.Contains("changed since review", stale.Text);
        Assert.Null(new ModSetJournal(before.StatePath, [Root]).Read());
        Assert.True(File.Exists(before.Find("probe")!.Path));
    }

    [Theory]
    [InlineData("server", "next server restart", "Disabled on next restart")]
    [InlineData("client", "next world load", "Disabled on next world load")]
    public async Task DisableWritesTheVersionEntryAndEnableClearsEveryEntryForTheMod(string side, string timing, string state)
    {
        var before = InstalledMods("1.0.0", side);
        var hashes = before.Mods.Select(mod => Archive.Hash(mod.Path)).ToArray();
        var settings = new Settings(["probe@0.9.0", "probeextra@1.0.0"]);
        using var service = new UpdaterService(new Offline());
        var disabled = await Switch(service, before, settings, "disable", "probe", "1.0.0");
        Assert.Equal(["probe@0.9.0", "probeextra@1.0.0", "probe@1.0.0"], settings.Entries);
        Assert.Equal(1, settings.Saves);
        Assert.Contains(timing, disabled.Text);
        Assert.Equal(state, disabled.Presentation!.Heading);
        var row = disabled.InstalledMods!.Single(mod => mod.Id == "probe");
        Assert.Equal((state, false, true, true), (row.State, row.CanDisable, row.CanEnable, row.CanRemove));

        var off = before with { Disabled = settings.Entries.ToArray() };
        // The console's installed list uses the same label.
        Assert.Contains($"probe [probe] 1.0.0 · Blocked · {state}", (await Run(service, off, new UpdateRequest { Action = "installed" })).Text);
        var enabled = await Switch(service, off, settings, "enable", "probe");
        Assert.Equal(["probeextra@1.0.0"], settings.Entries);
        Assert.Equal(2, settings.Saves);
        Assert.Contains("No restart is needed", enabled.Text);
        Assert.Equal("Enabled", enabled.InstalledMods!.Single(mod => mod.Id == "probe").State);
        Assert.Equal(hashes, before.Mods.Select(mod => Archive.Hash(mod.Path)));
        Assert.False(Directory.Exists(State) && Directory.EnumerateFileSystemEntries(State).Any());
    }

    [Fact]
    public async Task RepeatingAChangeAnswersWithTheCurrentStateWithoutSaving()
    {
        var before = InstalledMods("1.0.0") with { Disabled = ["probe"] };
        var settings = new Settings(["probe"]);
        using var service = new UpdaterService(new Offline());
        var again = await Switch(service, before, settings, "disable", "probe", "1.0.0");
        Assert.Contains("already disabled", again.Text);
        var other = await Switch(service, before, settings, "enable", "other");
        Assert.Contains("isn’t disabled", other.Text);
        Assert.Equal("Enabled", other.Presentation!.Heading);
        Assert.Equal(0, settings.Saves);
        Assert.Equal(["probe"], settings.Entries);
    }

    [Fact]
    public async Task TheServerFailsClosedWhenTheGameHidesItsDisabledList()
    {
        var before = InstalledMods("1.0.0");
        using var service = new UpdaterService(new Offline());
        var result = await service.Execute(before, new UpdateRequest { Action = "disable", ModId = "probe", Version = "1.0.0" },
            default, () => Task.FromResult(true));
        Assert.Equal("This game version doesn’t let mods change the server’s disabled list. Edit DisabledMods in serverconfig.json with the server stopped.", result.Text);
        Assert.True(File.Exists(before.Find("probe")!.Path));
    }

    [Fact]
    public async Task AccessRevokedBeforeTheEditChangesNothing()
    {
        var before = InstalledMods("1.0.0");
        var settings = new Settings([]) { Allowed = false };
        using var service = new UpdaterService(new Offline());
        var result = await Switch(service, before, settings, "disable", "probe", "1.0.0");
        Assert.Equal(before.Denied, result.Text);
        Assert.Empty(settings.Entries);
        Assert.Equal(0, settings.Saves);
    }

    [Fact]
    public async Task AnEditTheGameThreadNeverStartedInTimeNeverAppliesLater()
    {
        var before = InstalledMods("1.0.0");
        var settings = new Settings([]);
        var queued = new List<Action>();
        DisabledListEditor busy = edit => DisabledList.OnGameThread(queued.Add,
            () => settings.Editor(edit).Result, TimeSpan.FromMilliseconds(10), DisabledList.EditBusy);
        using var service = new UpdaterService(new Offline());
        var result = await service.Execute(before, new UpdateRequest { Action = "disable", ModId = "probe", Version = "1.0.0" },
            default, () => Task.FromResult(true), busy);
        Assert.Equal("Can’t disable", result.Presentation!.Heading);
        Assert.Equal("The server was busy, so nothing was changed. Try again.", result.Text);
        Assert.Single(queued).Invoke();
        Assert.Empty(settings.Entries);
        Assert.Equal(0, settings.Saves);
    }

    [Fact]
    public async Task AnEditTheGameThreadAlreadyStartedIsAwaitedPastTheWait()
    {
        var before = InstalledMods("1.0.0");
        var settings = new Settings([]);
        using var gate = new ManualResetEventSlim();
        DisabledListEditor slow = edit => DisabledList.OnGameThread(task => Task.Run(task), () =>
        {
            gate.Wait();
            return settings.Editor(edit).Result;
        }, TimeSpan.FromMilliseconds(10), DisabledList.EditBusy);
        using var service = new UpdaterService(new Offline());
        var pending = service.Execute(before, new UpdateRequest { Action = "disable", ModId = "probe", Version = "1.0.0" },
            default, () => Task.FromResult(true), slow);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        gate.Set();
        Assert.Contains("disabled", (await pending).Text);
        Assert.Equal(["probe@1.0.0"], settings.Entries);
    }

    [Theory]
    [InlineData(UpdaterService.ModId)]
    [InlineData("game")]
    [InlineData("pinned")]
    [InlineData("remote")]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("selected")]
    [InlineData("single")]
    public async Task ProtectedAbsentAndPendingModsCannotBeSwitched(string reason)
    {
        var before = InstalledMods("1.0.0", "client") with { Pins = ["pinned"], OtherSources = ["remote"] };
        var id = reason switch { "stale" or "selected" or "single" => "probe", _ => reason };
        if (reason is UpdaterService.ModId or "game")
            before = before with { Mods = [.. before.Mods, new Installed(reason, reason, "1.0.0", "universal", Path.Combine(Root, reason + ".zip"), [], true)] };
        using var service = new UpdaterService(new Catalog(side: "client"));
        if (reason == "selected")
        {
            var plan = await Run(service, before, new UpdateRequest { Action = "plan", Targets = [new() { ModId = "probe", Kind = "remove", Version = "1.0.0" }] });
            Assert.Equal("Verified", plan.TrialState);
        }
        if (reason == "single")
            Assert.Equal("Verified", (await Run(service, before, new UpdateRequest { Action = "download", ModId = "probe", ReleaseId = 12 })).TrialState);
        var settings = new Settings([]);
        foreach (var action in reason == "stale" ? ["disable"] : new[] { "disable", "enable" })
        {
            var request = new UpdateRequest { Action = action, ModId = id, Version = action == "enable" ? "" : reason == "stale" ? "0.9.0" : "1.0.0" };
            var result = await Run(service, before, request, settings);
            Assert.True(result.Presentation?.Heading is "Can’t disable" or "Can’t enable", result.Text);
        }
        Assert.Empty(settings.Entries);
        Assert.Equal(0, settings.Saves);
    }

    [Theory]
    [InlineData("server", "Stop the server")]
    [InlineData("client", "Exit Vintage Story")]
    public async Task DuplicateCopiesPointAtAManualFixSinceRemoveRefusesThem(string side, string stop)
    {
        var before = InstalledMods("1.0.0", side);
        var copy = Path.Combine(Root, "probe-copy.zip");
        File.Copy(before.Find("probe")!.Path, copy);
        before = before with { Mods = [.. before.Mods, new Installed("probe", "probe", "1.0.0", side, copy, [], false, Loaded: false)] };
        var settings = new Settings([]);
        using var service = new UpdaterService(new Offline());
        var result = await Switch(service, before, settings, "disable", "probe", "1.0.0");
        Assert.Equal($"More than one installed mod uses the ID probe. {stop} and move the extra copy out of its mod folder by hand.",
            result.Text);
        var removal = new UpdateRequest { Action = "plan", Targets = [new() { ModId = "probe", Kind = "remove", Version = "1.0.0" }] };
        // The disk check refuses before the planner would.
        Assert.Contains("More than one ZIP provides probe",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Run(service, before, removal))).Message);
        Assert.Null(new ModSetJournal(before.StatePath, [Root]).Read());
    }

    [Fact]
    public async Task DisablingARequiredModNamesTheModsThatNeedIt()
    {
        var before = WithDependency(InstalledMods("1.0.0"), "other", "probe");
        var settings = new Settings([]);
        using var service = new UpdaterService(new Offline());
        var result = await Switch(service, before, settings, "disable", "probe", "1.0.0");
        Assert.Equal("Can’t disable", result.Presentation!.Heading);
        Assert.Contains("Required by other", result.Text);
        Assert.Empty(settings.Entries);

        // A dependant that is itself disabled stays off, so it no longer blocks.
        var off = before with { Disabled = ["other@1.0.0"] };
        Assert.Contains("disabled", (await Switch(service, off, settings, "disable", "probe", "1.0.0")).Text);
        Assert.Equal(["probe@1.0.0"], settings.Entries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnablingAModNamesItsMissingOrDisabledDependencies(bool present)
    {
        var before = WithDependency(InstalledMods("1.0.0", "client"), "other", "probe");
        if (!present) before = before with { Mods = [before.Find("other")!] };
        before = before with { Disabled = present ? ["other@1.0.0", "probe@1.0.0"] : ["other@1.0.0"] };
        var settings = new Settings(before.Disabled.ToList());
        using var service = new UpdaterService(new Offline());
        var result = await Switch(service, before, settings, "enable", "other");
        Assert.Equal("Can’t enable", result.Presentation!.Heading);
        Assert.Contains("other requires probe", result.Text);
        Assert.Contains(present ? "probe has a disabled ID or version" : "Select a compatible version of probe", result.Text);
        Assert.Equal(0, settings.Saves);
    }

    [Fact]
    public async Task EnablingAModWhoseDependencyIsArmedForRemovalIsRefused()
    {
        // The removed ZIP is already in backup but the running inventory still lists it as loaded.
        var before = WithDependency(InstalledMods("1.0.0"), "other", "probe") with { Disabled = ["other@1.0.0"] };
        File.WriteAllBytes(before.Find("other")!.Path, Package("other", "1.0.0", requires: "probe"));
        var settings = new Settings(before.Disabled.ToList());
        using var service = new UpdaterService(new Offline());
        var verified = await Run(service, before, new UpdateRequest { Action = "plan", Targets = [new() { ModId = "probe", Kind = "remove", Version = "1.0.0" }] });
        Assert.Equal("Armed", (await Run(service, before, "arm", verified.TrialId)).TrialState);
        var result = await Switch(service, before, settings, "enable", "other");
        Assert.Equal("Can’t enable", result.Presentation!.Heading);
        Assert.Contains("waiting for a restart", result.Text);
        Assert.Equal(0, settings.Saves);
        var rows = (await Run(service, before, new UpdateRequest { Action = "installed" })).InstalledMods!;
        Assert.All(rows, row => Assert.Empty(OperatorView.RowActions(row)));
    }

    [Fact]
    public async Task DisablingAModAnArmedInstallRequiresIsRefused()
    {
        // The new ZIP isn't in the running inventory yet, so its dependencies can't be seen there.
        var before = InstalledMods(null);
        var settings = new Settings([]);
        using var service = new UpdaterService(new Catalog(requires: "other"));
        var verified = await Run(service, before, new UpdateRequest { Action = "install", ModId = "probe", ReleaseId = 12 });
        Assert.Equal("Armed", (await Run(service, before, "arm", verified.TrialId)).TrialState);
        var result = await Switch(service, before, settings, "disable", "other", "1.0.0");
        Assert.Equal("Can’t disable", result.Presentation!.Heading);
        Assert.Contains("waiting for a restart", result.Text);
        Assert.Empty(settings.Entries);
    }

    [Fact]
    public async Task InstalledRowsShowTheFourLoadStatesAndTheActionsEachAllows()
    {
        var before = InstalledMods("1.0.0");
        var path = (string id) => Path.Combine(Root, id + ".zip");
        foreach (var id in new[] { "third", "fourth" }) File.WriteAllBytes(path(id), Package(id, "1.0.0"));
        var inventory = before with
        {
            Mods = [
                before.Find("probe")!,
                before.Find("other")!,
                new Installed("third", "third", "1.0.0", "server", path("third"), [], false, Loaded: false),
                new Installed("fourth", "fourth", "1.0.0", "server", path("fourth"), [], false, Loaded: false)
            ],
            Disabled = ["other@1.0.0", "third"],
            LoadDisabled = ["fourth"]
        };
        using var service = new UpdaterService(new Offline());
        var rows = (await Run(service, inventory, new UpdateRequest { Action = "installed" })).InstalledMods!.ToDictionary(row => row.Id);
        Assert.Equal(("Enabled", true, false, true), Flags(rows["probe"]));
        Assert.Equal(("Disabled on next restart", false, true, true), Flags(rows["other"]));
        Assert.Equal(("Disabled", false, true, true), Flags(rows["third"]));
        Assert.Equal(("Enabled on next restart", true, false, true), Flags(rows["fourth"]));
        Assert.Equal("Blocked", rows["other"].Status);
        Assert.Contains("Enable it before updating", rows["third"].CheckDetail);

        static (string, bool, bool, bool) Flags(InstalledModEntry row) => (row.State, row.CanDisable, row.CanEnable, row.CanRemove);
    }

    [Theory]
    [InlineData("server", "Enabled on next restart")]
    [InlineData("client", "Enabled on next world load")]
    public async Task OnlyAZipDisabledAtLoadShowsAPendingEnable(string side, string pending)
    {
        var before = InstalledMods("1.0.0", side);
        var path = (string id) => Path.Combine(Root, id + ".zip");
        File.WriteAllBytes(path("shadow"), Package("probe", "0.9.0", side));
        foreach (var id in new[] { "rejected", "enabled" }) File.WriteAllBytes(path(id), Package(id, "1.0.0", side));
        // A copy the loader shadowed, a ZIP it refused, and one enabled since it last read the list.
        var inventory = before with
        {
            Mods = [
                .. before.Mods,
                new Installed("probe", "probe", "0.9.0", side, path("shadow"), [], false, Loaded: false),
                new Installed("rejected", "rejected", "1.0.0", side, path("rejected"), [], false, Loaded: false),
                new Installed("enabled", "enabled", "1.0.0", side, path("enabled"), [], false, Loaded: false)
            ],
            LoadDisabled = ["enabled@1.0.0"]
        };
        using var service = new UpdaterService(new Offline());
        var rows = (await Run(service, inventory, new UpdateRequest { Action = "installed" })).InstalledMods!;
        var shadow = rows.Single(row => row.Version == "0.9.0");
        Assert.Equal(("", "Blocked"), (shadow.State, shadow.Status));
        Assert.Contains("Multiple installed sources", shadow.CheckDetail);
        Assert.False(OperatorView.Switched(rows.Single(row => row.Id == "rejected")));
        Assert.Equal(pending, rows.Single(row => row.Id == "enabled").State);
        // Disable only stops a ZIP that loads, or cancels a pending enable. (CanDisable, CanEnable, CanRemove)
        Assert.Equal((false, false, true), Flags(rows.Single(row => row.Id == "rejected")));
        Assert.Equal((false, false, false), Flags(shadow));
        Assert.Equal((true, false, true), Flags(rows.Single(row => row.Id == "enabled")));
        Assert.Equal((true, false, true), Flags(rows.Single(row => row.Id == "other")));

        static (bool, bool, bool) Flags(InstalledModEntry row) => (row.CanDisable, row.CanEnable, row.CanRemove);
    }

    [Fact]
    public async Task RowsOfferNothingForAModInAPendingChange()
    {
        var before = InstalledMods("1.0.0");
        using var service = new UpdaterService(new Offline());
        await Run(service, before, new UpdateRequest { Action = "plan", Targets = [new() { ModId = "probe", Kind = "remove", Version = "1.0.0" }] });
        var rows = (await Run(service, before, new UpdateRequest { Action = "installed" })).InstalledMods!.ToDictionary(row => row.Id);
        Assert.False(rows["probe"].CanDisable || rows["probe"].CanEnable || rows["probe"].CanRemove);
        Assert.True(rows["other"].CanDisable && rows["other"].CanRemove);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheOldPreviewIsListedAsBlockedWithNoActions(bool loaded)
    {
        var before = InstalledMods("1.0.0");
        var legacy = before.Find("probe")! with { Id = "moddbupdater", Name = "ModDB Updater", Loaded = loaded, Ready = loaded };
        var inventory = before with { Mods = [legacy], Disabled = loaded ? [] : ["moddbupdater@1.0.0"] };
        using var service = new UpdaterService(new Offline());
        var row = Assert.Single((await Run(service, inventory, new UpdateRequest { Action = "installed" })).InstalledMods!);
        Assert.Equal(("moddbupdater", "Blocked"), (row.Id, row.Status));
        Assert.Contains("old ModDB Updater preview", row.CheckDetail);
        Assert.False(row.CanDisable || row.CanEnable || row.CanRemove);
    }

    [Theory]
    [InlineData("probe", "1.0.0", true)]
    [InlineData("probe", "", false)]
    [InlineData("probe", "1.0.0@2", false)]
    [InlineData("probe", "111111111111111111111111111111111111111111111111111111111111111111111111111111111", false)]
    [InlineData("Probe_Mod", "1.0.0", false)]
    public async Task ARowOffersDisableOnlyForARequestTheServerAccepts(string id, string version, bool valid)
    {
        var before = InstalledMods("1.0.0");
        var mod = before.Find("probe")! with { Id = id, Name = id, Version = version };
        using var service = new UpdaterService(new Offline());
        var row = Assert.Single((await Run(service, before with { Mods = [mod] }, new UpdateRequest { Action = "installed" })).InstalledMods!);
        Assert.Equal(valid, row.CanDisable);
        Assert.Equal(valid, UpdaterSystem.ValidRequest(new UpdateRequest { Action = "disable", ModId = row.Id, Version = row.Version }));
        var listed = before with { Mods = [mod], Disabled = [id] };
        row = Assert.Single((await Run(service, listed, new UpdateRequest { Action = "installed" })).InstalledMods!);
        Assert.Equal(id == "probe", row.CanEnable);
        Assert.Equal(id == "probe", UpdaterSystem.ValidRequest(new UpdateRequest { Action = "enable", ModId = row.Id }));
    }

    [Fact]
    public async Task UpdatingADisabledModStillPointsAtEnable()
    {
        var before = InstalledMods("1.0.0") with { Disabled = ["probe@1.0.0"] };
        using var service = new UpdaterService(new Catalog());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Run(service, before, new UpdateRequest { Action = "download", ModId = "probe", ReleaseId = 12 }));
        Assert.Contains("Enable it before updating", error.Message);
    }

    [Fact]
    public async Task TheServerSeesAConfigDisabledZipAndCanRemoveIt()
    {
        var before = InstalledMods("1.0.0");
        var disabled = before.Find("other")!;
        var hash = Archive.Hash(disabled.Path);
        var running = before with { Mods = [before.Find("probe")!], Disabled = ["other@1.0.0"] };
        var server = ClientInventory.IncludeInactive(running, CancellationToken.None);
        var listed = server.Find("other")!;
        Assert.Equal((disabled.Path, false, false), (listed.Path, listed.Ready, listed.Loaded));
        using var service = new UpdaterService(new Offline());
        Assert.Equal("Disabled", (await Run(service, server, new UpdateRequest { Action = "installed" }))
            .InstalledMods!.Single(row => row.Id == "other").State);

        var verified = await Run(service, server, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "other", Kind = "remove", Version = "1.0.0" }]
        });
        Assert.Equal("Verified", verified.TrialState);
        Assert.Equal("Armed", (await Run(service, server, "arm", verified.TrialId)).TrialState);
        Assert.False(File.Exists(disabled.Path));
        using var next = new UpdaterService(new Offline());
        var after = ClientInventory.IncludeInactive(running, CancellationToken.None);
        Assert.Equal("Accepted", (await Run(next, after, "accept", verified.TrialId)).TrialState);
        Assert.Equal(hash, Archive.Hash(new ModSetJournal(before.StatePath, [Root]).Archived(verified.TrialId, "other")));
    }

    [Fact]
    public async Task TheServerScanKeepsAZipEnabledSinceStartupButStillSkipsAnUnknownOne()
    {
        var before = InstalledMods("1.0.0");
        var running = before with { Mods = [before.Find("probe")!] };
        var unknown = ClientInventory.IncludeInactive(running, CancellationToken.None);
        Assert.Null(unknown.Find("other"));
        var enabled = ClientInventory.IncludeInactive(running with { LoadDisabled = ["other@1.0.0"] }, CancellationToken.None);
        using var service = new UpdaterService(new Offline());
        Assert.Equal("Enabled on next restart", (await Run(service, enabled, new UpdateRequest { Action = "installed" }))
            .InstalledMods!.Single(row => row.Id == "other").State);
    }

    [Fact]
    public void ALinkedServerSearchRootIsSkippedWithoutReadingItsZips()
    {
        var before = InstalledMods("1.0.0");
        var real = Directory.CreateDirectory(Path.Combine(folder, "Elsewhere")).FullName;
        File.Move(before.Find("other")!.Path, Path.Combine(real, "other.zip"));
        File.WriteAllBytes(Path.Combine(real, "third.zip"), Package("third", "1.0.0"));
        var linked = Path.Combine(folder, "Linked");
        // A directory junction needs no elevation on Windows.
        if (OperatingSystem.IsWindows())
            System.Diagnostics.Process.Start("cmd", ["/c", "mklink", "/J", linked, real])!.WaitForExit();
        else Directory.CreateSymbolicLink(linked, real);
        try
        {
            Assert.True(File.Exists(Path.Combine(linked, "other.zip")));
            var running = before with { Mods = [before.Find("probe")!], Roots = [Root, linked], Disabled = ["other@1.0.0"] };
            var scanned = ClientInventory.IncludeInactive(running, CancellationToken.None);
            // The root is refused once, before its ZIPs are listed.
            Assert.Null(scanned.Find("other"));
            Assert.Equal(1, scanned.SkippedEntries);
        }
        finally { Directory.Delete(linked); }
    }

    [Fact]
    public void AnUnreadableSearchRootCountsAsSkippedInsteadOfFailingTheScan()
    {
        var before = InstalledMods("1.0.0");
        var locked = Directory.CreateDirectory(Path.Combine(folder, "Locked")).FullName;
        var running = before with { Mods = [before.Find("probe")!], Roots = [Root, locked], Disabled = ["other@1.0.0"] };
        Lock(locked, true);
        try
        {
            try
            {
                Directory.GetFiles(locked);
                return; // This account can read any folder, so there is nothing to simulate.
            }
            catch (UnauthorizedAccessException) { }
            var scanned = ClientInventory.IncludeInactive(running, CancellationToken.None);
            Assert.Equal(1, scanned.SkippedEntries);
            Assert.False(scanned.Find("other")!.Loaded);
        }
        finally { Lock(locked, false); }

        static void Lock(string path, bool locked)
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, locked ? UnixFileMode.None : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return;
            }
            var info = new DirectoryInfo(path);
            var acl = info.GetAccessControl();
            var rule = new System.Security.AccessControl.FileSystemAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.ListDirectory,
                System.Security.AccessControl.AccessControlType.Deny);
            if (locked) acl.AddAccessRule(rule);
            else acl.RemoveAccessRule(rule);
            info.SetAccessControl(acl);
        }
    }

    [Fact]
    public async Task RollingBackTheRemovalOfADisabledModEndsRestored()
    {
        var inventory = InstalledMods("1.0.0", "client");
        var disabled = inventory.Find("other")!;
        var profile = ClientInventory.IncludeInactive(inventory with
        {
            Mods = [inventory.Find("probe")!],
            Disabled = ["other@1.0.0"]
        }, CancellationToken.None);
        using var service = new UpdaterService(new Offline());
        var verified = await Run(service, profile, new UpdateRequest
        {
            Action = "plan",
            Targets = [new() { ModId = "other", Kind = "remove", Version = "1.0.0" }]
        });
        var id = verified.TrialId;
        Assert.Equal("Armed", (await Run(service, profile, "arm", id)).TrialState);
        using var next = new UpdaterService(new Offline());
        var removed = ClientInventory.IncludeInactive(inventory with { Mods = [inventory.Find("probe")!], Disabled = ["other@1.0.0"] },
            CancellationToken.None);
        Assert.Equal("RollbackAwaitingRestart", (await Run(next, removed, "rollback", id)).TrialState);
        Assert.True(File.Exists(disabled.Path));
        using var restarted = new UpdaterService(new Offline());
        var back = ClientInventory.IncludeInactive(inventory with { Mods = [inventory.Find("probe")!], Disabled = ["other@1.0.0"] },
            CancellationToken.None);
        Assert.Equal("Restored", (await Run(restarted, back, "observe", id)).TrialState);
    }

    [Fact]
    public async Task SinglePlayerSharesOneListSoAChangeAppliesOnce()
    {
        // The built-in server holds the client's list instance. Only My Mods runs there, but a
        // second editor on the same list must see the first change and leave it alone.
        var before = InstalledMods("1.0.0", "client");
        var shared = new Settings([]);
        var server = new Settings(shared.Entries);
        using var service = new UpdaterService(new Offline());
        await Switch(service, before, shared, "disable", "probe", "1.0.0");
        var again = await Switch(service, before, server, "disable", "probe", "1.0.0");
        Assert.Contains("already disabled", again.Text);
        Assert.Equal(["probe@1.0.0"], shared.Entries);
        Assert.Equal((1, 0), (shared.Saves, server.Saves));
    }

    private static Inventory WithDependency(Inventory inventory, string owner, string dependency) => inventory with
    {
        Mods = inventory.Mods.Select(mod => mod.Id == owner
            ? mod with { Dependencies = [new(dependency, "")] } : mod).ToArray()
    };

    private static Task<UpdaterResult> Switch(UpdaterService service, Inventory inventory, Settings settings,
        string action, string id, string version = "") =>
        Run(service, inventory, new UpdateRequest { Action = action, ModId = id, Version = version }, settings);

    private static Task<UpdaterResult> Run(UpdaterService service, Inventory inventory, UpdateRequest request, Settings settings) =>
        service.Execute(inventory, request, default, () => Task.FromResult(true), settings.Editor);

    // Stands in for the game's live list and its forced save.
    private sealed class Settings(List<string> entries)
    {
        internal List<string> Entries = entries;
        internal int Saves;
        internal bool Allowed = true;
        internal DisabledListEditor Editor => edit => Task.FromResult(DisabledList.Apply(() => Allowed, () => Entries, list =>
        {
            Entries = list;
            Saves++;
        }, edit));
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

    private static byte[] Package(string id, string version, string side = "server", string? requires = null)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var content = zip.CreateEntry("modinfo.json").Open())
            JsonSerializer.Serialize(content, new
            {
                modid = id,
                version,
                side,
                dependencies = requires is null ? new Dictionary<string, string>() : new() { [requires] = "" }
            });
        return bytes.ToArray();
    }

    private sealed class Catalog(string? badDownload = null, string side = "server", string? listing = null,
        string? requires = null) : HttpMessageHandler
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
                _ when uri.AbsolutePath == url => new ByteArrayContent(id == badDownload ? [0, 1] : Package(id, "2.0.0", side, requires)),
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
