using GearDeck.Core.Models;
using GearDeck.Core.Providers;
using GearDeck.Core.Services;
using Xunit;

namespace GearDeck.Tests;

public class RapooAhubProtocolTests
{
    [Fact]
    public void ParseStatusReport_DecodesRealLiveCapture()
    {
        byte[] capture =
        [
            0x07, 0x42, 0x01, 0x20, 0x03, 0x20, 0x03, 0x02, 0x64, 0x00,
            0x04, 0x84, 0x00, 0x21, 0x4B, 0x13, 0x02, 0x05, 0x00,
        ];

        RapooAhubProtocol.RapooAhubStatus? status = RapooAhubProtocol.ParseStatusReport(capture);
        Assert.NotNull(status);
        Assert.Equal(2, status!.ConProtocol);
        Assert.Equal(1, status.CpiStage);
        Assert.Equal(800, status.DpiX);
        Assert.Equal(800, status.DpiY);
        Assert.Equal(2, status.BatStatus);
        Assert.Equal(100, status.BatPercent);
        Assert.Equal(4, status.KeyScanRate);
        Assert.Equal(0x84, status.PollRateCode);
        Assert.Equal(2000, RapooAhubProtocol.DecodePollingRateHz((byte)status.PollRateCode));
        Assert.Equal(0, status.ActiveProfile);
        Assert.Equal((ushort)0x4B21, status.UsbPid);
        Assert.Equal(5, status.SensorMode);

        // Windows 侧有时去掉前导 ReportId，18B 裸数据同样可解析且字段一致。
        RapooAhubProtocol.RapooAhubStatus? sliced = RapooAhubProtocol.ParseStatusReport(capture.AsSpan(1));
        Assert.NotNull(sliced);
        Assert.Equal(status, sliced!);

        // BatStatus=0 表示休眠/无效，不能被当作有效电量或充电状态。
        byte[] sleeping = (byte[])capture.Clone();
        sleeping[7] = 0x00;
        RapooAhubProtocol.RapooAhubStatus? sleep = RapooAhubProtocol.ParseStatusReport(sleeping);
        Assert.NotNull(sleep);
        Assert.Equal(0, sleep!.BatStatus);
        Assert.NotInRange(sleep.BatStatus, 1, 3);

        // 不足 18B 有效负载时返回 null。
        Assert.Null(RapooAhubProtocol.ParseStatusReport(capture.AsSpan(0, 17)));
        Assert.Null(RapooAhubProtocol.ParseStatusReport([0x07, 0x42, 0x01]));
    }

    [Fact]
    public void DecodeFeatureAnswer_HandlesWindowsRawAndMacOsPrepended()
    {
        var windows = RapooAhubProtocol.DecodeFeatureAnswer([0x01, 0x00, 0x00, 0x00, 0x90, 0x01, 0x20, 0x03]);
        Assert.True(windows.Ok);
        Assert.False(windows.IsBusy);
        Assert.Equal<byte>([0x90, 0x01, 0x20, 0x03], windows.Payload);

        var macOs = RapooAhubProtocol.DecodeFeatureAnswer([0x08, 0x01, 0x00, 0x00, 0x00, 0x64]);
        Assert.True(macOs.Ok);
        Assert.False(macOs.IsBusy);
        Assert.Equal<byte>([0x64], macOs.Payload);

        var busyRaw = RapooAhubProtocol.DecodeFeatureAnswer([0x02, 0x00, 0x00, 0x00]);
        Assert.False(busyRaw.Ok);
        Assert.True(busyRaw.IsBusy);

        var busyMacOs = RapooAhubProtocol.DecodeFeatureAnswer([0x08, 0x02, 0x00, 0x00, 0x00]);
        Assert.False(busyMacOs.Ok);
        Assert.True(busyMacOs.IsBusy);
    }

