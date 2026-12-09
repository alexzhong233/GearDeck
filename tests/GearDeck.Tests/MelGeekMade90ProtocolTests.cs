using GearDeck.Core.Models;
using GearDeck.Core.Providers;
using Xunit;

namespace GearDeck.Tests;

public class MelGeekMade90ProtocolTests
{
    [Fact]
    public void BuildReadKeymapRange_MatchesLiveCapturedCrcAndHeader()
    {
        // Live captured frame from made90-webhid-log.txt:
        // 02 83 04 00 01 00 3a 58 00 00 0b
        byte[] pkt = MelGeekMade90Protocol.BuildReadKeymapRange(0x00, 0x00, 0x0B);
        Assert.Equal(64, pkt.Length);
        Assert.Equal([0x02, 0x83, 0x04, 0x00, 0x01, 0x00, 0x3A, 0x58, 0x00, 0x00, 0x0B, 0x00], pkt[..12]);
    }

    [Fact]
    public void BuildWriteSingleKey_CodexA6_MatchesLiveCapturedFrame()
    {
        // Live captured frame:
        // 02 84 08 00 01 00 1c 8c 02 42 42 00 01 84 05
        var binding = MelGeekKeyBinding.FromCodex(0x05);
        byte[] pkt = MelGeekMade90Protocol.BuildWriteSingleKey(0x02, 0x42, binding);
        Assert.Equal([0x02, 0x84, 0x08, 0x00, 0x01, 0x00, 0x1C, 0x8C, 0x02, 0x42, 0x42, 0x00, 0x01, 0x84, 0x05, 0x00], pkt[..16]);
        Assert.Equal("A6", binding.FormatLabel());
    }

    [Fact]
    public void TryParseConfigFrame_ParsesCapturedBatteryPushAndDeviceStatus()
    {
        // Captured battery push: 08 08 13 00 01 00 36 d5 01 0a 4a 14 10 1c 3c 06 00 00 64 ...
        byte[] raw = new byte[64];
        byte[] prefix = [0x08, 0x08, 0x13, 0x00, 0x01, 0x00, 0x36, 0xD5, 0x01, 0x0A, 0x4A, 0x14, 0x10, 0x1C, 0x3C, 0x06, 0x00, 0x00, 0x64];
        Array.Copy(prefix, raw, prefix.Length);

        Assert.True(MelGeekMade90Protocol.TryParseConfigFrame(raw, out var frame));
        Assert.True(MelGeekMade90Protocol.TryParseAsyncBattery(frame, out int pct));
        Assert.Equal(0x4A, pct);
    }

    [Fact]
    public void BuildWriteLedAndOutframe_ProducesValidCrcFrames()
    {
        byte[] led = MelGeekMade90Protocol.BuildWriteLedMode(0x05, 0x00, 0xFF, 0x00, 0x4E, 0x2F);
        Assert.True(MelGeekMade90Protocol.TryParseConfigFrame(led, out var parsedLed));
        Assert.Equal(0x06, parsedLed.Module);
        Assert.Equal(0xA4, parsedLed.Command);
        Assert.Equal(new byte[] { 0x05, 0x00, 0xFF, 0x00, 0x4E, 0x2F, 0x00 }, parsedLed.Payload);

        byte[] outframe = MelGeekMade90Protocol.BuildWriteOutframeMode(0x00, 0x06);
        Assert.True(MelGeekMade90Protocol.TryParseConfigFrame(outframe, out var parsedOut));
        Assert.Equal(0x11, parsedOut.Module);
        Assert.Equal(0x84, parsedOut.Command);
        Assert.Equal(new byte[] { 0x00, 0x06 }, parsedOut.Payload);

        byte[] codexToggle = MelGeekMade90Protocol.BuildSetCodexMode(true);
        Assert.True(MelGeekMade90Protocol.TryParseConfigFrame(codexToggle, out var parsedToggle));
        Assert.Equal(0x01, parsedToggle.Module);
        Assert.Equal(0xAF, parsedToggle.Command);
        Assert.Equal(new byte[] { 0x00, 0x01 }, parsedToggle.Payload);
    }

    [Fact]
    public void CodexJsonRpc_ChunkingAndDeviceStatusParsing_Works()
    {
        var reports = MelGeekMade90Protocol.BuildCodexJsonRpcReports("{\"id\":1,\"method\":\"device.status\"}");
        Assert.Single(reports);
        Assert.Equal(64, reports[0].Length);
        Assert.Equal(0x06, reports[0][0]);
        Assert.Equal(0x02, reports[0][1]);

        string? chunk = MelGeekMade90Protocol.ExtractCodexJsonChunk(reports[0]);
        Assert.NotNull(chunk);
        Assert.Contains("device.status", chunk);

        bool parsed = MelGeekMade90Protocol.TryParseCodexDeviceStatus(
            "{\"result\":{\"version\":\"0.4.1-made90\",\"profile_index\":0,\"layer_index\":2,\"battery\":77,\"is_charging\":false},\"id\":1}",
            out int? bat, out bool chg, out string? ver);
        Assert.True(parsed);
        Assert.Equal(77, bat);
        Assert.False(chg);
        Assert.Equal("0.4.1-made90", ver);
    }

    [Fact]
    public void KeyboardLayoutCatalog_MelGeekMade90_HasExact97UniqueMatrixIndices()
    {
        var layout = KeyboardLayoutCatalog.MelGeekMade90;
        Assert.Equal(97, layout.Keys.Count);

        var indices = layout.Keys.Select(k => k.MatrixIndex).ToList();
        Assert.All(indices, i => Assert.NotNull(i));
        Assert.Equal(Enumerable.Range(0, 97), indices.Select(i => i!.Value).OrderBy(x => x));

        var resolved = KeyboardLayoutCatalog.ResolveDefaultLayout(new PeripheralDevice
        {
            Id = MelGeekMade90Provider.DeviceIdConstant,
            VendorId = MelGeekMade90Protocol.VendorId,
            ProductId = MelGeekMade90Protocol.ProductId,
            Name = "MelGeek MADE90 PW-2.4G",
            Kind = DeviceKind.Keyboard,
            Provider = MelGeekMade90Provider.ProviderName,
        });
        Assert.Equal(layout.LayoutId, resolved.LayoutId);
    }
}
