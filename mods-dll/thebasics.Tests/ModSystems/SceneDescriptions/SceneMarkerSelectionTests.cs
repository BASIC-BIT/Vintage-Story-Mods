using FluentAssertions;
using thebasics.ModSystems.SceneDescriptions;
using Vintagestory.API.MathTools;
using Vintagestory.API.Client;
using NSubstitute;
using Newtonsoft.Json.Linq;
using thebasics.Utilities;
using Vintagestory.API.Common;

namespace thebasics.Tests.ModSystems.SceneDescriptions;

public class SceneMarkerSelectionTests
{
    [Theory]
    [InlineData("north", 0)]
    [InlineData("east", 270)]
    [InlineData("south", 180)]
    [InlineData("west", 90)]
    public void WallBoxesMatchTheRotatedPlaque(string facing, float rotation)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Vintage-Story-Mods.sln"))) directory = directory.Parent;
        var json = JObject.Parse(File.ReadAllText(Path.Combine(directory!.FullName,
            "mods-dll/thebasics/assets/thebasics/blocktypes/scene-marker.json")));
        var expected = new Cuboidf(0.34375f, 0.34375f, 0, 0.65625f, 0.65625f, 0.0625f)
            .RotatedCopy(0, rotation, 0, new Vec3d(0.5, 0.5, 0.5));
        var box = json["selectionboxbytype"]!["*-wall-" + facing]!.ToObject<Cuboidf>()!;
        box.X1.Should().BeApproximately(expected.X1, 0.00001f);
        box.X2.Should().BeApproximately(expected.X2, 0.00001f);
        box.Z1.Should().BeApproximately(expected.Z1, 0.00001f);
        box.Z2.Should().BeApproximately(expected.Z2, 0.00001f);
    }

    [Fact]
    public void PlacedMarkerHasSelectionButNoStaticCollision()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Vintage-Story-Mods.sln"))) directory = directory.Parent;
        var json = JObject.Parse(File.ReadAllText(Path.Combine(directory!.FullName,
            "mods-dll/thebasics/assets/thebasics/blocktypes/scene-marker.json")));
        json["selectionboxbytype"].Should().NotBeNull();
        json["collisionbox"]!.Type.Should().Be(JTokenType.Null);
        json["collisionboxbytype"].Should().BeNull();
    }
    // The outline and the break decal are drawn from SymbolBox; the pick ray uses centre + half extent.
    // They have to describe the same cube or you break a box you were not aiming at.
    [Fact]
    public void OutlineBoxIsTheSameCubeThePickRayHits()
    {
        var data = new SceneDescriptionData { IndicatorScale = 2, HeightOffset = 1.5f };
        var box = SceneDescriptionBlock.SymbolBox(data);
        ((box.X1 + box.X2) / 2).Should().BeApproximately(0.5f, 1e-5f);
        ((box.Y1 + box.Y2) / 2).Should().BeApproximately(0.65f + data.HeightOffset, 1e-5f);
        ((box.Z1 + box.Z2) / 2).Should().BeApproximately(0.5f, 1e-5f);
        box.XSize.Should().BeApproximately(2 * data.SelectionHalfExtent, 1e-5f);
        box.YSize.Should().BeApproximately(2 * data.SelectionHalfExtent, 1e-5f);
        box.ZSize.Should().BeApproximately(2 * data.SelectionHalfExtent, 1e-5f);
    }

    [Fact]
    public void PickingExtentTracksIndicatorSizeWithoutMovingItsCenter()
    {
        var ray = new Ray(new Vec3d(0.9, 3, -3), new Vec3d(0, 0, 8));
        var center = new Vec3d(0, 3, 0);
        var small = new SceneDescriptionData { IndicatorScale = 0.25f };
        var large = new SceneDescriptionData { IndicatorScale = 3 };
        SceneMarkerSelection.IntersectBox(ray, center, 8, small.SelectionHalfExtent).Should().BeNull();
        SceneMarkerSelection.IntersectBox(ray, center, 8, large.SelectionHalfExtent).Should().NotBeNull();
        SceneMarkerSelection.IntersectBox(ray, center, 1, large.SelectionHalfExtent).Should().BeNull();
    }

    [Fact]
    public void RaisedMarkerCanBeSeenAtOneBlockFadeDistanceFromStandingEyeHeight()
    {
        var data = new SceneDescriptionData { IconDistance = 1, HeightOffset = 1, IndicatorScale = 1 };
        var center = new Vec3d(0.5, 0.65 + data.HeightOffset, 0.5);
        var feet = new Vec3d(0.5, 0, -0.6);
        var eye = feet.AddCopy(0, 1.65, 0);
        data.GetIconOpacity(data.SymbolDistance(eye, center)).Should().BePositive();
        data.GetIconOpacity(data.SymbolDistance(feet, center)).Should().Be(0);
    }

    [Fact]
    public void ShippedMarkerMetadataPassesBothServerSightFilters()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Vintage-Story-Mods.sln"))) directory = directory.Parent;
        directory.Should().NotBeNull();
        var json = JObject.Parse(File.ReadAllText(Path.Combine(directory!.FullName,
            "mods-dll/thebasics/assets/thebasics/blocktypes/scene-marker.json")));
        var marker = new SceneDescriptionBlock
        {
            BlockId = 42,
            Code = new AssetLocation("thebasics:scene-marker-ground"),
            RenderPass = Enum.Parse<EnumChunkRenderPass>(json.Value<string>("renderpass")!, true)
        };
        var policy = SightBlockPolicy.Resolve([marker], [], []);
        policy.GeneralFilter(new BlockPos(0), marker).Should().BeFalse();
        policy.StrictFilter(new BlockPos(0), marker).Should().BeFalse();
    }

    [Fact]
    public void SelectionHooksInstallAndDisposeAgainstTheGameApi()
    {
        using var selection = new SceneMarkerSelection(Substitute.For<ICoreClientAPI>());
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, false, false)]
    public void SupplementIsLimitedToPlayerPicking(bool picking, bool collision, bool sameWorld, bool expected)
    {
        SceneMarkerSelection.ShouldSupplement(picking, collision, sameWorld).Should().Be(expected);
    }

    [Fact]
    public void RaisedSymbolCanBeHitWithAnUnnormalizedRay()
    {
        var ray = new Ray(new Vec3d(0.5, 3.65, -3), new Vec3d(0, 0, 8));
        var hit = SceneMarkerSelection.IntersectBox(ray, new Vec3d(0.5, 3.65, 0.5), 8);
        hit.Should().NotBeNull();
        hit.Z.Should().BeApproximately(0.02, 0.00001);
    }

    [Fact]
    public void HitTestRespectsCloserTerrainRangeAndRayDirection()
    {
        var center = new Vec3d(0.5, 3.65, 0.5);
        var origin = new Vec3d(0.5, 3.65, -3);
        SceneMarkerSelection.IntersectBox(new Ray(origin, new Vec3d(0, 0, 8)), center, 2).Should().BeNull();
        SceneMarkerSelection.IntersectBox(new Ray(origin, new Vec3d(0, 0, -8)), center, 8).Should().BeNull();
        SceneMarkerSelection.IntersectBox(new Ray(origin, new Vec3d()), center, 8).Should().BeNull();
        SceneMarkerSelection.IntersectBox(new Ray(new Vec3d(5, 3.65, -3), new Vec3d(0, 0, 8)), center, 8).Should().BeNull();
    }
}
