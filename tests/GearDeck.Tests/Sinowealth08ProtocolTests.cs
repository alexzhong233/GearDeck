using System.Text;
using GearDeck.Core.Models;
using GearDeck.Core.Providers;
using Xunit;

namespace GearDeck.Tests;

/// <summary>Sinowealth 0x08 双接口布局：实机 M800 抓包、PAW3370/PMW3325 DPI 与 0x05 防抖命令。</summary>
public class Sinowealth08ProtocolTests
{
    [Fact]
    public void ParseConfigCapabilities08_RealCapture_DecodesDpiStagesAndLighting()
    {
        byte[] cfg = BuildM800Capture();
        var caps = new DeviceTuningCapabilities { DeviceId = "sinowealth:258A-002E" };

        SinowealthProvider.ParseConfigCapabilities08(cfg, caps);

        Assert.True(caps.SupportsDpi);
        Assert.True(caps.SupportsDpiStagesWrite);
        Assert.Equal(19000, caps.MaxDpi);
        Assert.Equal(50, caps.DpiStep);
        Assert.Equal(125, caps.CurrentPollingRate);
        Assert.False(caps.SupportsIndependentXY);

        Assert.Equal(6, caps.DpiStages.Count);
        Assert.Equal(1, caps.ActiveDpiStage);
        Assert.Equal((400, 400), caps.DpiStages[0]);
        Assert.Equal((800, 800), caps.DpiStages[1]);
        Assert.Equal((1800, 1800), caps.DpiStages[2]);
        Assert.Equal((3200, 3200), caps.DpiStages[3]);
        Assert.Equal((4800, 4800), caps.DpiStages[4]);
        Assert.Equal((6400, 6400), caps.DpiStages[5]);
        Assert.Equal(800, caps.CurrentDpiX);
        Assert.Equal(800, caps.CurrentDpiY);

        Assert.True(caps.SupportsLighting);
        Assert.Equal(3, caps.CurrentLightingMode);
        Assert.Equal(60, caps.CurrentLightingBrightness);
        Assert.Equal(100, caps.MaxLightingBrightness);
        Assert.Equal(new[] { 0, 2, 3, 5 }, caps.SupportedLightingModes.Select(m => m.Code).ToArray());
    }

    [Fact]
    public void Dpi08_Paw3370AndPmw3325_UseProtocolFormulas()
    {
        Assert.Equal(400, SinowealthProvider.DecodeDpi08(SinowealthProvider.SensorPaw3370, 7));
        Assert.Equal(19000, SinowealthProvider.DecodeDpi08(SinowealthProvider.SensorPaw3370, 379));
        Assert.Equal(1000, SinowealthProvider.DecodeDpi08(SinowealthProvider.SensorPmw3325, 10));
        Assert.Equal(5000, SinowealthProvider.DecodeDpi08(SinowealthProvider.SensorPmw3325, 50));
        Assert.Equal(6000, SinowealthProvider.DecodeDpi08(SinowealthProvider.SensorPmw3325, 51));
        Assert.Equal(10000, SinowealthProvider.DecodeDpi08(SinowealthProvider.SensorPmw3325, 59));

        Assert.Equal((ushort)7, SinowealthProvider.EncodeDpi08(SinowealthProvider.SensorPaw3370, 400));
        Assert.Equal((ushort)379, SinowealthProvider.EncodeDpi08(SinowealthProvider.SensorPaw3370, 19000));
        Assert.Equal((ushort)59, SinowealthProvider.EncodeDpi08(SinowealthProvider.SensorPmw3325, 10000));
    }

