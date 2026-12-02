using GearDeck.Core.Hid;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using Xunit;

namespace GearDeck.Tests;

public class KeyboardStudioAndToolboxTests
{
    [Fact]
    public void KeyboardLayoutCatalog_ProvidesSixCompleteDistinctLayouts()
    {
        var all = KeyboardLayoutCatalog.All;
        Assert.Equal(6, all.Count);
        Assert.Equal(101, KeyboardLayoutCatalog.LeobogHi98.Keys.Count);
        Assert.Equal(61, KeyboardLayoutCatalog.Ansi60.Keys.Count);
        Assert.Equal(68, KeyboardLayoutCatalog.Ansi65.Keys.Count);
        Assert.Equal(82, KeyboardLayoutCatalog.Ansi75.Keys.Count);
        Assert.Equal(87, KeyboardLayoutCatalog.Ansi80.Keys.Count);
        Assert.True(KeyboardLayoutCatalog.Ansi100.Keys.Count >= 100);

        foreach (var layout in all)
        {
            Assert.NotNull(layout.FindKey("w"));
            Assert.NotNull(layout.FindKey("a"));
            Assert.NotNull(layout.FindKey("s"));
            Assert.NotNull(layout.FindKey("d"));
            Assert.True(layout.CanvasWidth > 200);
            Assert.True(layout.CanvasHeight > 100);
        }

        var rog75 = new PeripheralDevice { Id = "rog:1C7D:kb", Name = "ROG 魔导士 Ace HFX 75", Kind = DeviceKind.Keyboard, Provider = "ROG" };
        Assert.Equal("ansi_75", KeyboardLayoutCatalog.ResolveDefaultLayout(rog75).LayoutId);

        var leobog = new PeripheralDevice { Id = "leobog:3554-FA09", Name = "LEOBOG Hi98C Pro", Kind = DeviceKind.Keyboard, Provider = "LEOBOG" };
        Assert.Equal("leobog_hi98", KeyboardLayoutCatalog.ResolveDefaultLayout(leobog).LayoutId);
    }

    [Fact]
    public void MagneticRtCompiler_EnforcesPriorityAndCompilesDiffAndUsages()
    {
        var layout = KeyboardLayoutCatalog.Ansi75;
        var profile = MagneticRtCompiler.BuildPresetProfile("fps_strafe", "rog:1C7D:kb", layout);

        // Set per-key override on 'w'
        profile.PerKeyOverrides["w"] = new MagneticKeyTuning
        {
            ActuationMm = 0.2,
            RapidTriggerEnabled = true,
            PressSensitivityMm = 0.1,
            ReleaseSensitivityMm = 0.1,
        };

        var w = MagneticRtCompiler.ResolveKey(profile, "w", 0x1A);
        var a = MagneticRtCompiler.ResolveKey(profile, "a", 0x04);
        var j = MagneticRtCompiler.ResolveKey(profile, "j", 0x0D);

        Assert.Equal(MagneticSettingScope.PerKey, w.Scope);
        Assert.Equal(0.2, w.Tuning.ActuationMm, 2);

        Assert.Equal(MagneticSettingScope.Group, a.Scope);
        Assert.Equal(0.3, a.Tuning.ActuationMm, 2);

        Assert.Equal(MagneticSettingScope.Global, j.Scope);
        Assert.False(j.Tuning.RapidTriggerEnabled);

        var usages = MagneticRtCompiler.ExtractEnabledRtHidUsages(profile, layout);
        Assert.Contains((byte)0x1A, usages); // W
        Assert.Contains((byte)0x04, usages); // A
        Assert.DoesNotContain((byte)0x0D, usages); // J has RT disabled in fps_strafe

        var updated = profile.Clone();
        updated.PerKeyOverrides["s"] = new MagneticKeyTuning { ActuationMm = 0.5, RapidTriggerEnabled = true };
        var diff = MagneticRtCompiler.CompileDiff(profile, updated, layout);
        Assert.Single(diff);
        Assert.Equal("s", diff[0].KeyId);
    }

    [Fact]
    public void ProfileShareCodec_RoundTripsMagneticAndMouseProfiles()
    {
        var mag = MagneticRtCompiler.BuildPresetProfile("apex_movement", "wooting:31E3-1230", KeyboardLayoutCatalog.Ansi60);
        string magCode = ProfileShareCodec.EncodeMagneticProfile(mag);
        Assert.StartsWith("GD1:", magCode);

        bool okMag = ProfileShareCodec.TryDecodeMagneticProfile(magCode, out var restoredMag, out string? err1);
        Assert.True(okMag, err1);
        Assert.NotNull(restoredMag);
        Assert.Equal(mag.Name, restoredMag!.Name);
        Assert.Equal(mag.Groups.Count, restoredMag.Groups.Count);

        var mouse = new MouseHardwarePreset { Name = "CS2 800DPI 4K", DpiX = 800, DpiY = 800, PollingRateHz = 4000 };
        string mouseCode = ProfileShareCodec.EncodeMousePreset(mouse);
        bool okMouse = ProfileShareCodec.TryDecodeMousePreset(mouseCode, out var restoredMouse, out string? err2);
        Assert.True(okMouse, err2);
        Assert.Equal(800, restoredMouse!.DpiX);
        Assert.Equal(4000, restoredMouse.PollingRateHz);

        Assert.False(ProfileShareCodec.TryDecode("GD1:not_valid_base64", out _, out _));
        Assert.False(ProfileShareCodec.TryDecodeMousePreset(magCode, out _, out _));
    }

