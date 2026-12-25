using FluentAssertions;
using thebasics.ModSystems.Teleportation;

namespace thebasics.Tests.ModSystems.Teleportation;

public class TeleportBackUtilTests
{
    [Fact]
    public void IsExpired_WhenExpiryDisabled_ReturnsFalse()
    {
        var recorded = new DateTime(2026, 6, 12, 12, 0, 0, DateTimeKind.Utc);

        TeleportBackUtil.IsExpired(recorded.Ticks, 0, recorded.AddHours(1)).Should().BeFalse();
    }

    [Fact]
    public void IsExpired_WhenEntryIsOlderThanExpiry_ReturnsTrue()
    {
        var recorded = new DateTime(2026, 6, 12, 12, 0, 0, DateTimeKind.Utc);

        TeleportBackUtil.IsExpired(recorded.Ticks, 30, recorded.AddSeconds(31)).Should().BeTrue();
    }

    [Fact]
    public void IsExpired_WhenEntryIsWithinExpiry_ReturnsFalse()
    {
        var recorded = new DateTime(2026, 6, 12, 12, 0, 0, DateTimeKind.Utc);

        TeleportBackUtil.IsExpired(recorded.Ticks, 30, recorded.AddSeconds(30)).Should().BeFalse();
    }

    [Fact]
    public void ShouldRecord_WhenDismountNudgesPlayerBesideSeat_ReturnsFalse()
    {
        // Getting out of a bed moves the player about one block sideways and up.
        TeleportBackUtil.ShouldRecord(100.5, 64.5625, 200.5, 101.5, 65, 200.5).Should().BeFalse();
    }

    [Fact]
    public void ShouldRecord_WhenTeleportIsFar_ReturnsTrue()
    {
        TeleportBackUtil.ShouldRecord(100, 64, 200, 5000, 110, -3000).Should().BeTrue();
    }

    [Fact]
    public void ShouldRecord_WhenChangingDimension_ReturnsTrue()
    {
        // Other dimensions are offset by 32768 blocks on the Y axis.
        TeleportBackUtil.ShouldRecord(100, 64, 200, 100, 64 + 32768, 200).Should().BeTrue();
    }

    [Fact]
    public void ShouldRecord_AtExactlyMinimumDistance_ReturnsTrue()
    {
        TeleportBackUtil.ShouldRecord(0, 0, 0, TeleportBackUtil.MinRecordDistance, 0, 0).Should().BeTrue();
    }
}
