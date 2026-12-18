using Xunit;

namespace BasicModManager.Tests;

public sealed class UpdatePlannerTests
{
    [Fact]
    public void CompatibleCycleUsesExactCandidateVersionsAndPreservesUnchangedMods()
    {
        var unchanged = Local("library", "4.0.0");
        var old = Local("alpha", "1.0.0", ("removed", "9.0.0"));
        var alpha = Candidate("alpha", "2.0.0", ("beta", "3.0.0"), ("library", "2.0.0"));
        var beta = Candidate("beta", "3.0.0", ("alpha", "2.0.0"));

        var result = UpdatePlanner.Validate(Server(old, unchanged), [beta, alpha]);

        Assert.True(result.Accepted);
        Assert.Equal([alpha, beta], result.Candidates);
        Assert.Collection(result.FinalInventory,
            item =>
            {
                Assert.Equal(("alpha", "2.0.0"), (item.Id, item.Version));
                Assert.False(item.Ready);
                Assert.Equal("", item.Path);
            },
            item => Assert.Equal(("beta", "3.0.0"), (item.Id, item.Version)),
            item => Assert.Same(unchanged, item));
    }

    [Fact]
    public void AReplacementCanConflictWithAnotherCandidateAndAnUnchangedDependent()
    {
        var gamma = Local("gamma", "1.0.0", ("library", "4.0.0"));
        var library = Local("library", "4.0.0");

        var result = UpdatePlanner.Validate(Server(gamma, library),
            [Candidate("library", "2.0.0"), Candidate("alpha", "1.0.0", ("library", "3.0.0"))]);

        Assert.False(result.Accepted);
        Assert.All(result.Issues, issue => Assert.Contains("You selected library 2.0.0", issue.Message));
        Assert.Collection(result.Issues,
            issue => AssertRequirement(issue, UpdatePlanIssueKind.IncompatibleDependency, "alpha", "library", "3.0.0"),
            issue => AssertRequirement(issue, UpdatePlanIssueKind.IncompatibleDependency, "gamma", "library", "4.0.0"));
    }

    [Fact]
    public void MissingRequirementIsActionableAndAnExactReleaseCanResolveIt()
    {
        var alpha = Candidate("alpha", "1.0.0", ("library", "2.0.0"));

        var blocked = UpdatePlanner.Validate(Server(), [alpha]);
        var repaired = UpdatePlanner.Validate(Server(), [alpha, Candidate("library", "2.0.0")]);

        AssertRequirement(Assert.Single(blocked.Issues), UpdatePlanIssueKind.MissingDependency, "alpha", "library", "2.0.0");
        Assert.Contains("Select a compatible version of library", blocked.Issues[0].Message);
        Assert.True(repaired.Accepted);
    }

    [Fact]
    public void AnInstalledDependencyCanIntroduceATransitiveRequirement()
    {
        var alpha = Candidate("alpha", "1.0.0", ("bridge", "*"));
        var bridge = Local("bridge", "1.0.0", ("library", "2.0.0"));

        var result = UpdatePlanner.Validate(Server(bridge), [alpha]);

        AssertRequirement(Assert.Single(result.Issues), UpdatePlanIssueKind.MissingDependency, "bridge", "library", "2.0.0");
    }

    [Fact]
    public void UnrelatedBrokenModsAndDuplicatesDoNotBlockAPlan()
    {
        var bad = Local("broken", "1.0.0", ("absent", "")) with { Ready = false };
        var duplicate = Local("dup", "1.0.0") with { Path = "another/dup.zip" };
        var library = Local("library", "3.0.0");
        var inventory = Server(duplicate, bad, Local("dup", "2.0.0"), library) with { Pins = ["library"] };

        var result = UpdatePlanner.Validate(inventory, [Candidate("alpha", "1.0.0", ("library", "2.0.0"))]);

        Assert.True(result.Accepted);
        Assert.Equal(["alpha", "broken", "dup", "dup", "library"], result.FinalInventory.Select(mod => mod.Id));
        Assert.Same(bad, result.FinalInventory[1]);
        Assert.Same(library, result.FinalInventory[^1]);
    }

