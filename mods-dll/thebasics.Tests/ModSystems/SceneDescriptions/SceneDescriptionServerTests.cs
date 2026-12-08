using FluentAssertions;
using NSubstitute;
using thebasics.Extensions;
using thebasics.ModSystems.SceneDescriptions;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace thebasics.Tests.ModSystems.SceneDescriptions;

[Collection(AnalyticsServiceTestCollection.Name)]
public partial class SceneDescriptionServerTests
{
    [Fact]
    public void CreativePickCopiesContentWithoutTheOriginalLock()
    {
        var (marker, player, world) = CreateMarker();
        marker.Block.Code = new AssetLocation("thebasics:scene-marker-ground-north");
        marker.Data.LockItemCode = "ui";
        var copied = marker.Block.OnPickBlock(world, marker.Pos);
        var data = SceneDescriptionData.ReadFrom(copied.Attributes);
        data.IsLocked.Should().BeFalse();
        data.Body.Should().Be(marker.Data.Body);
        marker.Data.IsLocked.Should().BeTrue();
        marker.InitializeFromItem(copied, player);
        marker.CanBreak(player).Should().BeTrue();
    }

    [Fact]
    public void NearbyScanReturnsOnlyPermittedMarkersInRangeFromLoadedChunks()
    {
        var (near, player, world) = CreateMarker();
        SceneDescriptionBlockEntity Place(int x, int dimension = 0, string author = "creator", bool claim = true)
        {
            var marker = new SceneDescriptionBlockEntity { Api = near.Api, Pos = new BlockPos(x, 0, 0, dimension) };
            marker.Data.AuthorUid = author;
            world.Claims.TryAccess(player, marker.Pos, EnumBlockAccessFlags.BuildOrBreak).Returns(claim);
            return marker;
        }

        var acrossChunkEdge = Place(-2);
        acrossChunkEdge.Data.LockItemCode = "locked";
        var denied = Place(3, claim: false);
        var otherOwner = Place(4, author: "other");
        var tooFar = Place(10);
        var otherDimension = Place(2, dimension: 1);
        var chunk = Substitute.For<IWorldChunk>();
        chunk.BlockEntities.Returns(new Dictionary<BlockPos, BlockEntity>
        {
            [otherDimension.Pos] = otherDimension,
            [denied.Pos] = denied,
            [otherOwner.Pos] = otherOwner,
            [tooFar.Pos] = tooFar,
            [near.Pos] = near
        });
        world.BlockAccessor.GetChunkAtBlockPos(new BlockPos(0, 0, 0, 0)).Returns(chunk);
        var westernChunk = Substitute.For<IWorldChunk>();
        westernChunk.BlockEntities.Returns(new Dictionary<BlockPos, BlockEntity> { [acrossChunkEdge.Pos] = acrossChunkEdge });
        world.BlockAccessor.GetChunkAtBlockPos(new BlockPos(-GlobalConstants.ChunkSize, 0, 0, 0)).Returns(westernChunk);

        SceneDescriptionSystem.FindNearby(world.BlockAccessor, player).Should().Equal(near, acrossChunkEdge);
        SceneDescriptionSystem.FindNearby(world.BlockAccessor, player, showAll: true).Should().Equal(near, acrossChunkEdge);
        player.PrivilegeCheck = privilege => privilege == Privilege.controlserver;
        SceneDescriptionSystem.FindNearby(world.BlockAccessor, player).Should().Equal(near, acrossChunkEdge);
        SceneDescriptionSystem.FindNearby(world.BlockAccessor, player, showAll: true).Should().Equal(near, acrossChunkEdge, otherOwner);
        world.BlockAccessor.DidNotReceive().GetChunkAtBlockPos(Arg.Is<BlockPos>(position => position.dimension != 0));
        SceneDescriptionBlock.BreakRefused(acrossChunkEdge, player).Should().BeTrue();
    }

    [Fact]
    public void NearbyScanReturnsNoMarkersBeforeThePlayerEntityLoads()
    {
        var player = new FakeServerPlayer();
        SceneDescriptionSystem.FindNearby(null!, player).Should().BeEmpty();
    }