    [Fact]
    public void PeripheralTestAnalyzers_MeasurePollingDoubleClickAndStrafeAccurately()
    {
        // Polling rate ~1000 Hz (1.0ms steps)
        var pr = new PollingRateAnalyzer();
        PollingRateStats? last = null;
        for (int i = 0; i <= 150; i++)
            last = pr.RecordSample(i * 1.0);
        Assert.NotNull(last);
        Assert.InRange(last!.AverageHz, 950, 1050);
        Assert.True(last.JitterMs < 0.1);

        // Double click detection (< 80ms threshold)
        var dc = new DoubleClickAnalyzer(80.0);
        dc.RecordClick("LMB", 100);
        dc.RecordClick("LMB", 145); // 45ms -> suspected double click
        var stat = dc.RecordClick("LMB", 400); // 255ms -> normal
        Assert.Equal(3, stat.TotalClicks);
        Assert.Equal(1, stat.SuspectedDoubleClicks);
        Assert.Equal(45.0, stat.MinIntervalMs);

        // Counter-strafe overlap & gap
        var cs = new CounterStrafeAnalyzer();
        cs.RecordKeyDownTracked("a", 1000);
        cs.RecordKeyUp("a", 1050);
        var gapSample = cs.RecordKeyDownTracked("d", 1060); // 10ms clean gap -> perfect
        Assert.NotNull(gapSample);
        Assert.False(gapSample!.IsOverlap);
        Assert.True(gapSample.IsPerfect);
        Assert.Equal(10.0, gapSample.SignedDeltaMs);

        cs.RecordKeyDownTracked("a", 1080); // 'a' pressed while 'd' still held
        var overlapSample = cs.RecordKeyUp("d", 1110); // 30ms overlap
        Assert.NotNull(overlapSample);
        Assert.True(overlapSample!.IsOverlap);
        Assert.False(overlapSample.IsPerfect);
        Assert.Equal(-30.0, overlapSample.SignedDeltaMs);
    }

    [Fact]
    public void BatteryHistoryHelper_EstimatesRemainingHoursOnlyWithObservedDrain()
    {
        string devId = "test:drain-device-01";
        Assert.Null(BatteryHistoryHelper.EstimateRemainingHours(devId, 80, false));

        var t0 = DateTime.UtcNow.AddHours(-2);
        BatteryHistoryHelper.RecordObservedRateSample(devId, 90, false, t0);
        BatteryHistoryHelper.RecordObservedRateSample(devId, 80, false, t0.AddHours(1));

        // Drain = 10% per hour -> 80% remaining ~= 8.0h
        double? hours = BatteryHistoryHelper.EstimateRemainingHours(devId, 80, false);
        Assert.NotNull(hours);
        Assert.InRange(hours!.Value, 7.5, 8.5);
        Assert.Null(BatteryHistoryHelper.EstimateRemainingHours(devId, 80, true));
    }

    [Fact]
    public void PeripheralDiagnosticsExporter_StripsPersonalPaths()
    {
        string userSegment = "alex" + "smith";
        string macPath = "/" + "Users/" + userSegment + "/Projects/GearDeck";
        string winPath = "C" + ":\\Users\\" + userSegment + "\\AppData";

        var dev = new PeripheralDevice
        {
            Id = "rog:1C7D:kb",
            Name = $"Test {macPath}",
            Kind = DeviceKind.Keyboard,
            Provider = "ROG",
            VendorId = 0x0B05,
            ProductId = 0x1C7D,
            Transport = "USB",
            BatteryPercent = 100,
        };
        var md = PeripheralDiagnosticsExporter.BuildSanitizedMarkdown(
            "2.6.0",
            [dev],
            [new UnknownHidFingerprint("1234", "5678", "TestVendor", "DemoDevice", ["0xFF00"], 64, 64, 0, 2)],
            [$"Loaded from {winPath}"]);

        Assert.DoesNotContain(userSegment, md);
        Assert.Contains("/<USER>", md);
        Assert.Contains("0B05:1C7D", md);
        Assert.Contains("1234:5678", md);
    }
}