    [Theory]
    [InlineData("game", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("creative", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("survival", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("basicmodmanager", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("moddbupdater", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("pinned", nameof(UpdatePlanIssueKind.Pinned))]
    [InlineData("disabled", nameof(UpdatePlanIssueKind.Disabled))]
    [InlineData("duplicate", nameof(UpdatePlanIssueKind.Duplicate))]
    public void IneligibleChangesAreBlocked(string id, string kind)
    {
        var inventory = Server(Local("duplicate", "1.0.0"), Local("duplicate", "2.0.0")) with
        {
            Disabled = ["disabled@4.2.0"],
            Pins = ["pinned"]
        };

        var result = UpdatePlanner.Validate(inventory, [Candidate(id, "3.0.0")]);

        Assert.Equal(kind, Assert.Single(result.Issues).Kind.ToString());
    }

    [Fact]
    public void DuplicateSelectionsAndDuplicateProvidersAreBlocked()
    {
        var selection = UpdatePlanner.Validate(Server(), [Candidate("alpha", "1.0.0"), Candidate("alpha", "2.0.0")]);
        var dependency = UpdatePlanner.Validate(Server(Local("library", "1.0.0"), Local("library", "2.0.0")),
            [Candidate("alpha", "1.0.0", ("library", ""))]);

        Assert.Equal(UpdatePlanIssueKind.Duplicate, Assert.Single(selection.Issues).Kind);
        AssertRequirement(Assert.Single(dependency.Issues), UpdatePlanIssueKind.Duplicate, "alpha", "library", "");
    }

    [Fact]
    public void ADisabledOrUnavailableDependencyCannotSatisfyARequirement()
    {
        var inventory = Server(Local("disabled", "2.0.0"), Local("unloaded", "2.0.0") with { Ready = false })
            with
        { Disabled = ["disabled@2.0.0"] };
        var result = UpdatePlanner.Validate(inventory, [Candidate("alpha", "1.0.0", ("disabled", "*"), ("unloaded", "*"))]);

        Assert.Collection(result.Issues,
            issue => AssertRequirement(issue, UpdatePlanIssueKind.Disabled, "alpha", "disabled", "*"),
            issue => AssertRequirement(issue, UpdatePlanIssueKind.UnavailableDependency, "alpha", "unloaded", "*"));
    }

    [Fact]
    public void PackageMustMatchTheSelectedReleaseAndTheExistingSide()
    {
        var candidate = Candidate("alpha", "2.0.0");
        var old = Server(Local("alpha", "1.0.0"));
        var differentId = candidate with { Manifest = candidate.Manifest with { Id = "other" } };
        var differentVersion = candidate with { Manifest = candidate.Manifest with { Version = "3.0.0" } };
        var differentSide = candidate with { Manifest = candidate.Manifest with { Side = "universal" } };

        Assert.All(new[] { differentId, differentVersion, differentSide }, invalid =>
            Assert.Equal(UpdatePlanIssueKind.InvalidCandidate, Assert.Single(UpdatePlanner.Validate(old, [invalid]).Issues).Kind));
    }

    [Fact]
    public void CandidateCannotDependOnItselfOrRequireANewerGame()
    {
        var result = UpdatePlanner.Validate(Server(), [Candidate("alpha", "1.0.0", ("alpha", "*"), ("game", "1.23.0"))]);
        Assert.Collection(result.Issues,
            issue => AssertRequirement(issue, UpdatePlanIssueKind.InvalidDependency, "alpha", "alpha", "*"),
            issue => AssertRequirement(issue, UpdatePlanIssueKind.IncompatibleDependency, "alpha", "game", "1.23.0"));
    }

    private static void AssertRequirement(UpdatePlanIssue issue, UpdatePlanIssueKind kind, string owner, string dependency,
        string requirement) => Assert.Equal((kind, owner, dependency, requirement),
        (issue.Kind, issue.ModId, issue.DependencyId, issue.Requirement));

    [Fact]
    public void AuditGroupsSharedRequirementsWithoutChangingVerificationOrBlockingUnrelatedRepairs()
    {
        var server = Server(Local("alpha", "1.0.0", ("library", "1.2.0")),
            Local("beta", "1.0.0", ("library", "1.10.0")), Local("library", "1.1.0"));
        var audit = Compatibility.Audit(server);
        Assert.Equal(1, audit.ConflictCount);
        Assert.Equal("library", audit.LookupId);
        Assert.Contains("Installed 1.1.0  ·  Needs 1.10.0 or newer", audit.Details);
        Assert.Contains("alpha (1.2.0+)", audit.Details);
        Assert.Contains("beta (1.10.0+)", audit.Details);
        Assert.Equal(2, UpdatePlanner.Inspect(server).Issues.Length);
        Assert.True(UpdatePlanner.Validate(server, [Candidate("unrelated", "2.0.0")]).Accepted);
        var repair = UpdatePlanner.Validate(server, [Candidate("library", "1.10.0")]);
        Assert.True(repair.Accepted);
    }

    [Fact]
    public void SingleAndBulkVerificationCatchTheSameTransitiveConflict()
    {
        var server = Server(Local("bridge", "2.0.0", ("lib", "1.2.0")));
        var candidate = Candidate("example", "1.0.0", ("bridge", "*"));
        var one = UpdaterService.CheckPackage(server, candidate, true);
        var set = UpdatePlanner.Validate(server, [candidate, Candidate("another", "1.0.0", ("bridge", ""))]);
        Assert.NotNull(one);
        Assert.Equal("lib", one.Presentation!.LookupId);
        Assert.Equal(1, one.Presentation.ConflictCount);
        Assert.Contains("Required by bridge", one.Text);
        Assert.Equal(Compatibility.Blocked(server, set).Text, one.Text);
        Assert.True(UpdatePlanner.Validate(server, [candidate, Candidate("lib", "1.2.0")]).Accepted);
    }

    [Fact]
    public void AuditReportsGameAndMissingModsAndExcludesDisabledOrClientOnlyOwners()
    {
        var server = Server(Local("alpha", "1.0.0", ("game", "1.23.0"), ("missing", "*")),
            Local("disabled", "1.0.0", ("ghost", "*")),
            Local("client", "1.0.0", ("ghost", "*")) with { Side = "client" }) with
        { Disabled = ["disabled@1.0.0"] };
        var audit = Compatibility.Audit(server);
        Assert.Equal(2, audit.ConflictCount);
        Assert.Contains("Running 1.22.7", audit.Details);
        Assert.Contains("Needs 1.23.0", audit.Details);
        Assert.DoesNotContain("ghost", audit.Details);
        Assert.Equal("missing", audit.LookupId);
        var partial = Compatibility.Audit(Server() with { SkippedEntries = 2 });
        Assert.Contains("Partial", partial.Heading);
        Assert.Contains("Missing metadata for 2", partial.Context);
    }

    [Fact]
    public void RemovingARequiredModNamesEveryDependantWithoutSelectingThem()
    {
        var server = Server(Local("library", "1.0.0"), Local("alpha", "1.0.0", ("library", "*")),
            Local("beta", "1.0.0", ("library", "*")), Local("loner", "1.0.0"));

        var blocked = UpdatePlanner.Validate(server, [], ["library"]);

        Assert.Collection(blocked.Issues,
            issue => AssertRequirement(issue, UpdatePlanIssueKind.RemovedDependency, "alpha", "library", "*"),
            issue => AssertRequirement(issue, UpdatePlanIssueKind.RemovedDependency, "beta", "library", "*"));
        Assert.Equal(["alpha", "beta", "loner"], blocked.FinalInventory.Select(mod => mod.Id));
        var report = Compatibility.Blocked(server, blocked).Text;
        Assert.Contains("library  ·  Selected for removal", report);
        Assert.Contains("Required by alpha, beta", report);
        Assert.True(UpdatePlanner.Validate(server, [], ["library", "alpha", "beta"]).Accepted);
        Assert.True(UpdatePlanner.Validate(server, [], ["loner"]).Accepted);
        var candidate = UpdatePlanner.Validate(server, [Candidate("gamma", "1.0.0", ("loner", ""))], ["loner"]);
        AssertRequirement(Assert.Single(candidate.Issues), UpdatePlanIssueKind.RemovedDependency, "gamma", "loner", "");
    }

    [Theory]
    [InlineData("game", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("creative", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("survival", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("basicmodmanager", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("moddbupdater", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("remote", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("absent", nameof(UpdatePlanIssueKind.InvalidCandidate))]
    [InlineData("pinned", nameof(UpdatePlanIssueKind.Pinned))]
    [InlineData("duplicate", nameof(UpdatePlanIssueKind.Duplicate))]
    [InlineData("selected", nameof(UpdatePlanIssueKind.Duplicate))]
    public void IneligibleRemovalsAreBlocked(string id, string kind)
    {
        var inventory = Server(Local("duplicate", "1.0.0"), Local("duplicate", "2.0.0"), Local("pinned", "1.0.0"),
            Local("basicmodmanager", "1.0.0"), Local("moddbupdater", "1.0.0"), Local("selected", "1.0.0")) with
        { Pins = ["pinned"], OtherSources = ["remote"] };

        var result = UpdatePlanner.Validate(inventory, id == "selected" ? [Candidate(id, "2.0.0")] : [], [id]);

        Assert.Equal(kind, result.Issues[0].Kind.ToString());
        Assert.Equal(id, result.Issues[0].ModId);
    }

    [Fact]
    public void ADisabledModCanBeRemovedButNotUpdated()
    {
        var inventory = Server(Local("disabled", "4.2.0")) with { Disabled = ["disabled@4.2.0"] };

        Assert.True(UpdatePlanner.Validate(inventory, [], ["disabled"]).Accepted);
        Assert.Equal(UpdatePlanIssueKind.Disabled,
            Assert.Single(UpdatePlanner.Validate(inventory, [Candidate("disabled", "5.0.0")]).Issues).Kind);
    }

    private static Inventory Server(params Installed[] mods) => new(mods, [], [], [], "", "1.22.7", true, 0);

    private static Installed Local(string id, string version, params (string Id, string Requirement)[] dependencies) =>
        new(id, id, version, "server", $"mods/{id}.zip",
            dependencies.Select(dependency => KeyValuePair.Create(dependency.Id, dependency.Requirement)).ToArray(), true);

    private static VerifiedCandidate Candidate(string id, string version, params (string Id, string Requirement)[] dependencies) =>
        new(id, version, 100, new string('A', 64),
            new Package(id, version, "server", dependencies.ToDictionary(dependency => dependency.Id, dependency => dependency.Requirement)));
}
