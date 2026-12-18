using Xunit;

namespace BasicModManager.Tests;

public sealed class OperatorViewTests
{
    [Fact]
    public void AnOldPreviewFolderCountsAsUnfinishedOnlyWithARecord()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bmm-legacy-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.False(UpdaterSystem.HasUnfinishedChange(folder));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "history.json"), "[]");
            Assert.False(UpdaterSystem.HasUnfinishedChange(folder));
            foreach (var record in new[] { "pending.json", "pending-set.json" })
            {
                File.WriteAllText(Path.Combine(folder, record), "");
                Assert.True(UpdaterSystem.HasUnfinishedChange(folder));
                File.Delete(Path.Combine(folder, record));
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void LongDiscussionPostsWrapWithoutDroppingTextOrSplittingCharacters()
    {
        var measured = new List<string>();
        var layout = new CommentLayout(element =>
        {
            measured.Add(element);
            return element == "W" ? 2 : 1;
        });
        var log = new string('x', 25_000);
        var lines = layout.Wrap(log, 21);
        Assert.Equal(log, string.Concat(lines));
        Assert.All(lines, line => Assert.InRange(line.Length, 1, 21));
        Assert.Equal(["x"], measured);
        Assert.Equal(["WW", "xy", "", "ab", "xyz"], layout.Wrap("WW xy\r\n\r\nab xyz", 4));
        Assert.Equal(["a\u0301\U0001F338", "xy"], layout.Wrap("a\u0301\U0001F338xy", 2));
        Assert.Equal(["W", "x"], layout.Wrap("Wx", 1));
        Assert.Equal(measured.Count, measured.Distinct().Count());
    }

    [Fact]
    public void AFailedRefreshDoesNotCountCachedVersionsAsUpdatesOrCurrent()
    {
        InstalledModEntry[] rows = [
            new() { Id = "first", Name = "Farm", Status = "Update available", AvailableReleaseId = 32, AvailableVersion = "2.1" },
            new() { Id = "second", Name = "Farm Tools", Status = "Update available", AvailableReleaseId = 12, Stale = true },
            new() { Id = "third", Status = "Current", Stale = true },
            new() { Id = "fourth", Status = "Check failed" },
            new() { Id = "fifth", Status = "Unchecked" },
            new() { Id = "sixth", Status = "Pinned" }
        ];
        Assert.Equal("6 installed  ·  1 update  ·  3 to review  ·  1 pinned  ·  1 unchecked", OperatorView.Summary(rows));
        Assert.Equal("first", Assert.Single(OperatorView.Filter(rows, " FARM ", true)).Id);
        Assert.Equal("second", Assert.Single(OperatorView.Filter(rows, "SecONd", false)).Id);
        Assert.Equal("Review 2.1", OperatorView.ReviewLabel(rows[0]));
        Assert.Equal("Retry check", OperatorView.ReviewLabel(rows[1]));
        Assert.DoesNotContain("up to date", OperatorView.EmptyUpdates(rows[1..]));
        Assert.Contains("haven’t been checked", OperatorView.EmptyUpdates(rows[4..]));
        Assert.Contains("blocked", OperatorView.EmptyUpdates(rows[1..4]));
    }

    [Fact]
    public void BulkSelectionOnlyAddsVisibleFreshUpdatesAndKeepsManualPicks()
    {
        InstalledModEntry Row(string id, string status = "Update available", bool stale = false, int release = 42) =>
            new()
            {
                Id = id,
                Name = id,
                Version = "1.0.0",
                Status = status,
                Stale = stale,
                AvailableReleaseId = release,
                AvailableVersion = "2.0.0"
            };
        InstalledModEntry[] rows = [Row("farm"), Row("farm"), Row("farmtools"), Row("farmpin", "Pinned"),
            Row("farmlib", stale: true), Row("farmhidden", release: 0), Row("other"), Row("farmskip", "Blocked")];
        var original = new ChangeTarget { ModId = "farmtools", Kind = "downgrade", ReleaseId = 11, Version = "0.9.0" };
        var selected = new Dictionary<string, ChangeTarget> { ["farmtools"] = original };
        var changes = OperatorView.SuggestedUpdates(OperatorView.Filter(rows, "farm", true), selected);
        var pick = Assert.Single(changes);
        Assert.Equal(("farm", "update", 42, "2.0.0"), (pick.ModId, pick.Kind, pick.ReleaseId, pick.Version));
        Assert.Contains("1.0.0 → 2.0.0", pick.Label);
        Assert.Equal(["farm", "other"], OperatorView.SuggestedUpdates(rows, selected).Select(change => change.ModId));
        Assert.Same(original, Assert.Single(selected).Value);
    }

    [Fact]
    public void BulkLimitRejectsTheWholeRequestInsteadOfDroppingChanges()
    {
        var full = string.Join(',', Enumerable.Range(1, OperatorView.PlanLimit).Select(index => $"item{index}@{index}"));
        var request = UpdaterSystem.ConsoleRequest("download", full, "");
        Assert.NotNull(request);
        Assert.Equal(OperatorView.PlanLimit, request.Targets.Length);
        Assert.Null(UpdaterSystem.ConsoleRequest("download", full + ",another@10", ""));
    }

    [Fact]
    public void SelectedVersionNamesTheExactChoiceEvenForADowngrade()
    {
        var choice = new ChangeTarget { Version = "5.9.1", Kind = "downgrade" };
        Assert.Equal("Selected 5.9.1", OperatorView.SelectedVersion(choice));
        Assert.Equal("Selected", OperatorView.SelectedVersion(new ChangeTarget()));
        Assert.Equal("1 mod selected", OperatorView.SelectionCount(1));
        Assert.Equal("12 mods selected", OperatorView.SelectionCount(12));
    }

    [Theory]
    [InlineData("download")]
    [InlineData("plan")]
    public void GroupedConsoleDownloadsKeepExactVersionsAndRequireExplicitDowngrades(string command)
    {
        var request = UpdaterSystem.ConsoleRequest(command, "alpha@32,-beta@12", "");
        Assert.NotNull(request);
        Assert.Equal("plan", request.Action);
        Assert.Collection(request.Targets,
            first => Assert.Equal(("alpha", 32, ""), (first.ModId, first.ReleaseId, first.Kind)),
            second => Assert.Equal(("beta", 12, "downgrade"), (second.ModId, second.ReleaseId, second.Kind)));
        Assert.Null(UpdaterSystem.ConsoleRequest(command, "alpha@32,alpha@16", ""));
        Assert.Null(UpdaterSystem.ConsoleRequest(command, "alpha@32,beta@0", ""));
        Assert.Null(UpdaterSystem.ConsoleRequest(command, "alpha@32,beta", ""));
    }

    [Theory]
    [InlineData("load-on-restart", "arm")]
    [InlineData("undo", "cancel")]
    [InlineData("keep", "accept")]
    [InlineData("discard", "discard")]
    [InlineData("rollback", "rollback")]
    public void ConsoleShowsOperatorActionsAndKeepsExistingCommandNames(string label, string action)
    {
        var id = Guid.NewGuid().ToString("N");
        Assert.Equal(label, UpdaterSystem.ConsoleAction(action));
        foreach (var command in new[] { label, action })
        {
            var request = UpdaterSystem.ConsoleRequest(command, id, "");
            Assert.NotNull(request);
            Assert.Equal((action, id), (request.Action, request.TrialId));
            Assert.Null(UpdaterSystem.ConsoleRequest(command, "invalid", ""));
        }
    }

    [Fact]
    public void APlanCanCarryRemovalsAlongsideReleases()
    {
        UpdateRequest Plan(params ChangeTarget[] targets) => new() { Action = "plan", Targets = targets };
        var update = new ChangeTarget { ModId = "alpha", ReleaseId = 32 };
        var removal = new ChangeTarget { ModId = "beta", Kind = "remove", Version = "1.0.0" };
        Assert.True(UpdaterSystem.ValidRequest(Plan(update, removal)));
        Assert.True(UpdaterSystem.ValidRequest(Plan(removal)));
        Assert.False(UpdaterSystem.ValidRequest(Plan(new ChangeTarget { ModId = "beta", Kind = "remove", ReleaseId = 5 })));
        Assert.False(UpdaterSystem.ValidRequest(Plan(update, new ChangeTarget { ModId = "alpha", Kind = "remove" })));
        Assert.False(UpdaterSystem.ValidRequest(Plan(new ChangeTarget { ModId = "beta", Kind = "delete" })));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.0.0")]
    [InlineData("1.0.0-rc.1")]
    [InlineData("v2 beta")]
    [InlineData("1.0\n")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345678901234567890")]
    [InlineData("123456789012345678901234567890123456789012345678901234567890123456789012345678901")]
    public void ARemovalNamesAVersionTheJournalAccepts(string version)
    {
        // Without a version the server could not tell whether the ZIP changed since review.
        var removal = new ChangeTarget { ModId = "beta", Kind = "remove", Version = version };
        Assert.Equal(ModSetJournal.RemovableVersion(version),
            UpdaterSystem.ValidRequest(new UpdateRequest { Action = "plan", Targets = [removal] }));
    }

    [Fact]
    public void OnlyActionsThatReadSkippedZipsScanForThem()
    {
        string[] scans = ["installed", "metadata", "checkall", "check", "versions", "review", "download", "install", "plan",
            "status", "arm", "recheck", "accept", "resume", "observe", "disable", "enable"];
        string[] skips = ["browse", "details", "cancel", "discard", "rollback", "close-recovery"];
        Assert.All(scans, action => Assert.True(OperatorView.ReadsInactive(action), action));
        Assert.All(skips, action => Assert.False(OperatorView.ReadsInactive(action), action));
    }

    [Fact]
    public void DisableNamesAnInstalledVersionAndEnableOnlyAnId()
    {
        UpdateRequest Switch(string action, string id, string version = "", int release = 0) =>
            new() { Action = action, ModId = id, Version = version, ReleaseId = release };
        Assert.True(UpdaterSystem.ValidRequest(Switch("disable", "alpha", "1.0.0")));
        Assert.True(UpdaterSystem.ValidRequest(Switch("enable", "alpha")));
        Assert.False(UpdaterSystem.ValidRequest(Switch("disable", "alpha")));
        Assert.False(UpdaterSystem.ValidRequest(Switch("disable", "alpha", "1.0.0@2")));
        Assert.False(UpdaterSystem.ValidRequest(Switch("disable", "alpha", new string('1', 81))));
        Assert.False(UpdaterSystem.ValidRequest(Switch("disable", "Alpha", "1.0.0")));
        Assert.False(UpdaterSystem.ValidRequest(Switch("disable", "alpha", "1.0.0", 5)));
        Assert.False(UpdaterSystem.ValidRequest(Switch("enable", "alpha", "1.0.0")));
        Assert.False(UpdaterSystem.ValidRequest(Switch("enable", "")));
        Assert.False(UpdaterSystem.ValidRequest(new() { Action = "disable", ModId = "alpha", Version = null! }));
    }

    [Theory]
    [InlineData("disable", true)]
    [InlineData("enable", true)]
    [InlineData("accept", true)]
    [InlineData("installed", false)]
    [InlineData("arm", false)]
    public void MyModsRereadsItsInventoryAfterAListChangeOrKeep(string action, bool refresh)
    {
        Assert.Equal(refresh, OperatorView.RefreshesInventory(action));
    }

    [Theory]
    [InlineData("disable", true)]
    [InlineData("enable", true)]
    [InlineData("arm", true)]
    [InlineData("cancel", true)]
    [InlineData("rollback", true)]
    [InlineData("accept", true)]
    [InlineData("metadata", false)]
    [InlineData("installed", false)]
    [InlineData("recheck", false)]
    [InlineData("browse", false)]
    public void ServerModsDropsItsMetadataInventoryAfterAListOrFileChange(string action, bool drop)
    {
        Assert.Equal(drop, OperatorView.InvalidatesSnapshot(action));
    }

    [Fact]
    public void SingleConsoleDownloadAndGroupedSyntaxStayDistinct()
    {
        var request = UpdaterSystem.ConsoleRequest("download", "alpha", "32");
        Assert.NotNull(request);
        Assert.Equal(("download", "alpha", 32), (request.Action, request.ModId, request.ReleaseId));
        Assert.Empty(request.Targets);
        Assert.Null(UpdaterSystem.ConsoleRequest("download", "alpha@32", "16"));
    }

    [Theory]
    [InlineData("Compatible update", true)]
    [InlineData("Compatible install", true)]
    [InlineData("Compatible downgrade", true)]
    [InlineData("Installed", false)]
    [InlineData("Prerelease", false)]
    [InlineData("Different game version", false)]
    public void CompatibleFilterStillOffersExplicitDowngrades(string status, bool expected)
    {
        Assert.Equal(expected, OperatorView.Compatible(new ModVersionEntry { Status = status }));
    }

    [Theory]
    [InlineData("Accepted", false)]
    [InlineData("Restored", false)]
    [InlineData("Cancelled", false)]
    [InlineData("RecoveryClosed", false)]
    [InlineData("Verified", true)]
    [InlineData("Armed", true)]
    [InlineData("Arming", true)]
    [InlineData("RollbackAwaitingRestart", true)]
    [InlineData("Unknown", true)]
    public void OnlyPendingWorkShouldInterruptAVisit(string phase, bool pending)
    {
        Assert.Equal(pending, OperatorView.NeedsTrial(phase, "Previous status"));
        Assert.False(OperatorView.NeedsTrial("", ""));
    }

    [Fact]
    public void UncheckedAndFailedFiltersDoNotClaimThereAreNoUpdates()
    {
        Assert.Equal("Updates", OperatorView.UpdatesTab([new() { Status = "Unchecked" }], true));
        Assert.Equal("Updates", OperatorView.UpdatesTab([new() { Status = "Check failed" }], true));
        Assert.Equal("Updates", OperatorView.UpdatesTab([new() { Status = "Current" }], true));
        var entry = new InstalledModEntry { Version = "1.3.4", Status = "Update available", AvailableVersion = "1.4.0" };
        Assert.False(OperatorView.HasUpdate(entry));
        Assert.Equal("1.3.4", OperatorView.InstalledStatus(entry));
        entry.AvailableReleaseId = 42;
        Assert.Equal("Updates (1)", OperatorView.UpdatesTab([entry, new() { Status = "Update available", Stale = true }], true));
        Assert.Equal("Updates", OperatorView.UpdatesTab([entry], false));
        Assert.Equal("1.3.4  ·  Update 1.4.0", OperatorView.InstalledStatus(entry));
        entry.DetailsPending = true;
        Assert.Equal("1.3.4", OperatorView.InstalledStatus(entry));
        Assert.Equal("Updates", OperatorView.UpdatesTab([entry], true));
        entry.DetailsPending = false;
        entry.Stale = true;
        Assert.DoesNotContain("1.4.0", OperatorView.InstalledStatus(entry));
    }

    [Theory]
    [InlineData("Verified", "arm", false)]
    [InlineData("Armed", "cancel", true)]
    [InlineData("Armed", "accept", false)]
    [InlineData("Armed", "rollback", false)]
    [InlineData("Armed", "", false)]
    [InlineData("RollbackAwaitingRestart", "", true)]
    [InlineData("RollbackAwaitingRestart", "close-recovery", false)]
    [InlineData("Restored", "", false)]
    [InlineData("Cancelled", "", false)]
    [InlineData("Accepted", "rollback", false)]
    [InlineData("Unknown", "", false)]
    public void OnlyPromptForAHostRestartWhenTheFilesAreInPlace(string phase, string action, bool restart)
    {
        Assert.Equal(restart, OperatorView.RestartRequired(phase, action.Length == 0 ? [] : [action]));
    }

    [Fact]
    public void EveryFileChangeRequiresStatusBeforeRetryAfterTimeout()
    {
        foreach (var name in new[] { "download", "install", "plan", "arm", "cancel", "discard",
                     "accept", "rollback", "close-recovery", "resume" })
            Assert.True(OperatorView.ChangesFiles(name));
        Assert.False(OperatorView.ChangesFiles("versions"));
    }

    [Theory]
    [InlineData("rollback", false)]
    [InlineData("cancel", true)]
    public void RestoringASelectionDescribesOnlyTheListedZips(string action, bool beforeRestart)
    {
        var trial = new UpdateResponse
        {
            IsPlan = true,
            Presentation = new UpdatePresentation { Details = "mod 1 → 2", RollbackChanges = "mod 2 → 1" }
        };
        Assert.Equal("mod 2 → 1", OperatorView.TrialSelection(trial, action));
        Assert.Equal("mod 1 → 2", OperatorView.TrialSelection(trial, "arm"));
        var body = OperatorView.RestoreNotice(trial.IsPlan, beforeRestart);
        Assert.Contains("Only the listed ZIPs", body);
        Assert.Contains("Other files will stay in place", body);
        Assert.Equal(beforeRestart, body.Contains("No restart is needed", StringComparison.Ordinal));
        Assert.Equal(!beforeRestart, body.Contains("Restart through your host", StringComparison.Ordinal));
        Assert.DoesNotContain("entire Mods folder", OperatorView.RestoreNotice(false, beforeRestart));
    }

    [Fact]
    public void LookupFailuresDoNotTellTheOperatorToRecoverFiles()
    {
        const string issue = "Connection interrupted.";
        foreach (var action in new[] { "browse", "details", "versions", "review", "installed", "check", "checkall" })
            Assert.Equal(issue, OperatorView.FailureMessage(action, issue));
        Assert.Contains("Refresh update status", OperatorView.FailureMessage("arm", issue));
    }

    [Fact]
    public void CatalogPagingOnlyAppliesToTheDisplayedQuery()
    {
        var original = new UpdateRequest { SearchText = "carry", Sort = "Trending", TagId = 2, Page = 1 };
        var next = new UpdateRequest { SearchText = "carry", Sort = "Trending", TagId = 2, Page = 2 };
        Assert.True(OperatorView.SameQuery(original, next));
        Assert.False(OperatorView.SameQuery(original, null));
        next.AllGameVersions = true;
        Assert.False(OperatorView.SameQuery(original, next));
        next.AllGameVersions = false;
        next.SearchText = "map";
        Assert.False(OperatorView.SameQuery(original, next));
        next.SearchText = original.SearchText;
        next.TagId = 9;
        Assert.False(OperatorView.SameQuery(original, next));
    }

    private static InstalledModEntry Managed(string id, string state = "Enabled", bool disable = true, bool enable = false) => new()
    {
        Id = id,
        Name = "Mod " + id,
        Version = "1.0.0",
        State = state,
        Status = "Update available",
        AvailableReleaseId = 42,
        AvailableVersion = "2.0.0",
        CanRemove = true,
        CanDisable = disable,
        CanEnable = enable
    };

    [Fact]
    public void ARemovalAndAVersionPickReplaceEachOtherForOneMod()
    {
        var draft = new Dictionary<string, ChangeTarget>();
        var update = Assert.Single(OperatorView.SuggestedUpdates([Managed("alpha")], draft));
        Assert.Null(OperatorView.Pick(draft, update));
        var removal = OperatorView.Removal(Managed("alpha"));
        Assert.Same(update, OperatorView.Pick(draft, removal));
        Assert.Same(removal, Assert.Single(draft).Value);
        Assert.Equal(("remove", 0, "1.0.0"), (removal.Kind, removal.ReleaseId, removal.Version));
        Assert.True(UpdaterSystem.ValidRequest(new UpdateRequest { Action = "plan", Targets = [removal] }));
        Assert.Same(removal, OperatorView.Pick(draft, update));
        Assert.Same(update, Assert.Single(draft).Value);
    }

    [Fact]
    public void UpdateAllKeepsAPickedRemovalUntilItIsDeselected()
    {
        InstalledModEntry[] rows = [Managed("alpha"), Managed("beta")];
        var removal = OperatorView.Removal(rows[0]);
        var draft = new Dictionary<string, ChangeTarget> { ["alpha"] = removal };
        Assert.Equal(["beta"], OperatorView.SuggestedUpdates(rows, draft).Select(change => change.ModId));
        Assert.Same(removal, draft["alpha"]);
        Assert.True(draft.Remove("alpha"));
        Assert.Equal(["alpha", "beta"], OperatorView.SuggestedUpdates(rows, draft).Select(change => change.ModId));
    }

    [Fact]
    public void ChangesNamesARemovalAndVerifiesItWithoutADownload()
    {
        var removal = OperatorView.Removal(Managed("alpha"));
        var update = new ChangeTarget { ModId = "beta", Kind = "update", ReleaseId = 42, Version = "2.0.0" };
        Assert.Equal("Remove Mod alpha 1.0.0", removal.Label);
        Assert.Equal("Added to Changes: Remove Mod alpha 1.0.0", OperatorView.Picked(removal));
        Assert.Equal("Removal  ·  ZIP moves to backup", OperatorView.ChangeStatus(removal));
        Assert.Equal("Update  ·  ModDB 42", OperatorView.ChangeStatus(update));
        Assert.Equal("Selected for removal", OperatorView.SelectedVersion(removal));
        Assert.Equal("Verify changes", OperatorView.PlanAction([removal]));
        Assert.Equal("Download and verify", OperatorView.PlanAction([removal, update]));
        Assert.True(OperatorView.HasRemoval("beta · 1.0.0 → 2.0.0 · ModDB 42\nalpha · 1.0.0 → Removed"));
        Assert.False(OperatorView.HasRemoval("beta · 1.0.0 → 2.0.0 · ModDB 42"));
    }

    [Theory]
    [InlineData("Enabled", true, false, true, "disable,remove", "1.0.0")]
    [InlineData("Disabled", false, true, true, "enable,remove", "1.0.0  ·  Disabled")]
    [InlineData("Disabled on next restart", false, true, true, "enable,remove", "1.0.0  ·  Disabled on next restart")]
    [InlineData("Enabled on next restart", true, false, true, "disable,remove", "1.0.0  ·  Enabled on next restart")]
    [InlineData("Disabled on next world load", false, true, true, "enable,remove", "1.0.0  ·  Disabled on next world load")]
    [InlineData("Enabled on next world load", true, false, true, "disable,remove", "1.0.0  ·  Enabled on next world load")]
    [InlineData("Enabled", true, true, true, "disable,enable,remove", "1.0.0")]
    [InlineData("Enabled", false, false, false, "", "1.0.0")]
    [InlineData("", false, false, false, "", "1.0.0")]
    public void RowsOfferOnlyTheActionsTheirFlagsAllowAndShowTheirState(string state, bool disable, bool enable, bool remove,
        string actions, string status)
    {
        var row = new InstalledModEntry
        {
            Id = "alpha",
            Version = "1.0.0",
            State = state,
            Status = "Blocked",
            DetailsPending = true,
            CanDisable = disable,
            CanEnable = enable,
            CanRemove = remove
        };
        Assert.Equal(actions, string.Join(',', OperatorView.RowActions(row)));
        Assert.Equal(status, OperatorView.InstalledStatus(row));
    }

    [Fact]
    public void AnEntryForAnotherVersionIsOfferedAsUnblockBesideDisable()
    {
        // Installed 1.0.0 loads, but "alpha@2.0.0" in the disabled list blocks updates. Enable would clear that entry.
        var row = new InstalledModEntry
        {
            Id = "alpha",
            Name = "Alpha",
            Version = "1.0.0",
            State = "Enabled",
            Status = "Blocked",
            CanDisable = true,
            CanEnable = true,
            CanRemove = true
        };
        Assert.Equal(["disable", "enable", "remove"], OperatorView.RowActions(row));
        Assert.Equal("Unblock", OperatorView.EnableLabel(row));
        var (title, body, confirm) = OperatorView.SwitchPrompt(row, true, false);
        Assert.Equal(("Unblock Alpha?", "Unblock"), (title, confirm));
        Assert.Equal("Alpha 1.0.0 isn’t disabled, but the disabled list still has an entry for another version of it, which blocks updates. "
            + "Unblocking removes that entry. Which version loads doesn’t change.", body);
        Assert.Equal(("Disable Alpha?", "Disable"), (OperatorView.SwitchPrompt(row, false, false).Title, OperatorView.SwitchPrompt(row, false, false).Confirm));

        row.CanDisable = false;
        Assert.Equal(["enable", "remove"], OperatorView.RowActions(row));
        Assert.Equal("Enable", OperatorView.EnableLabel(row));
        Assert.Equal("Enable Alpha?", OperatorView.SwitchPrompt(row, true, false).Title);
    }

    [Theory]
    [InlineData("Enabled", false, true, "on the next world load")]
    [InlineData("Enabled", false, false, "on the next server restart")]
    [InlineData("Disabled", true, false, "on the next server restart")]
    [InlineData("Disabled on next restart", true, false, "no restart is needed")]
    [InlineData("Enabled on next restart", false, true, "no restart is needed")]
    [InlineData("Disabled on next world load", true, true, "no restart is needed")]
    [InlineData("Enabled on next world load", false, true, "no restart is needed")]
    [InlineData("Disabled on next world load", false, true, "on the next world load")]
    public void SwitchConfirmationSaysWhenTheChangeTakesEffect(string state, bool enable, bool local, string timing)
    {
        var (title, body, confirm) = OperatorView.SwitchPrompt(Managed("alpha", state), enable, local);
        Assert.Equal(enable ? "Enable Mod alpha?" : "Disable Mod alpha?", title);
        Assert.Equal(enable ? "Enable" : "Disable", confirm);
        Assert.Contains(timing, body);
    }

    [Theory]
    [InlineData("x@2.0.0", "2.0.0", "1.0.0", true, "x is disabled as 2.0.0. The restored 1.0.0 will load. Disable it again after the restart if you want it off.")]
    [InlineData("x@2.0.0", "2.0.0", "1.0.0", false, "x is disabled as 2.0.0. Rolling back restores 1.0.0, which will load. Disable it again after the restart if you want it off.")]
    [InlineData("x@1.0.0", "1.0.0", "2.0.0", true, "x is disabled as 1.0.0. The restored 2.0.0 will load. Disable it again after the restart if you want it off.")]
    [InlineData("x", "2.0.0", "1.0.0", true, "")]
    [InlineData("x@2.0.0,x@1.0.0", "2.0.0", "1.0.0", true, "")]
    [InlineData("x@1.0.0", "2.0.0", "1.0.0", true, "")]
    [InlineData("y@2.0.0", "2.0.0", "1.0.0", true, "")]
    [InlineData("x@2.0.0", null, "1.0.0", true, "")]
    [InlineData("x@2.0.0", "2.0.0", null, true, "")]
    public void ARestoreSaysWhenItBringsBackAModDisabledOnlyAsTheWithdrawnVersion(string disabled, string? withdrawn,
        string? restored, bool restoring, string note)
    {
        Assert.Equal(note, OperatorView.RestoredWhileDisabled(disabled.Split(','), [("x", withdrawn, restored)], restoring));
    }

    [Theory]
    [InlineData("alpha,beta", false, "", "installed:alpha")]
    [InlineData("alpha,beta", true, "", "installed-back")]
    [InlineData("beta,gamma", false, "Mod alpha 1.0.0 disabled.", "installed:beta")]
    [InlineData("beta,gamma", true, "Mod alpha 1.0.0 disabled.", "installed:beta")]
    [InlineData("", true, "Mod alpha 1.0.0 disabled.", "empty-action")]
    public void ASwitchedModHiddenByTheFilterReportsItsResultInTheFooter(string visible, bool detail, string footer, string focus)
    {
        var shown = visible.Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal((footer, focus), OperatorView.AfterSwitch("alpha", shown, "Mod alpha 1.0.0 disabled.", detail));
    }

    [Fact]
    public void AModDisabledFromUpdatesOrHiddenByASearchLeavesTheShownRows()
    {
        var alpha = new InstalledModEntry { Id = "alpha", Name = "Alpha", Version = "1.0.0", Status = "Blocked", State = "Disabled on next restart" };
        var beta = new InstalledModEntry
        {
            Id = "beta",
            Name = "Beta",
            Version = "1.0.0",
            Status = "Update available",
            AvailableVersion = "2.0.0",
            AvailableReleaseId = 9
        };
        Assert.Equal(["beta"], OperatorView.Filter([alpha, beta], "", true).Select(row => row.Id));
        Assert.Equal(["beta"], OperatorView.Filter([alpha, beta], "bet", false).Select(row => row.Id));
        Assert.Equal(("Alpha 1.0.0 disabled.", "installed:beta"), OperatorView.AfterSwitch("alpha", ["beta"], "Alpha 1.0.0 disabled.", false));
        Assert.Equal(("Alpha 1.0.0 disabled.", "empty-action"), OperatorView.AfterSwitch("alpha", [], "Alpha 1.0.0 disabled.", false));
    }

    [Fact]
    public void ARefusalIsToldApartFromANewState()
    {
        Assert.True(OperatorView.Refused(new UpdatePresentation { Heading = "Can’t disable", Summary = "Required by beta, gamma." }));
        Assert.False(OperatorView.Refused(new UpdatePresentation { Heading = "Disabled on next restart" }));
        Assert.False(OperatorView.Refused(new UpdatePresentation { Heading = "Disabled on next world load" }));
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("enable")]
    public void ALostSwitchReplyIsReportedAsUnknownAndNeverRepeated(string action)
    {
        var text = OperatorView.TimeoutMessage(action);
        Assert.Contains("may or may not", text);
        Assert.Contains("reopen", text);
        Assert.DoesNotContain("Repeat", text);
        // Not a file change: no update status to refresh, and no trial is made unknown.
        Assert.False(OperatorView.ChangesFiles(action));
        Assert.Equal("The server didn’t reply. Repeat the request.", OperatorView.TimeoutMessage("versions"));
    }

    [Fact]
    public void ConsoleRemovalGoesThroughAVerifiedSelection()
    {
        var single = UpdaterSystem.ConsoleRequest("remove", "alpha", "");
        Assert.NotNull(single);
        Assert.Equal("plan", single.Action);
        var target = Assert.Single(single.Targets);
        Assert.Equal(("alpha", "remove", 0, ""), (target.ModId, target.Kind, target.ReleaseId, target.Version));
        Assert.Equal(["alpha", "beta"], UpdaterSystem.ConsoleRequest("remove", "alpha,beta", "")!.Targets.Select(t => t.ModId));
        Assert.Null(UpdaterSystem.ConsoleRequest("remove", "", ""));
        Assert.Null(UpdaterSystem.ConsoleRequest("remove", "alpha,alpha", ""));
        Assert.Null(UpdaterSystem.ConsoleRequest("remove", "alpha@3", ""));
        Assert.Null(UpdaterSystem.ConsoleRequest("remove", "alpha", "3"));
        Assert.Null(UpdaterSystem.ConsoleRequest("remove", "Alpha", ""));
        // A packet in that shape is refused. The console pins it first.
        Assert.False(UpdaterSystem.ValidRequest(single));
    }

    [Fact]
    public void ConsoleRemovalCarriesTheInstalledVersionAndRefusesAMissingMod()
    {
        var inventory = new Inventory([new Installed("alpha", "Alpha", "1.0.0-rc.1", "server", "alpha.zip", [], true)],
            [], [], [], "", "1.22.7", true, 0);
        var pinned = UpdaterSystem.PinRemovals(inventory, UpdaterSystem.ConsoleRequest("remove", "alpha", "")!);
        Assert.Equal("1.0.0-rc.1", Assert.Single(pinned.Targets).Version);
        Assert.True(UpdaterSystem.ValidRequest(pinned));
        var missing = Assert.Throws<InvalidOperationException>(() =>
            UpdaterSystem.PinRemovals(inventory, UpdaterSystem.ConsoleRequest("remove", "alpha,beta", "")!));
        Assert.Contains("beta is not installed on this server", missing.Message);
    }

    [Fact]
    public void ConsoleDisableNamesTheInstalledVersionAndEnableOnlyTheId()
    {
        var disable = UpdaterSystem.ConsoleRequest("disable", "alpha", "1.0.0");
        Assert.NotNull(disable);
        Assert.Equal(("disable", "alpha", "1.0.0", 0, ""), (disable.Action, disable.ModId, disable.Version, disable.ReleaseId, disable.TrialId));
        var numeric = UpdaterSystem.ConsoleRequest("disable", "alpha", "2");
        Assert.Equal(("2", 0), (numeric!.Version, numeric.ReleaseId));
        var enable = UpdaterSystem.ConsoleRequest("enable", "alpha", "");
        Assert.NotNull(enable);
        Assert.Equal(("enable", "alpha", ""), (enable.Action, enable.ModId, enable.Version));
        Assert.Null(UpdaterSystem.ConsoleRequest("disable", "alpha", ""));
        Assert.Null(UpdaterSystem.ConsoleRequest("disable", "alpha", "1.0.0@2"));
        Assert.Null(UpdaterSystem.ConsoleRequest("disable", "", "1.0.0"));
        Assert.Null(UpdaterSystem.ConsoleRequest("enable", "alpha", "1.0.0"));
        Assert.Null(UpdaterSystem.ConsoleRequest("enable", "", ""));
    }
}