    [Fact]
    public void NearbyScanUsesLocalChunkHeightInThePlayersDimension()
    {
        var (marker, player, world) = CreateMarker();
        player.Entity.Pos.Dimension = 1;
        marker.Pos = new BlockPos(0, 0, 0, 1);
        world.Claims.TryAccess(player, marker.Pos, EnumBlockAccessFlags.BuildOrBreak).Returns(true);
        var chunk = Substitute.For<IWorldChunk>();
        chunk.BlockEntities.Returns(new Dictionary<BlockPos, BlockEntity> { [marker.Pos] = marker });
        world.BlockAccessor.GetChunkAtBlockPos(new BlockPos(0, 0, 0, 1)).Returns(chunk);

        SceneDescriptionSystem.FindNearby(world.BlockAccessor, player).Should().Equal(marker);
        world.BlockAccessor.DidNotReceive().GetChunkAtBlockPos(Arg.Is<BlockPos>(pos => pos.dimension != 1 || pos.Y != 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NearbyPickupOnlyRemovesMarkerWhenItsItemFits(bool hasSpace)
    {
        var (marker, player, world) = CreateMarker();
        marker.Block.Code = new AssetLocation("thebasics:scene-marker-ground-north");
        marker.Data.Title = "Hidden in plain sight";
        marker.Data.HeightOffset = 2;
        marker.Data.ShowBase = true;
        player.InventoryManager = Substitute.For<IPlayerInventoryManager>();
        ItemStack? offered = null;
        player.InventoryManager.TryGiveItemstack(Arg.Any<ItemStack>(), true).Returns(call =>
        {
            offered = call.Arg<ItemStack>();
            return hasSpace;
        });

        SceneDescriptionSystem.TryPickUp(world, marker, player).Should().Be(hasSpace);
        offered.Should().NotBeNull();
        var recovered = SceneDescriptionData.ReadFrom(offered!.Attributes);
        recovered.Title.Should().Be(marker.Data.Title);
        recovered.Body.Should().Be(marker.Data.Body);
        recovered.HeightOffset.Should().Be(2);
        recovered.ShowBase.Should().BeTrue();
        world.BlockAccessor.Received(hasSpace ? 1 : 0).SetBlock(0, marker.Pos);
    }
    [Fact]
    public void OtherDimensionCannotSaveClearReadOrUnlock()
    {
        var (marker, player, _) = CreateMarker();
        player.Entity.Pos.Dimension = 1;
        marker.Data.Stamp();
        var stamp = marker.Data.ReadStamp;
        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Body = "Remote edit" }));
        marker.Data.Body.Should().Be("Original text");
        marker.OnReceivedClientPacket(player, 1006, null);
        marker.Data.ReadStamp.Should().Be(stamp);
        marker.Data.LockItemCode = "locked";
        marker.TryUnlock(player).Should().BeFalse();
        marker.Data.IsLocked.Should().BeTrue();
    }
    [Fact]
    public void ExplicitAppearanceDefaultsAreRememberedOnlyForFreshMarkers()
    {
        var (marker, player, _) = CreateMarker();
        marker.OnReceivedClientPacket(player, SceneDescriptionBlockEntity.SetAppearanceDefaultsPacketId, SerializerUtil.Serialize(new SceneDescriptionEditPacket
        {
            Title = "Old title",
            Body = "Old body",
            Color = (int)SceneMarkerColor.Blue,
            HeightOffset = 3,
            IndicatorScale = 2,
            IconDistance = 24,
            TextDistance = 5,
            IdleBobbing = false,
            ShowBase = false,
            ShowBodyInBubble = true,
            BubbleScale = 1.5f,
            TitleIcon = 6,
            TitleIconName = "wpHome",
            Display = (int)SceneDescriptionDisplay.AlwaysNearby,
            Symbol = (int)SceneMarkerSymbol.Diamond,
            SymbolIconName = "wpStar1",
            Effect = (int)SceneMarkerEffect.Hologram
        }));
        marker.InitializeFromItem(new ItemStack(new SceneDescriptionBlock()), player);
        marker.Data.Color.Should().Be(SceneMarkerColor.Blue);
        marker.Data.HeightOffset.Should().Be(3);
        marker.Data.IndicatorScale.Should().Be(2);
        marker.Data.IdleBobbing.Should().BeFalse();
        marker.Data.ShowBase.Should().BeFalse();
        marker.Data.ShowBodyInBubble.Should().BeTrue();
        marker.Data.BubbleScale.Should().Be(1.5f);
        marker.Data.TitleIconName.Should().Be("wpHome");
        marker.Data.TitleIcon.Should().Be(0);
        marker.Data.Symbol.Should().Be(SceneMarkerSymbol.Diamond);
        marker.Data.SymbolIconName.Should().Be("wpStar1");
        marker.Data.Effect.Should().Be(SceneMarkerEffect.Plain);
        marker.Data.TextDistance.Should().Be(5);
        marker.Data.Display.Should().Be(SceneDescriptionDisplay.AlwaysNearby);
        marker.Data.Title.Should().BeEmpty();
        marker.Data.Body.Should().BeEmpty();
        marker.Data.AuthorUid.Should().Be(player.PlayerUID);
        var pickedUp = new ItemStack(new SceneDescriptionBlock());
        new SceneDescriptionData { Title = "Existing", Color = SceneMarkerColor.Green, HeightOffset = 1 }.WriteTo(pickedUp.Attributes);
        marker.InitializeFromItem(pickedUp, player);
        marker.Data.Title.Should().Be("Existing");
        marker.Data.Color.Should().Be(SceneMarkerColor.Green);
        marker.Data.HeightOffset.Should().Be(1);
        marker.InitializeFromItem(new ItemStack(new SceneDescriptionBlock()), new FakeServerPlayer("other"));
        marker.Data.ShowBase.Should().BeTrue();
        marker.Data.Color.Should().Be(SceneMarkerColor.Gold);
        marker.Data.TextDistance.Should().Be(8);
    }

