using GearDeck.Core.Providers;
using Xunit;

namespace GearDeck.Tests;

public sealed class Ds5DongleProtocolTests
{
    [Fact]
    public void ParseFirmware_ReadsPrintableAsciiAndRejectsInvalidReports()
    {
        var report = new byte[128];
        report[0] = 0xF8;
        "LCT616-DS5 3.21H"u8.CopyTo(report.AsSpan(1));

        Assert.Equal("LCT616-DS5 3.21H", Ds5DongleProtocol.ParseFirmware(report));

        report[3] = 0xFF;
        Assert.Null(Ds5DongleProtocol.ParseFirmware(report));
        report[3] = (byte)'T';
        Assert.Null(Ds5DongleProtocol.ParseFirmware(report.AsSpan(0, 1)));
        Assert.Null(Ds5DongleProtocol.ParseFirmware(new byte[128]));
        Assert.Null(Ds5DongleProtocol.ParseFirmware(new byte[] { 0xF8, 0 }));
    }

    [Fact]
    public void ParseConfig_ReadsRealDeviceOffsets()
    {
        var report = new byte[128];
        byte[] actual = [0xF7, 0x03, 0x00, 0x00, 0x80, 0x3F, 0x7B, 0x00, 0x02, 0x1E, 0x01, 0x02, 0x40, 0x02, 0x01];
        actual.CopyTo(report, 0);

        var config = Ds5DongleProtocol.ParseConfig(report);
        Assert.NotNull(config);
        Assert.Equal(3, config!.ConfigVersion);

        Assert.Null(Ds5DongleProtocol.ParseConfig(report.AsSpan(0, 13)));
        report[0] = 0xF6;
        Assert.Null(Ds5DongleProtocol.ParseConfig(report));
    }

    [Fact]
    public void ParseStatus_ReadsSignedRssiAndAudioFlags()
    {
        var connected = Ds5DongleProtocol.ParseStatus([0xF9, 0x01, 0x80]);
        Assert.NotNull(connected);
        Assert.Equal(1, connected!.Rssi);
        Assert.Equal(0x80, connected.AudioFlags);
        Assert.False(connected.ControllerConnected);

        var signal = Ds5DongleProtocol.ParseStatus([0xF9, 0x81, 0x03]);
        Assert.NotNull(signal);
        Assert.Equal(-127, signal!.Rssi);
        Assert.Equal(3, signal.AudioFlags);
        Assert.True(signal.ControllerConnected);

        var idle = Ds5DongleProtocol.ParseStatus([0xF9, 0x00, 0x00]);
        Assert.NotNull(idle);
        Assert.True(idle!.ControllerConnected);
        Assert.Null(Ds5DongleProtocol.ParseStatus([0xF8, 0x81, 0x03]));
        Assert.Null(Ds5DongleProtocol.ParseStatus([0xF9, 0x81]));
    }

    [Fact]
    public void BuildUpdateConfigReport_PatchesFieldsAndPreservesRemainingBody()
    {
        var raw = new byte[128];
        byte[] actual = [0xF7, 0x03, 0x00, 0x00, 0x80, 0x3F, 0x7B, 0x00, 0x02, 0x1E, 0x01, 0x02, 0x40, 0x02, 0x01];
        actual.CopyTo(raw, 0);
        for (int index = 15; index < raw.Length; index++) raw[index] = (byte)(0x80 + index);

        var report = Ds5DongleProtocol.BuildUpdateConfigReport(
            raw, hapticsGain: 1.5f, speakerGain: 5, inactiveMinutes: 10,
            disablePicoLed: false, pollingRateMode: 3, controllerMode: 1);

        Assert.Equal(128, report.Length);
        Assert.Equal(0xF6, report[0]);
        Assert.Equal(0x01, report[1]);
        Assert.Equal(new byte[] { 0x00, 0x00, 0xC0, 0x3F }, report[3..7]);
        Assert.Equal(0x7B, report[7]);
        Assert.Equal(0x00, report[8]);
        Assert.Equal(5, report[9]);
        Assert.Equal(10, report[10]);
        Assert.Equal(0, report[11]);
        Assert.Equal(3, report[12]);
        Assert.Equal(0x40, report[13]);
        Assert.Equal(1, report[14]);
        Assert.Equal(1, report[15]);
        Assert.Equal(raw[14..63], report[15..64]);
        Assert.All(report[64..], value => Assert.Equal(0, value));
        Assert.Equal(0xF7, raw[0]);

        var preserved = Ds5DongleProtocol.BuildUpdateConfigReport(raw, speakerGain: 0);
        Assert.Equal(raw[1..8], preserved[2..9]);
        Assert.Equal(0, preserved[9]);
        Assert.Equal(raw[9..63], preserved[10..64]);
    }

    [Fact]
    public void BuildSaveFlashReport_HasOnlyReportAndSaveCommand()
    {
        var report = Ds5DongleProtocol.BuildSaveFlashReport();
        Assert.Equal(128, report.Length);
        Assert.Equal(0xF6, report[0]);
        Assert.Equal(0x02, report[1]);
        Assert.All(report[2..], value => Assert.Equal(0, value));
        Assert.Throws<ArgumentException>(() => Ds5DongleProtocol.BuildUpdateConfigReport(new byte[63]));
    }
}
