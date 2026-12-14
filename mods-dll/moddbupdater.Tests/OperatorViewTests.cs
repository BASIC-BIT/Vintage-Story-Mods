using Xunit;

namespace ModDbUpdater.Tests;

public sealed class OperatorViewTests
{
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
        Assert.Equal("Updates only", OperatorView.UpdateFilter([new() { Status = "Unchecked" }]));
        Assert.Equal("Updates only", OperatorView.UpdateFilter([new() { Status = "Check failed" }]));
        Assert.Equal("Updates (0)", OperatorView.UpdateFilter([new() { Status = "Current" }]));
        Assert.Equal("Updates (1)", OperatorView.UpdateFilter([new() { Status = "Update available" },
            new() { Status = "Update available", Stale = true }]));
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
    public void RestoringAPlanShowsReverseChangesAndDescribesFolderMoves(string action, bool beforeRestart)
    {
        var trial = new UpdateResponse
        {
            IsPlan = true,
            Presentation = new UpdatePresentation { Details = "mod 1 → 2", RollbackChanges = "mod 2 → 1" }
        };
        Assert.Equal("mod 2 → 1", OperatorView.TrialSelection(trial, action));
        Assert.Equal("mod 1 → 2", OperatorView.TrialSelection(trial, "arm"));
        var body = OperatorView.RestoreNotice(trial.IsPlan, beforeRestart);
        Assert.Contains("entire Mods folder", body);
        Assert.Contains("later additions and edits", body);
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
}
