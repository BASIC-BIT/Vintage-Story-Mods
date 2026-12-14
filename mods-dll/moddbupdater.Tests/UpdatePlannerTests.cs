using Xunit;

namespace ModDbUpdater.Tests;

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

    private static Inventory Server(params Installed[] mods) => new(mods, [], [], [], "", "1.22.7", true, 0);

    private static Installed Local(string id, string version, params (string Id, string Requirement)[] dependencies) =>
        new(id, id, version, "server", $"mods/{id}.zip",
            dependencies.Select(dependency => KeyValuePair.Create(dependency.Id, dependency.Requirement)).ToArray(), true);

    private static VerifiedCandidate Candidate(string id, string version, params (string Id, string Requirement)[] dependencies) =>
        new(id, version, 100, new string('A', 64),
            new Package(id, version, "server", dependencies.ToDictionary(dependency => dependency.Id, dependency => dependency.Requirement)));
}
