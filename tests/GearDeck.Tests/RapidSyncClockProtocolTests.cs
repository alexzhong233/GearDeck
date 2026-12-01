using GearDeck.Core.Providers;
using Xunit;

namespace GearDeck.Tests;

public class RapidSyncClockProtocolTests
{
    [Theory]
    [InlineData(2026, 8, 15, 12, 59, 4, "0a001007ea080f0c3b040600000000000000000000000000000000000000000000000000000000e2")]
    [InlineData(2026, 8, 15, 18, 59, 50, "0a001007ea080f123b320600000000000000000000000000000000000000000000000000000000ae")]
    [InlineData(2026, 6, 15, 20, 55, 3, "0a001007ea060f1437030100000000000000000000000000000000000000000000000000000000e6")]
    public void BuildTimeSyncReport_MatchesWireCaptures(
        int year, int month, int day, int hour, int minute, int second, string expectedHex)
    {
        var ts = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
        byte[] report = RapidSyncClockProtocol.BuildTimeSyncReport(ts);

        Assert.Equal(RapidSyncClockProtocol.ReportSize, report.Length);
        Assert.Equal(expectedHex, Convert.ToHexString(report).ToLowerInvariant());
    }

    [Fact]
    public void BuildTimeSyncReport_EncodesSundayAsZeroAndMaintainsChecksum()
    {
        var sunday = new DateTime(2026, 8, 16, 0, 0, 0, DateTimeKind.Local);
        byte[] report = RapidSyncClockProtocol.BuildTimeSyncReport(sunday);
        Assert.Equal(0, report[0x0A]);

        foreach (var sample in new[] { DateTime.MinValue, new DateTime(2026, 12, 31, 23, 59, 59) })
        {
            byte[] buf = RapidSyncClockProtocol.BuildTimeSyncReport(sample);
            byte sum = 0;
            foreach (byte b in buf)
                sum = unchecked((byte)(sum + b));
            Assert.Equal(RapidSyncClockProtocol.ChecksumTarget, sum);
        }
    }
}
