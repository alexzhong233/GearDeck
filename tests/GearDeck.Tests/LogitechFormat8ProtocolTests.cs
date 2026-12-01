using System.Text;
using GearDeck.Core.Providers;
using Xunit;

namespace GearDeck.Tests;

/// <summary>基于 PRO X3 实机抓取的 0x8100 Format 8 (255B 扇区) 样本。</summary>
public class LogitechFormat8ProtocolTests
{
    private const string DefaultProfileName = "PROFILE_NAME_DEFAULT";

    /// <summary>构造带合法 CRC 的实机 Format 8 配置扇区样本。</summary>
    private static byte[] BuildFormat8Sector()
    {
        var sector = new byte[255];
        sector[0] = 0x01; // memory model
        sector[1] = 0x08; // profile format 8
        sector[2] = 0x00; // active DPI stage

        int[] dpi = [800, 1200, 1600, 2400, 3200];
        for (int i = 0; i < dpi.Length; i++)
        {
            int at = 0x04 + i * 5;
            sector[at] = (byte)dpi[i];
            sector[at + 1] = (byte)(dpi[i] >> 8);
            sector[at + 2] = (byte)dpi[i];
            sector[at + 3] = (byte)(dpi[i] >> 8);
            sector[at + 4] = 0x02; // LOD = 中
        }

        byte[] hits = [14, 11, 14, 14, 11, 14]; // [0x26..0x2B] HITS/佩戴检测保留区
        hits.CopyTo(sector, 0x26);

        sector[0x2C] = 60;         // PowerSave = 60s
        sector[0x2E] = 0x2C;       // DeepSleep = 300s (0x012C)
        sector[0x2F] = 0x01;

        uint[] buttons = [0x80010001u, 0x80010002u, 0x80010004u, 0x80010008u, 0x80010010u];
        for (int i = 0; i < buttons.Length; i++)
            WriteBe32(sector, 0x30 + i * 4, buttons[i]);

        for (int i = 0; i < 5; i++) // [0x70..0x83] G-Shift 保留区
            WriteBe32(sector, 0x70 + i * 4, i % 2 == 0 ? 0x80040001u : 0x80040002u);

        Encoding.Unicode.GetBytes(DefaultProfileName).CopyTo(sector, 0xA0);

        ushort crc = LogitechOnboardMacroProtocol.CrcCcitt(sector.AsSpan(0, 253));
        sector[253] = (byte)(crc >> 8);
        sector[254] = (byte)(crc & 0xFF);
        return sector;
    }

    private static void WriteBe32(byte[] sector, int at, uint value)
    {
        sector[at] = (byte)(value >> 24);
        sector[at + 1] = (byte)(value >> 16);
        sector[at + 2] = (byte)(value >> 8);
        sector[at + 3] = (byte)value;
    }

    private static uint ReadBe32(byte[] sector, int at)
        => ((uint)sector[at] << 24) | ((uint)sector[at + 1] << 16)
         | ((uint)sector[at + 2] << 8) | sector[at + 3];

    [Fact]
    public void ParseDescriptor_IdentifiesFormat8_SeparatelyFromClassic()
    {
        var descriptor = LogitechOnboardMacroProtocol.ParseDescriptor(
            [0x01, 0x08, 0x01, 0x05, 0x01, 0x05, 0x10, 0x00, 0xFF]);

        Assert.NotNull(descriptor);
        Assert.Equal(0x01, descriptor!.Value.MemoryModelId);
        Assert.Equal(0x08, descriptor.Value.ProfileFormatId);
        Assert.Equal(0x01, descriptor.Value.MacroFormatId);
        Assert.Equal(5, descriptor.Value.ProfileCount);
        Assert.Equal(5, descriptor.Value.ButtonCount);
        Assert.Equal(255, descriptor.Value.SectorSize);

        Assert.True(LogitechOnboardMacroProtocol.IsSupportedFormat8Layout(descriptor.Value));
        Assert.True(LogitechOnboardMacroProtocol.IsSupportedMacroLayout(descriptor.Value));
        Assert.False(LogitechOnboardMacroProtocol.IsSupportedClassicMacroLayout(descriptor.Value));
    }

