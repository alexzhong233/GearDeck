using GearDeck.Core.Services;
using Xunit;

namespace GearDeck.Tests;

public class DeviceRegistryTests
{
    [Fact]
    public void DualModePairs_ContainNoExactDuplicatesAndNoWiredWirelessCollisions()
    {
        var seenPairs = new HashSet<(ushort Vid, ushort Wired, ushort Wireless)>();
        var wiredSet = new HashSet<(ushort Vid, ushort Pid)>();
        var wirelessSet = new HashSet<(ushort Vid, ushort Pid)>();

        foreach (var pair in DeviceRegistry.DualModePairs)
        {
            Assert.True(seenPairs.Add((pair.VendorId, pair.WiredPid, pair.WirelessPid)),
                $"Duplicate pair: {pair.VendorId:X4}:{pair.WiredPid:X4}->{pair.WirelessPid:X4}");
            Assert.NotEqual(pair.WiredPid, pair.WirelessPid);
            wiredSet.Add((pair.VendorId, pair.WiredPid));
            wirelessSet.Add((pair.VendorId, pair.WirelessPid));
        }

        foreach (var (vid, pid) in wiredSet)
            Assert.False(wirelessSet.Contains((vid, pid)), $"VID:PID {vid:X4}:{pid:X4} listed as both wired and wireless");
    }

    [Theory]
    [InlineData(0x046D, 0xC0A9, 0xC54F)]
    [InlineData(0x046D, 0xC09B, 0xC54D)]
    [InlineData(0x046D, 0xC0A0, 0xC54D)]
    [InlineData(0x046D, 0xC094, 0xC547)]
    [InlineData(0x1532, 0x00C0, 0x00C1)]
    [InlineData(0x0E8D, 0x0880, 0x0703)]
    [InlineData(0x36A7, 0xA857, 0xA856)]
    [InlineData(0x36A7, 0xA861, 0xA860)]
    [InlineData(0x37B0, 0x0042, 0x0036)]
    [InlineData(0x3554, 0xF522, 0xF523)]
    [InlineData(0x258A, 0x002E, 0x002F)]
    [InlineData(0x1915, 0x0814, 0x0801)]
    [InlineData(0x3434, 0xD09D, 0xD05A)]
    public void DeviceUnifier_DelegatesPairsAndFlagsToDeviceRegistry(ushort vid, ushort wiredPid, ushort wirelessPid)
    {
        Assert.True(DeviceRegistry.IsKnownTransportPair(vid, wiredPid, vid, wirelessPid));
        Assert.True(DeviceUnifier.IsKnownTransportPair(vid, wiredPid, wirelessPid));
        Assert.True(DeviceUnifier.IsKnownWiredPid(vid, wiredPid));
        Assert.False(DeviceUnifier.IsKnownWirelessPid(vid, wiredPid));
        Assert.True(DeviceUnifier.IsKnownWirelessPid(vid, wirelessPid));
        Assert.False(DeviceUnifier.IsKnownWiredPid(vid, wirelessPid));
    }
}