    [Fact]
    public void OrdinarySaveDoesNotChangeExplicitDefaults()
    {
        var (marker, player, _) = CreateMarker();
        const string key = "thebasics-scene-appearance";
        player.SetModData(key, new SceneDescriptionEditPacket { Color = (int)SceneMarkerColor.Green });

        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket
        {
            Body = "Edited",
            Color = (int)SceneMarkerColor.Red,
        }));

        marker.Data.Body.Should().Be("Edited");
        player.GetModData<SceneDescriptionEditPacket>(key).Color.Should().Be((int)SceneMarkerColor.Green);
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public void SavePreservesBaseVisibilityWhenTheClientOmitsIt(bool stored, bool? sent, bool expected)
    {
        var (marker, player, _) = CreateMarker();
        marker.Data.ShowBase = stored;
        var packet = new SceneDescriptionEditPacket { Title = "Updated title", ShowBase = sent };

        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(packet));

        marker.Data.Title.Should().Be("Updated title");
        marker.Data.ShowBase.Should().Be(expected);
    }

    [Theory]
    [InlineData(0.24f, true)]
    [InlineData(3.01f, true)]
    [InlineData(1.5f, false)]
    public void InvalidOrUnauthorizedDefaultsDoNotReplacePreferences(float scale, bool claim)
    {
        var (marker, player, _) = CreateMarker(claim);
        const string key = "thebasics-scene-appearance";
        player.SetModData(key, new SceneDescriptionEditPacket { Color = (int)SceneMarkerColor.Green });
        marker.OnReceivedClientPacket(player, SceneDescriptionBlockEntity.SetAppearanceDefaultsPacketId,
            SerializerUtil.Serialize(new SceneDescriptionEditPacket
            {
                IndicatorScale = scale,
                BubbleScale = 1,
                IconDistance = 24,
                TextDistance = 8,
                Color = (int)SceneMarkerColor.Blue,
            }));
        player.GetModData<SceneDescriptionEditPacket>(key).Color.Should().Be((int)SceneMarkerColor.Green);
    }

    [Fact]
    public void DeniedSaveDoesNotChangeRememberedAppearance()
    {
        var (marker, player, _) = CreateMarker(claim: false);
        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Color = (int)SceneMarkerColor.Blue }));
        marker.InitializeFromItem(new ItemStack(new SceneDescriptionBlock()), player);
        marker.Data.Color.Should().Be(SceneMarkerColor.Gold);
    }

    [Fact]
    public void ModStartup_RegistersSceneMarkersWithoutPadlockHooks()
    {
        var system = new SceneDescriptionSystem();
        try
        {
            system.Start(Substitute.For<ICoreAPI>());
        }
        finally
        {
            system.Dispose();
        }
    }

    private static (SceneDescriptionBlockEntity Marker, FakeServerPlayer Player, IWorldAccessor World) CreateMarker(bool claim = true)
    {
        LangTestHelper.EnsureEnglish();
        var api = Substitute.For<ICoreAPI>();
        var world = Substitute.For<IWorldAccessor>();
        api.Side.Returns(EnumAppSide.Server);
        api.World.Returns(world);
        world.Side.Returns(EnumAppSide.Server);
        var player = new FakeServerPlayer("creator") { Entity = new EntityPlayer() };
        player.Entity.Pos.SetPos(0.5, 0.5, 0.5);
        var marker = new SceneDescriptionBlockEntity { Api = api, Pos = new BlockPos(0, 0, 0, 0), Block = new SceneDescriptionBlock() };
        world.BlockAccessor.GetBlockEntity(marker.Pos).Returns(marker);
        world.Claims.TryAccess(Arg.Any<IPlayer>(), marker.Pos, EnumBlockAccessFlags.BuildOrBreak).Returns(claim);
        marker.Data.AuthorUid = "creator";
        marker.Data.AuthorName = "Original";
        marker.Data.Body = "Original text";
        return (marker, player, world);
    }

    [Fact]
    public void SaveAndLockPacketLocksWithoutAConsumable()
    {
        var (marker, player, world) = CreateMarker();
        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket
        { Body = "Saved and locked", LockAfterSave = true }));
        marker.Data.Body.Should().Be("Saved and locked");
        marker.Data.IsLocked.Should().BeTrue();
        marker.TryUnlock(player).Should().BeTrue();
        marker.TryUnlock(player).Should().BeFalse();
        world.DidNotReceive().SpawnItemEntity(Arg.Any<ItemStack>(), Arg.Any<Vec3d>(), Arg.Any<Vec3d>());
    }

    [Theory]
    [InlineData("other", true, false)]
    [InlineData("creator", false, false)]
    [InlineData("creator", true, true)]
    public void LockHandler_RejectsWrongOwnerDeniedClaimAndOutOfReach(string uid, bool claim, bool farAway)
    {
        var (marker, player, _) = CreateMarker(claim);
        player.PlayerUID = uid;
        if (farAway) player.Entity.Pos.SetPos(50, 50, 50);
        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket
        { Body = "Denied save", LockAfterSave = true }));
        marker.Data.Body.Should().Be("Original text");
        marker.Data.IsLocked.Should().BeFalse();
    }

    [Fact]
    public void UnlockHandler_RejectsOtherPlayerWithoutReturningPadlock()
    {
        var (marker, player, world) = CreateMarker();
        marker.Data.LockItemCode = "game:padlock-copper";
        player.PlayerUID = "other";
        marker.TryUnlock(player).Should().BeFalse();
        world.DidNotReceive().GetItem(Arg.Any<AssetLocation>());
        marker.Data.IsLocked.Should().BeTrue();
    }

    [Fact]
    public void LockedMarker_ExplosionDoesNotDropOrRemoveIt()
    {
        var (marker, _, world) = CreateMarker();
        marker.Data.LockItemCode = "game:padlock-copper";
        marker.Block.OnBlockExploded(world, marker.Pos, marker.Pos, EnumBlastType.RockBlast, "other");
        world.BlockAccessor.DidNotReceive().SetBlock(Arg.Any<int>(), Arg.Any<BlockPos>());
        world.DidNotReceive().SpawnItemEntity(Arg.Any<ItemStack>(), Arg.Any<Vec3d>(), Arg.Any<Vec3d>());
    }

    [Fact]
    public void AuthorizedEditPacket_PreservesCreatorWhenAnotherClaimMemberEdits()
    {
        var (marker, player, _) = CreateMarker();
        player.PlayerUID = "other";
        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Body = "Edited" }));
        marker.Data.Body.Should().Be("Edited");
        marker.Data.AuthorUid.Should().Be("creator");
        marker.Data.AuthorName.Should().Be("Original");
    }

    [Fact]
    public void EditorOpenedBeforeLock_CannotSaveAfterLock()
    {
        var (marker, player, _) = CreateMarker();
        marker.Data.LockItemCode = "game:padlock-copper";
        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Body = "Bypass" }));
        marker.Data.Body.Should().Be("Original text");
        marker.Data.IsLocked.Should().BeTrue();
    }

    [Theory]
    [InlineData(false, true, SceneMarkerSymbol.Information)]
    [InlineData(true, true, SceneMarkerSymbol.Exclamation)]
    [InlineData(false, false, SceneMarkerSymbol.Exclamation)]
    public void AppearancePacketUsesExistingEditPermissions(bool locked, bool claim, SceneMarkerSymbol expected)
    {
        var (marker, player, _) = CreateMarker(claim);
        marker.Data.LockItemCode = locked ? "game:padlock-copper" : "";
        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket
        {
            Body = "New appearance",
            Appearance = (int)SceneMarkerAppearance.Hybrid,
            Symbol = (int)SceneMarkerSymbol.Information,
            IconDistance = 80,
            UnlimitedIconDistance = true,
            Display = (int)SceneDescriptionDisplay.OnInteraction,
        }));
        marker.Data.Symbol.Should().Be(expected);
        marker.Data.Appearance.Should().Be(SceneMarkerAppearance.Billboard);
        marker.Data.AuthorUid.Should().Be("creator");
        marker.Data.IsLocked.Should().Be(locked);
        marker.Data.Display.Should().Be(!locked && claim ? SceneDescriptionDisplay.OnInteraction : SceneDescriptionDisplay.WhenTargeted);
        if (!locked && claim)
        {
            marker.Data.Symbol.Should().Be(SceneMarkerSymbol.Information);
            marker.Data.IconDistance.Should().Be(80);
            marker.Data.UnlimitedIconDistance.Should().BeTrue();
        }
    }

    [Fact]
    public void EditPacket_StillRejectsClaimDenial()
    {
        var (marker, player, _) = CreateMarker(claim: false);
        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Body = "Bypass" }));
        marker.Data.Body.Should().Be("Original text");
    }

    [Fact]
    public void HeldItemTooltip_DropsTheVanillaMaterialLine()
    {
        LangTestHelper.EnsureEnglish();
        var block = new SceneDescriptionBlock();
        var material = Lang.Get("Material: ") + Lang.Get("blockmaterial-" + EnumBlockMaterial.Stone);
        block.WithoutMaterialLine("Scene marker\r\n" + material + "\r\nWeight: 1\r\n", null, null)
            .Should().Be("Scene marker\r\nWeight: 1\r\n");
        block.WithoutMaterialLine("Scene marker\r\n", null, null).Should().Be("Scene marker\r\n");
    }

    [Fact]
    public void BreakHandler_RejectsNonCreatorEvenWithClaimAccess()
    {
        var (marker, player, world) = CreateMarker();
        marker.Data.LockItemCode = "game:padlock-copper";
        player.PlayerUID = "other";
        marker.Block.OnBlockBroken(world, marker.Pos, player);
        world.BlockAccessor.DidNotReceive().SetBlock(Arg.Any<int>(), Arg.Any<BlockPos>());
        world.DidNotReceive().SpawnItemEntity(Arg.Any<ItemStack>(), Arg.Any<Vec3d>(), Arg.Any<Vec3d>());
        marker.Data.IsLocked.Should().BeTrue();
    }

    [Fact]
    public void BreakHandler_RefusesTheCreatorAndAdminsWhileLocked()
    {
        var (marker, player, world) = CreateMarker();
        marker.Data.LockItemCode = "game:padlock-copper";
        player.PrivilegeCheck = _ => true;
        marker.Block.OnBlockBroken(world, marker.Pos, player);
        world.BlockAccessor.DidNotReceive().SetBlock(Arg.Any<int>(), Arg.Any<BlockPos>());
        marker.Block.GetDrops(world, marker.Pos, player).Should().BeEmpty();
        marker.Data.IsLocked.Should().BeTrue();
    }

    [Theory]
    [InlineData("creator", false, true, false)]
    [InlineData("other", false, true, false)]
    [InlineData("admin", true, true, false)]
    [InlineData("creator", false, false, true)]
    [InlineData("other", false, false, true)]
    public void PickupPolicy_LocksOutEveryoneAndOtherwiseUsesClaimAccess(string uid, bool admin, bool locked, bool allowed)
    {
        var (marker, player, _) = CreateMarker();
        marker.Data.LockItemCode = locked ? "game:padlock-copper" : string.Empty;
        player.PlayerUID = uid;
        player.PrivilegeCheck = privilege => admin && privilege == Privilege.controlserver;
        SceneDescriptionBlock.BreakRefused(marker, player).Should().Be(!allowed);
    }
    [Fact]
    public void DisabledMarkersStillAllowPersonalReadStateButRejectEdits()
    {
        var configField = typeof(thebasics.ModSystems.ChatUiSystem.ChatUiSystem)
            .GetField("_config", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var previous = configField.GetValue(null);
        try
        {
            configField.SetValue(null, new thebasics.Configs.ModConfig { EnableSceneMarkers = false });
            var (marker, player, _) = CreateMarker();
            marker.Data.Stamp();
            marker.OnReceivedClientPacket(player, 1004, BitConverter.GetBytes(marker.Data.ReadStamp));
            var key = SceneReadMarks.Key(marker.Pos);
            SceneReadMarks.IsRead(player.GetSceneReadMarks().Marks, key, marker.Data.ReadStamp).Should().BeTrue();
            marker.OnReceivedClientPacket(player, 1005, null);
            player.GetSceneReadMarks().Marks.Should().NotContainKey(key);
            marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Body = "Changed" }));
            marker.Data.Body.Should().Be("Original text");
        }
        finally { configField.SetValue(null, previous); }
    }
    [Fact]
    public void MarkReadPacket_RecordsTheCurrentStampWithoutEditPermission()
    {
        var (marker, player, _) = CreateMarker(claim: false);
        marker.Data.Stamp();
        var stamp = marker.Data.ReadStamp;
        marker.OnReceivedClientPacket(player, 1004, BitConverter.GetBytes(marker.Data.ReadStamp));
        var key = SceneReadMarks.Key(marker.Pos);
        SceneReadMarks.IsRead(player.GetSceneReadMarks().Marks, key, stamp).Should().BeTrue();

        marker.OnReceivedClientPacket(player, 1005, null);
        SceneReadMarks.IsRead(player.GetSceneReadMarks().Marks, key, stamp).Should().BeFalse();
    }

    [Fact]
    public void SavingOrClearingIssuesAFreshStampThatInvalidatesExistingMarks()
    {
        var (marker, player, _) = CreateMarker();
        marker.Data.Stamp();
        var key = SceneReadMarks.Key(marker.Pos);
        marker.OnReceivedClientPacket(player, 1004, BitConverter.GetBytes(marker.Data.ReadStamp));
        var marks = player.GetSceneReadMarks().Marks;

        marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Body = "Rewritten" }));
        SceneReadMarks.IsRead(marks, key, marker.Data.ReadStamp).Should().BeFalse();

        marker.OnReceivedClientPacket(player, 1004, BitConverter.GetBytes(marker.Data.ReadStamp));
        marks = player.GetSceneReadMarks().Marks;
        SceneReadMarks.IsRead(marks, key, marker.Data.ReadStamp).Should().BeTrue();
        marker.OnReceivedClientPacket(player, 1006, null);
        SceneReadMarks.IsRead(marks, key, marker.Data.ReadStamp).Should().BeFalse();
    }

    [Fact]
    public void ClearReadPacket_RequiresEditPermission()
    {
        var (marker, player, _) = CreateMarker(claim: false);
        marker.Data.Stamp();
        var stamp = marker.Data.ReadStamp;
        marker.OnReceivedClientPacket(player, 1006, null);
        marker.Data.ReadStamp.Should().Be(stamp);
    }

    [Theory]
    [InlineData(1002)]
    [InlineData(1006)]
    public void ReadMarkRejectsContentChangedSinceTheReaderOpened(int changePacket)
    {
        var (marker, player, _) = CreateMarker();
        marker.Data.Stamp();
        var displayedStamp = marker.Data.ReadStamp;
        marker.OnReceivedClientPacket(player, changePacket, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Body = "Replacement" }));
        marker.OnReceivedClientPacket(player, 1004, BitConverter.GetBytes(displayedStamp));
        player.GetSceneReadMarks().Marks.Should().NotContainKey(SceneReadMarks.Key(marker.Pos));
        marker.OnReceivedClientPacket(player, 1004, BitConverter.GetBytes(marker.Data.ReadStamp));
        SceneReadMarks.IsRead(player.GetSceneReadMarks().Marks, SceneReadMarks.Key(marker.Pos), marker.Data.ReadStamp).Should().BeTrue();
    }

    [Fact]
    public void ReadMarkRejectsMissingOrMalformedDisplayedStamp()
    {
        var (marker, player, _) = CreateMarker();
        marker.Data.Stamp();
        marker.OnReceivedClientPacket(player, 1004, null);
        marker.OnReceivedClientPacket(player, 1004, new byte[7]);
        player.GetSceneReadMarks().Marks.Should().NotContainKey(SceneReadMarks.Key(marker.Pos));
    }

    [Fact]
    public void PlacingAMarkerStampsItSoPickupAndReplaceClearsReadMarks()
    {
        var (marker, player, _) = CreateMarker();
        var picked = new ItemStack(new SceneDescriptionBlock());
        new SceneDescriptionData { Title = "Existing", ReadStamp = 42 }.WriteTo(picked.Attributes);
        marker.InitializeFromItem(picked, player);
        marker.Data.ReadStamp.Should().NotBe(42).And.NotBe(0);
    }
    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    public void SavesEmitOnlyAfterAcceptanceAndConsent(bool claim, bool consent, int expected)
    {
        var sink = Substitute.For<thebasics.ModSystems.Analytics.IAnalyticsSink>();
        sink.IsEnabled.Returns(consent);
        thebasics.ModSystems.Analytics.AnalyticsService.Configure(sink, playerPseudonymizer: _ => new string('c', 64));
        try
        {
            var (marker, player, _) = CreateMarker(claim);
            marker.OnReceivedClientPacket(player, 1002, SerializerUtil.Serialize(new SceneDescriptionEditPacket { Body = "private new text" }));
            sink.Received(expected).Track("feature used", Arg.Is<IDictionary<string, object>>(p => (string)p["action"] == "saved" && (string)p["scene_save_kind"] == "edit" && !p.ContainsKey("pseudonymous_player_id")));
        }
        finally { thebasics.ModSystems.Analytics.AnalyticsService.Shutdown(); }
    }
    [Fact]
    public void DuplicateReadChangesEmitOncePerActualTransition()
    {
        var sink = Substitute.For<thebasics.ModSystems.Analytics.IAnalyticsSink>();
        sink.IsEnabled.Returns(true);
        thebasics.ModSystems.Analytics.AnalyticsService.Configure(sink, playerPseudonymizer: _ => new string('c', 64));
        try
        {
            var (marker, player, _) = CreateMarker();
            marker.OnReceivedClientPacket(player, 1004, BitConverter.GetBytes(marker.Data.ReadStamp));
            marker.OnReceivedClientPacket(player, 1004, BitConverter.GetBytes(marker.Data.ReadStamp));
            marker.OnReceivedClientPacket(player, 1005, null);
            marker.OnReceivedClientPacket(player, 1005, null);
            sink.Received(1).Track("feature used", Arg.Is<IDictionary<string, object>>(p => (string)p["action"] == "marked_read"));
            sink.Received(1).Track("feature used", Arg.Is<IDictionary<string, object>>(p => (string)p["action"] == "marked_unread"));
        }
        finally { thebasics.ModSystems.Analytics.AnalyticsService.Shutdown(); }
    }
}