    [Fact]
    public void ParseFormat8Profile_ExtractsDpiStagesSleepButtonsAndName()
    {
        var sector = BuildFormat8Sector();
        Assert.True(LogitechOnboardMacroProtocol.VerifySectorCrc(sector));

        var profile = LogitechOnboardMacroProtocol.ParseFormat8Profile(sector);
        Assert.NotNull(profile);
        var data = profile!.Value;

        Assert.Equal(0, data.ActiveDpiStage);
        Assert.Equal(5, data.DpiStages.Count);
        Assert.Equal(
            new[] { (800, 800, (byte)2), (1200, 1200, (byte)2), (1600, 1600, (byte)2), (2400, 2400, (byte)2), (3200, 3200, (byte)2) },
            data.DpiStages);
        Assert.Equal(60, data.PowerSaveSeconds);
        Assert.Equal(300, data.DeepSleepSeconds);
        Assert.Equal(new uint[] { 0x80010001u, 0x80010002u, 0x80010004u, 0x80010008u, 0x80010010u }, data.ButtonCodes);
        Assert.Equal(DefaultProfileName, data.ProfileName);

        sector[0] ^= 0xFF; // 破坏参与 CRC 的数据
        Assert.Null(LogitechOnboardMacroProtocol.ParseFormat8Profile(sector));
    }

    [Fact]
    public void TryPatchFormat8Profile_PreservesHitsAndGShiftAndRecomputesCrc()
    {
        var sector = BuildFormat8Sector();
        byte[] hits = sector[0x26..0x2C];
        byte[] gShift = sector[0x70..0x84];

        Assert.True(LogitechOnboardMacroProtocol.TryPatchFormat8Profile(
            sector,
            activeDpiStage: 2,
            dpiStages: new[] { (800, 800), (1400, 1400) },
            deepSleepSeconds: 600,
            buttonPatch: (3, 0x80040000u)));
        Assert.True(LogitechOnboardMacroProtocol.VerifySectorCrc(sector));

        var data = LogitechOnboardMacroProtocol.ParseFormat8Profile(sector)!.Value;
        Assert.Equal(2, data.ActiveDpiStage);
        Assert.Equal((1400, 1400, (byte)2), data.DpiStages[1]);
        Assert.Equal(600, data.DeepSleepSeconds);
        Assert.Equal(0x80040000u, data.ButtonCodes[3]);

        Assert.Equal(hits, sector[0x26..0x2C]);
        Assert.Equal(gShift, sector[0x70..0x84]);

        Assert.Equal((800, 800, (byte)2), data.DpiStages[0]);
        Assert.Equal(60, data.PowerSaveSeconds);
        Assert.Equal(DefaultProfileName, data.ProfileName);
    }

    [Fact]
    public void TryPatchProfileButtonWithMacro_Supports255ByteFormat8()
    {
        var sector = BuildFormat8Sector();
        Assert.Equal(255, sector.Length);

        Assert.True(LogitechOnboardMacroProtocol.TryPatchProfileButtonWithMacro(
            sector, 3, 0x06, 0x00, profileFormatId: 8));

        Assert.Equal([0x00, 0x06, 0x00, 0x00], sector[0x3C..0x40]);
        Assert.Equal("板载宏 (扇区 6)", LogitechOnboardMacroProtocol.FormatKeyAction(ReadBe32(sector, 0x3C)));
        Assert.True(LogitechOnboardMacroProtocol.VerifySectorCrc(sector));
    }

    [Fact]
    public void ParseDpiRangeList_ParsesZeroPaddedSegmentedSteps()
    {
        // 实机 0x2202 fn=2：4B 前导零 + 100/200/500 分段步进点，最后 0xE005 表示 step=5
        byte[] data =
            [0x00, 0x00, 0x00, 0x00, 0x64, 0xE0, 0x01, 0x00, 0xC8, 0xE0, 0x02, 0x01, 0xF4, 0xE0, 0x05, 0x03];

        var range = LogitechProvider.ParseDpiRangeList(data, startOffset: 2);
        Assert.NotNull(range);
        Assert.Equal(100, range!.Value.Min);
        Assert.Equal(500, range.Value.Max);
        Assert.Equal(5, range.Value.Step);
    }
}
