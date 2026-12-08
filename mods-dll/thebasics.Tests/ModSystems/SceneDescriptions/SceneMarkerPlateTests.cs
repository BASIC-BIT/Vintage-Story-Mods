using System.Reflection;
using Newtonsoft.Json.Linq;
using FluentAssertions;
using NSubstitute;
using NSubstitute.Extensions;
using thebasics.ModSystems.Analytics;
using thebasics.ModSystems.SceneDescriptions;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace thebasics.Tests.ModSystems.SceneDescriptions;

[Collection(AnalyticsServiceTestCollection.Name)]
public class SceneMarkerPlateTests
{
    [Fact]
    public void GroundPlateIsCenteredAndHalfSizedWithMatchingSelection()
    {
        var assets = AssetsDirectory();
        var shape = JObject.Parse(File.ReadAllText(Path.Combine(assets, "shapes/block/scene-marker-ground.json")));
        var block = JObject.Parse(File.ReadAllText(Path.Combine(assets, "blocktypes/scene-marker.json")));
        var plate = shape["elements"]![0]!;
        plate["from"]!.ToObject<float[]>().Should().Equal(5.5f, 0, 5.5f);
        plate["to"]!.ToObject<float[]>().Should().Equal(10.5f, 1, 10.5f);
        foreach (var side in new[] { "north", "east", "south", "west" })
        {
            var box = block["selectionboxbytype"]![$"*-ground-{side}"]!.ToObject<Cuboidf>()!;
            box.X1.Should().Be(5.5f / 16);
            box.X2.Should().Be(10.5f / 16);
            box.Z1.Should().Be(5.5f / 16);
            box.Z2.Should().Be(10.5f / 16);
        }
    }

    [Fact]
    public void WallAndCeilingPlatesMatchGroundFootprintAndSelection()
    {
        var assets = AssetsDirectory();
        var block = JObject.Parse(File.ReadAllText(Path.Combine(assets, "blocktypes/scene-marker.json")));
        foreach (var attachment in new[] { "wall", "ceiling" })
        {
            var shape = JObject.Parse(File.ReadAllText(Path.Combine(assets, $"shapes/block/scene-marker-{attachment}.json")));
            foreach (var element in shape["elements"]!)
            {
                var from = element["from"]!.ToObject<float[]>()!;
                var to = element["to"]!.ToObject<float[]>()!;
                var lateralAxes = attachment == "wall" ? new[] { 0, 1 } : new[] { 0, 2 };
                var halfSize = element.Value<string>("name") == "marker" ? 2.5f : 1f;
                foreach (var axis in lateralAxes)
                {
                    from[axis].Should().Be(8 - halfSize);
                    to[axis].Should().Be(8 + halfSize);
                }
            }
        }

        var boxes = block["selectionboxbytype"]!;
        var ceiling = boxes["*-ceiling-*"]!.ToObject<Cuboidf>()!;
        ceiling.X1.Should().Be(5.5f / 16);
        ceiling.X2.Should().Be(10.5f / 16);
        ceiling.Z1.Should().Be(5.5f / 16);
        ceiling.Z2.Should().Be(10.5f / 16);
        foreach (var side in new[] { "north", "east", "south", "west" })
        {
            var wall = boxes[$"*-wall-{side}"]!.ToObject<Cuboidf>()!;
            wall.Y1.Should().Be(5.5f / 16);
            wall.Y2.Should().Be(10.5f / 16);
            if (side is "north" or "south")
            {
                wall.X1.Should().Be(5.5f / 16);
                wall.X2.Should().Be(10.5f / 16);
            }
            else
            {
                wall.Z1.Should().Be(5.5f / 16);
                wall.Z2.Should().Be(10.5f / 16);
            }
        }
    }

    [Fact]
    public void PlateUsesOpaqueDepthBiasedRendering()
    {
        var block = JObject.Parse(File.ReadAllText(Path.Combine(AssetsDirectory(), "blocktypes/scene-marker.json")));
        block.Value<string>("renderpass").Should().Be("OpaqueNoCull");
        block["vertexFlags"]!.Value<int>("zOffset").Should().BePositive();
    }