    [Fact]
    public void Debounce05Capture_Decodes12Ms()
    {
        byte[] response = [0x05, 0x1A, 0x06, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.True(SinowealthProvider.TryParseDebounce05(response, out int ms));
        Assert.Equal(12, ms);

        byte[] invalid = [0x05, 0x1A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.False(SinowealthProvider.TryParseDebounce05(invalid, out _));
    }

    [Fact]
    public void FirmwareMentions1688_DetectsVancerGretxa()
    {
        Assert.True(SinowealthProvider.FirmwareMentions1688(Encoding.ASCII.GetBytes("VANCER 1688")));
        Assert.False(SinowealthProvider.FirmwareMentions1688(Encoding.ASCII.GetBytes("M800 1.02")));
    }

    [Fact]
    public void ApplyLighting08_WritesEffectAndBrightness_PreservesRgb()
    {
        byte[] cfg = BuildM800Capture();
        byte[] rgb = [cfg[SinowealthProvider.OffLedColor], cfg[SinowealthProvider.OffLedColor + 1], cfg[SinowealthProvider.OffLedColor + 2]];

        SinowealthProvider.ApplyLighting08(cfg, 5, 80);

        Assert.Equal(5, cfg[SinowealthProvider.OffLedEffect]);
        Assert.Equal(80, cfg[SinowealthProvider.OffLedBrightness]);
        Assert.Equal(rgb, cfg[SinowealthProvider.OffLedColor..(SinowealthProvider.OffLedColor + 3)]);
    }

    [Fact]
    public void ConfigAndButtonCommands_UsePlus10Offset()
    {
        Assert.Equal(0x21, SinowealthProvider.OffsetCommand08(0x11));
        Assert.Equal(0x22, SinowealthProvider.OffsetCommand08(0x12));
    }

    [Fact]
    public void IsWirelessOnlineResponse_AcceptsByte2AndByte3OnlineFlags()
    {
        Assert.True(SinowealthProvider.IsWirelessOnlineResponse([0x05, 0x80, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00]));
        Assert.True(SinowealthProvider.IsWirelessOnlineResponse([0x05, 0x80, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00]));
        Assert.False(SinowealthProvider.IsWirelessOnlineResponse([0x05, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]));
    }

    [Fact]
    public void ApplyWirelessSleepGuard_PreservesOnlineSinowealthWithoutBattery()
    {
        var online = new PeripheralDevice
        {
            Id = "sinowealth:258A-002F",
            Name = "Vancer Gretxa 惊雷鲨",
            Kind = DeviceKind.Mouse,
            Provider = SinowealthProvider.ProviderName,
            Connected = true,
            IsSleeping = false,
            Transport = "2.4G",
            BatteryPercent = null,
        };
        var sleeping = new PeripheralDevice
        {
            Id = "sinowealth:258A-002F",
            Name = "Vancer Gretxa 惊雷鲨",
            Kind = DeviceKind.Mouse,
            Provider = SinowealthProvider.ProviderName,
            Connected = true,
            IsSleeping = true,
            Transport = "2.4G",
            BatteryPercent = null,
        };

        GearDeck.Core.DeviceManager.ApplyWirelessSleepGuard([online, sleeping]);

        Assert.False(online.IsSleeping);
        Assert.True(sleeping.IsSleeping);
    }

    [Fact]
    public void PrepareConfigWriteHeader08_SetsReportIdResolvedCmdAndPayloadLength()
    {
        var buf = new byte[SinowealthProvider.ConfigReportSize];
        SinowealthProvider.PrepareConfigWriteHeader08(buf, 0x11, isWireless: true);
        Assert.Equal(0x08, buf[0]);
        Assert.Equal(0x21, buf[1]);
        Assert.Equal(146, buf[3]);

        SinowealthProvider.PrepareConfigWriteHeader08(buf, 0x11, isWireless: false);
        Assert.Equal(0x08, buf[0]);
        Assert.Equal(0x11, buf[1]);
        Assert.Equal(146, buf[3]);
    }

    [Fact]
    public void Battery05Capture_ParsesValidLevelAndRejectsNonBatteryReplies()
    {
        Assert.True(SinowealthProvider.TryParseBattery05([0x05, 0x90, 0x11, 0x5C, 0, 0, 0, 0], out int pct));
        Assert.Equal(92, pct);

        Assert.False(SinowealthProvider.TryParseBattery05([0x05, 0x90, 0x10, 0x01, 0, 0, 0, 0], out _));
        Assert.False(SinowealthProvider.TryParseBattery05([0x05, 0x90, 0x11, 0x65, 0, 0, 0, 0], out _));
    }

    [Fact]
    public void VendorDriverCatalog_ResolvesVancerGretxaOfficialDriverUrl()
    {
        var dev = new PeripheralDevice
        {
            Id = "sinowealth:258A-002F",
            VendorId = 0x258A,
            ProductId = 0x002F,
            Name = "Vancer Gretxa 惊雷鲨",
            Kind = DeviceKind.Mouse,
            Provider = SinowealthProvider.ProviderName,
            Transport = "2.4G",
        };
        var links = GearDeck.Core.Services.VendorDriverCatalog.Resolve(dev);
        Assert.Equal("https://www.vancer.gg/serano_portfolio/drivers-downloads/", links.Web?.Url);
    }

    private static byte[] BuildM800Capture()
    {
        // 实机包：08-11-00-00-00-00-00-00-64-14-01-26-00-07-00-0F-00-23-00-3F-00-5F-00-7F-00...
        var cfg = new byte[SinowealthProvider.ConfigReportSize];
        Convert.FromHexString("0811000000000000641401260007000F0023003F005F007F00").CopyTo(cfg, 0);
        cfg[SinowealthProvider.OffLedEffect] = 3;
        cfg[SinowealthProvider.OffLedBrightness] = 60;
        cfg[SinowealthProvider.OffLedColor] = 0x11;
        cfg[SinowealthProvider.OffLedColor + 1] = 0x22;
        cfg[SinowealthProvider.OffLedColor + 2] = 0x33;
        return cfg;
    }
}