    [Fact]
    public void BuildReadWriteEeprom_Formats33ByteFrame()
    {
        uint readAddr = RapooAhubProtocol.ProfileBase + RapooAhubProtocol.OffDpiX;
        byte[] read = RapooAhubProtocol.BuildReadEeprom(RapooAhubProtocol.ConnWired, readAddr, 14);
        Assert.Equal(RapooAhubProtocol.FrameLength, read.Length);
        Assert.Equal(RapooAhubProtocol.ConfigReportId, read[0]);
        Assert.Equal(RapooAhubProtocol.ConnWired, read[1]);
        Assert.Equal(RapooAhubProtocol.CmdRead, read[2]);
        Assert.Equal(14, read[3]);
        Assert.Equal(new byte[] { (byte)readAddr, (byte)(readAddr >> 8), (byte)(readAddr >> 16), (byte)(readAddr >> 24) }, read[4..8]);

        uint writeAddr = RapooAhubProtocol.ProfileBase + RapooAhubProtocol.OffRtLeftSwitch;
        byte[] write = RapooAhubProtocol.BuildWriteEeprom(RapooAhubProtocol.ConnReceiver, writeAddr, [1, 4, 3]);
        Assert.Equal(RapooAhubProtocol.FrameLength, write.Length);
        Assert.Equal(RapooAhubProtocol.ConfigReportId, write[0]);
        Assert.Equal(RapooAhubProtocol.ConnReceiver, write[1]);
        Assert.Equal(RapooAhubProtocol.CmdWrite, write[2]);
        Assert.Equal(3, write[3]);
        Assert.Equal(new byte[] { (byte)writeAddr, (byte)(writeAddr >> 8), (byte)(writeAddr >> 16), (byte)(writeAddr >> 24) }, write[4..8]);
        Assert.Equal<byte>([1, 4, 3], write[8..11]);
    }

    [Fact]
    public void LinearRipple_InvertedPolarityRoundTrips()
    {
        Assert.Equal((false, false), RapooAhubProtocol.DecodeLinearRipple(0x03));
        Assert.Equal((true, true), RapooAhubProtocol.DecodeLinearRipple(0x00));
        Assert.Equal((true, false), RapooAhubProtocol.DecodeLinearRipple(0x02));
        Assert.Equal((false, true), RapooAhubProtocol.DecodeLinearRipple(0x01));

        for (int raw = 0; raw <= 3; raw++)
        {
            var (angle, ripple) = RapooAhubProtocol.DecodeLinearRipple((byte)raw);
            Assert.Equal((byte)raw, RapooAhubProtocol.EncodeLinearRipple(angle, ripple));
        }
    }

    [Fact]
    public void PollingRateAndSensorModes_MapOfficially()
    {
        int[] rates = [125, 250, 500, 1000, 2000, 4000, 8000];
        byte[] codes = [0x08, 0x04, 0x02, 0x01, 0x84, 0x82, 0x81];
        for (int i = 0; i < rates.Length; i++)
        {
            Assert.Equal(codes[i], RapooAhubProtocol.EncodePollingRateCode(rates[i]));
            Assert.Equal(rates[i], RapooAhubProtocol.DecodePollingRateHz(codes[i]));
            Assert.Equal(i, RapooAhubProtocol.PollingRateSlotIndex(rates[i]));
        }

        Assert.Null(RapooAhubProtocol.EncodePollingRateCode(333));
        Assert.Null(RapooAhubProtocol.DecodePollingRateHz(0xFF));
        Assert.Null(RapooAhubProtocol.PollingRateSlotIndex(333));

        Assert.Equal<int>([1, 0], RapooAhubProtocol.GetValidSensorModes(125));
        Assert.Equal<int>([2, 1, 0], RapooAhubProtocol.GetValidSensorModes(500));
        Assert.Equal<int>([5, 4, 3, 2, 1], RapooAhubProtocol.GetValidSensorModes(1000));
        Assert.Equal<int>([5, 4, 3, 2], RapooAhubProtocol.GetValidSensorModes(2000));
        Assert.Equal<int>([5, 4, 3], RapooAhubProtocol.GetValidSensorModes(4000));
        Assert.Equal<int>([5, 4, 3], RapooAhubProtocol.GetValidSensorModes(8000));
    }