    [Theory]
    [InlineData("ground", "down")]
    [InlineData("wall", "north")]
    [InlineData("ceiling", "down")]
    public void PlateOmitsItsSupportAndInlayContactFaces(string attachment, string contactFace)
    {
        if (attachment == "ceiling")
        {
            var block = JObject.Parse(File.ReadAllText(Path.Combine(AssetsDirectory(), "blocktypes/scene-marker.json")));
            block["shapebytype"]!["*-ceiling-*"]!.Value<string>("base")
                .Should().Be("thebasics:block/scene-marker-ceiling");
        }
        var shape = JObject.Parse(File.ReadAllText(Path.Combine(AssetsDirectory(), $"shapes/block/scene-marker-{attachment}.json")));
        foreach (var element in shape["elements"]!)
            ((JObject)element["faces"]!).Property(contactFace).Should().BeNull();
    }

    private static string AssetsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Vintage-Story-Mods.sln"))) directory = directory.Parent;
        return Path.Combine(directory!.FullName, "mods-dll/thebasics/assets/thebasics");
    }

    [Fact]
    public void EnabledMarkerKeepsItsTerrainMesh()
    {
        var (_, marker, _, _) = CreateMarker();
        marker.OnTesselation(null, null).Should().BeFalse("the normal plate mesh must be added to the terrain");
    }

    [Fact]
    public void HiddenBaseLeavesOnlyTheSupplementalSymbolTarget()
    {
        var (block, marker, api, world) = CreateMarker();
        marker.Data.ShowBase = false;
        marker.OnTesselation(null, null).Should().BeTrue();
        block.GetSelectionBoxes(world.BlockAccessor, marker.Pos).Should().BeEmpty();
        api.Side.Returns(EnumAppSide.Server);
        block.GetSelectionBoxes(world.BlockAccessor, marker.Pos).Should().ContainSingle()
            .Which.Y1.Should().BeApproximately(SceneDescriptionBlock.SymbolBox(marker.Data).Y1, 0.00001f);
        SceneDescriptionBlock.SymbolIndex(marker.Data).Should().Be(0);
    }

    [Theory]
    [InlineData(EnumAppSide.Client)]
    [InlineData(EnumAppSide.Server)]
    public void DisabledMarkersFallBackToAVisibleSelectablePlate(EnumAppSide side)
    {
        var (block, marker, api, world) = CreateMarker();
        marker.Data.ShowBase = false;
        api.ModLoader.GetModSystem<SceneDescriptionSystem>().SetRuntimeEnabled(false);
        api.Side.Returns(side);

        marker.OnTesselation(null, null).Should().BeFalse();
        block.GetSelectionBoxes(world.BlockAccessor, marker.Pos).Should().Equal(block.SelectionBoxes);
        block.SelectedBox(new BlockSelection { Position = marker.Pos, SelectionBoxIndex = 0 })
            .Should().BeSameAs(block.SelectionBoxes[0]);
    }

    [Theory]
    [InlineData(0, 0f, 0.0625f)]
    [InlineData(1, 1.748f, 2.552f)]
    public void OutlineFollowsTheSelectedPart(int part, float bottom, float top)
    {
        var (block, marker, _, _) = CreateMarker();
        marker.Data.HeightOffset = 1.5f;
        marker.Data.IconDistance = 1;
        marker.Data.IndicatorScale = 1;
        var outlined = block.SelectedBox(new BlockSelection { Position = marker.Pos, SelectionBoxIndex = part });
        outlined.Should().NotBeNull();
        outlined!.Y1.Should().BeApproximately(bottom, 0.00001f);
        outlined.Y2.Should().BeApproximately(top, 0.00001f);
    }

    [Theory]
    [InlineData(EnumAppSide.Client)]
    [InlineData(EnumAppSide.Server)]
    public void PhysicalTargetDoesNotDependOnIconDistanceOrHeight(EnumAppSide side)
    {
        var (block, marker, api, world) = CreateMarker();
        api.Side.Returns(side);
        marker.Data.IconDistance = 1;
        marker.Data.HeightOffset = 5;
        marker.Data.GetIconOpacity(3).Should().Be(0);
        var boxes = block.GetSelectionBoxes(world.BlockAccessor, marker.Pos);
        boxes.Should().Contain(box => box.Y1 == 0 && box.Y2 == 0.0625f);
        block.GetCollisionBoxes(world.BlockAccessor, marker.Pos).Should().BeEmpty();
    }

    [Fact]
    public void BreakingPlateKeepsTheTerrainDecal()
    {
        var (block, marker, _, world) = CreateMarker();
        ((PlateTestPlayer)world.Player).CurrentBlockSelection = new BlockSelection { Position = marker.Pos, SelectionBoxIndex = 0 };
        var terrain = CubeMeshUtil.GetCube();
        var original = CubeMeshUtil.GetCube();
        var decal = original;
        block.GetDecal(world, marker.Pos, null, ref decal, ref terrain);
        decal.Should().BeSameAs(original);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CeilingPlacementUsesCeilingVariantAndChecksSupport(bool supported)
    {
        var (block, _, _, world) = CreateMarker();
        block.Code = new AssetLocation("thebasics:scene-marker-ground-north");
        var selection = new BlockSelection { Position = new BlockPos(0, 0, 0, 0), Face = BlockFacing.DOWN, HitPosition = new Vec3d(0.5, 1, 0.5) };
        var support = new Block { SideSolid = new SmallBoolArray(supported ? 63 : 0) };
        world.BlockAccessor.GetBlock(selection.Position.UpCopy()).Returns(support);
        world.BlockAccessor.GetBlock(selection.Position).Returns(new Block { Replaceable = 10000 });
        world.BlockAccessor.GetBlock(Arg.Any<AssetLocation>()).Returns(info => new Block
        {
            BlockId = ((AssetLocation)info[0]).Path.Contains("-ceiling-") ? 101 : 100
        });
        var player = new FakeServerPlayer("creator") { Entity = new EntityPlayer() };
        player.Entity.Pos.SetPos(0.5, -1, 2);
        world.Claims.TryAccess(player, selection.Position, EnumBlockAccessFlags.BuildOrBreak).Returns(true);
        var failure = "";
        block.TryPlaceBlock(world, player, new ItemStack(block), selection, ref failure).Should().Be(supported);
        if (supported) world.BlockAccessor.Received(1).SetBlock(101, selection.Position);
        else world.BlockAccessor.DidNotReceive().SetBlock(Arg.Any<int>(), Arg.Any<BlockPos>());
    }

    [Fact]
    public void ReusedCeilingPlacementReportsCeilingForPlacedAndMoved()
    {
        var sink = Substitute.For<IAnalyticsSink>();
        sink.IsEnabled.Returns(true);
        AnalyticsService.Configure(sink);
        try
        {
            var (block, marker, api, world) = CreateMarker();
            api.Side.Returns(EnumAppSide.Server);
            world.Side.Returns(EnumAppSide.Server);
            block.Code = new AssetLocation("thebasics:scene-marker-ground-north");
            marker.Block = new SceneDescriptionBlock { Variant = new RelaxedReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["attachment"] = "ceiling" }) };
            var selection = new BlockSelection { Position = marker.Pos, Face = BlockFacing.DOWN, HitPosition = new Vec3d(0.5, 1, 0.5) };
            world.BlockAccessor.GetBlock(selection.Position.UpCopy()).Returns(new Block { SideSolid = new SmallBoolArray(63) });
            world.BlockAccessor.GetBlock(selection.Position).Returns(new Block { Replaceable = 10000 });
            world.BlockAccessor.GetBlock(Arg.Any<AssetLocation>()).Returns(new Block { BlockId = 101 });
            var player = new FakeServerPlayer("creator") { Entity = new EntityPlayer() };
            player.Entity.Pos.SetPos(0.5, -1, 2);
            world.Claims.TryAccess(player, selection.Position, EnumBlockAccessFlags.BuildOrBreak).Returns(true);
            var stack = new ItemStack(block);
            new SceneDescriptionData { Title = "Reused" }.WriteTo(stack.Attributes);
            var failure = "";

            block.TryPlaceBlock(world, player, stack, selection, ref failure).Should().BeTrue();
            sink.Received(1).Track("feature used", Arg.Is<IDictionary<string, object>>(p =>
                (string)p["action"] == "placed" && (string)p["scene_mount"] == "ceiling"));
            sink.Received(1).Track("feature used", Arg.Is<IDictionary<string, object>>(p =>
                (string)p["action"] == "moved" && (string)p["scene_mount"] == "ceiling"));
        }
        finally { AnalyticsService.Shutdown(); }
    }

    [Fact]
    public void CeilingAssetTurnsThePlateTowardTheRoom()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Vintage-Story-Mods.sln"))) directory = directory.Parent;
        var assets = Path.Combine(directory!.FullName, "mods-dll/thebasics/assets/thebasics");
        var json = JObject.Parse(File.ReadAllText(Path.Combine(assets, "blocktypes/scene-marker.json")));
        var shapeRef = json["shapebytype"]!["*-ceiling-*"]!;
        var shape = JObject.Parse(File.ReadAllText(Path.Combine(assets,
            "shapes/" + shapeRef.Value<string>("base")!.Split(':')[1] + ".json")));
        var plate = shape["elements"]![0]!;
        var from = plate["from"]!.ToObject<float[]>()!;
        var to = plate["to"]!.ToObject<float[]>()!;
        var bounds = new Cuboidf(from[0] / 16, from[1] / 16, from[2] / 16, to[0] / 16, to[1] / 16, to[2] / 16)
            .RotatedCopy(shapeRef.Value<float>("rotateX"), 0, 0, new Vec3d(0.5, 0.5, 0.5));
        bounds.Y2.Should().BeApproximately(1, 0.00001f, "the ceiling plate must touch its support above");
        bounds.Y1.Should().BeGreaterThan(0.9f);
        var box = json["selectionboxbytype"]!["*-ceiling-*"]!.ToObject<Cuboidf>()!;
        box.Y1.Should().BeApproximately(bounds.Y1, 0.00001f);
        box.Y2.Should().BeApproximately(bounds.Y2, 0.00001f);
    }
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void DamageCracksStayOnLastDamagedPartAfterLookingAway(int part)
    {
        var (block, marker, _, world) = CreateMarker();
        var player = (PlateTestPlayer)world.Player;
        player.InventoryManager = Substitute.For<IPlayerInventoryManager>();
        var slot = new DummySlot();
        player.InventoryManager.ActiveHotbarSlot.Returns(slot);
        world.Claims.TryAccess(player, marker.Pos, EnumBlockAccessFlags.BuildOrBreak).Returns(true);
        var selection = new BlockSelection { Position = marker.Pos, SelectionBoxIndex = part };
        player.CurrentBlockSelection = selection;
        block.OnGettingBroken(player, selection, slot, 1, 0.1f, 1);
        player.CurrentBlockSelection = null!;
        var terrain = CubeMeshUtil.GetCube();
        var original = CubeMeshUtil.GetCube();
        var decal = original;
        block.GetDecal(world, marker.Pos, null, ref decal, ref terrain);
        if (part == 0) ReferenceEquals(decal, original).Should().BeTrue();
        else
        {
            ReferenceEquals(decal, original).Should().BeFalse();
            decal.xyz.Where((_, i) => i % 3 == 1).Min().Should().BeApproximately(0.248f, 0.00001f);
        }
    }
    private sealed class PlateTestPlayer : FakeServerPlayer, IClientPlayer
    {
        public float CameraPitch { get; set; }
        public float CameraRoll { get; set; }
        public float CameraYaw { get; set; }
        public EnumCameraMode CameraMode => EnumCameraMode.FirstPerson;
        public void ShowChatNotification(string message) { }
        public void TriggerFpAnimation(EnumHandInteract anim) { }
    }

    private static (SceneDescriptionBlock, SceneDescriptionBlockEntity, ICoreClientAPI, IClientWorldAccessor) CreateMarker()
    {
        var api = Substitute.For<ICoreClientAPI>();
        api.Side.Returns(EnumAppSide.Client);
        api.ObjectCache.Returns(new Dictionary<string, object>());
        var world = Substitute.For<IClientWorldAccessor>();
        api.World.Returns(world);
        ((ICoreAPI)api).World.Returns(world);
        world.ReturnsForAll<IClientPlayer>(new PlateTestPlayer { Entity = new EntityPlayer() });
        var system = new SceneDescriptionSystem();
        api.ModLoader.GetModSystem<SceneDescriptionSystem>().Returns(system);
        system.SetRuntimeEnabled(true);
        var block = new SceneDescriptionBlock { SelectionBoxes = [new Cuboidf(0.1875f, 0, 0.1875f, 0.8125f, 0.0625f, 0.8125f)] };
        typeof(CollectibleObject).GetField("api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(block, api);
        var marker = new SceneDescriptionBlockEntity { Api = api, Block = block, Pos = new BlockPos(0, 0, 0, 0) };
        marker.Data.ShowBase = true;
        world.BlockAccessor.GetBlockEntity(marker.Pos).Returns(marker);
        return (block, marker, api, world);
    }
}