    [Fact]
    public void ButtonActions_DecodeAndEncodeRealSlots()
    {
        (byte[] Raw, string Label)[] cases =
        [
            ([0x03, 0x00, 0x01, 0x00], "鼠标左键"),
            ([0x03, 0x00, 0x04, 0x00], "鼠标中键"),
            ([0x03, 0x00, 0x10, 0x00], "鼠标侧键5 (前进)"),
            ([0x08, 0x00, 0x05, 0x00], "DPI +"),
            ([0x0A, 0x00, 0x00, 0x00], "DIY 键"),
            ([0x04, 0x00, 0x00, 0xCD], "播放/暂停"),
            ([0x02, 0x06, 0x01, 0x00], "Ctrl + C"),
            ([0x00, 0x00, 0x29, 0x00], "Esc"),
            ([0x01, 0x00, 0x00, 0x00], "禁用按键"),
        ];

        foreach (var (raw, label) in cases)
        {
            Assert.Equal(label, RapooAhubProtocol.DecodeButtonAction(raw));
            Assert.True(RapooAhubProtocol.TryEncodeButtonAction(label, out byte[] encoded), label);
            Assert.Equal(raw, encoded);
        }
    }

    [Fact]
    public void ModelLookupAndRegistryAndDriverLinks()
    {
        Assert.True(RapooAhubProtocol.IsRtModel(0x4B21));
        Assert.True(RapooAhubProtocol.IsRtModel(0x1B21));
        Assert.True(RapooAhubProtocol.IsRtModel(0x145A));
        Assert.True(RapooAhubProtocol.IsRtModel(0x4B20));
        Assert.True(RapooAhubProtocol.IsRtModel(0x1B20));
        Assert.False(RapooAhubProtocol.IsRtModel(0x4B09));

        Assert.True(RapooAhubProtocol.IsWiredPid(0x4B21));
        Assert.False(RapooAhubProtocol.IsWiredPid(0x1B21));
        Assert.False(RapooAhubProtocol.IsWiredPid(0x145A));

        Assert.True(DeviceRegistry.IsKnownTransportPair(0x24AE, 0x4B21, 0x24AE, 0x1B21));
        Assert.True(DeviceRegistry.IsKnownTransportPair(0x24AE, 0x4B21, 0x24AE, 0x145A));

        // 实机 24AE:145A 无线配对查询 (0xA5 0xA3 0x00 -> 0x4B21) 与主动查电 (0xA5 0xAA 0x01 -> 100%)
        Assert.Equal((ushort)0x4B21, RapooAhubProtocol.ParsePairedPidFromFirmwareAnswer(
            [0x01, 0x12, 0x00, 0x00, 0x00, 0x21, 0x4B, 0x14, 0x04, 0x01]));
        Assert.Equal((ushort)0x4B21, RapooAhubProtocol.ParsePairedPidFromFirmwareAnswer(
            [0x08, 0x01, 0x12, 0x00, 0x00, 0x00, 0x21, 0x4B, 0x14, 0x04, 0x01]));
        Assert.Equal((100, false), RapooAhubProtocol.ParseActiveBatteryAnswer([0x01, 0x01, 0x64, 0x00]));
        Assert.Equal((85, true), RapooAhubProtocol.ParseActiveBatteryAnswer([0x08, 0x01, 0x02, 0x55, 0x00]));

        // 无线 24AE:145A 实机 Report 0x07（batStatus=0, rfConnected=1, batPercent=100）
        var wirelessStatus = RapooAhubProtocol.ParseStatusReport(
            [0x07, 0x40, 0x01, 0x20, 0x03, 0x20, 0x03, 0x00, 0x64, 0x00, 0x04, 0x84, 0x00, 0x21, 0x4B, 0x13, 0x02, 0x05, 0xAF]);
        Assert.NotNull(wirelessStatus);
        Assert.Equal((100, false), RapooAhubProtocol.ExtractBatteryFromStatus(wirelessStatus!));
        Assert.Null(RapooAhubProtocol.ExtractBatteryFromStatus(wirelessStatus! with { RfConnected = false }));

        var device = new PeripheralDevice
        {
            Id = "rapoo:24AE-4B21",
            VendorId = 0x24AE,
            ProductId = 0x4B21,
            Name = "Rapoo VT2 RT MASTER V2",
            Kind = DeviceKind.Mouse,
            Provider = "OpenMouse",
        };
        Assert.Equal("https://hub.rapoo.cn/", VendorDriverCatalog.Resolve(device).Web?.Url);
    }
}
