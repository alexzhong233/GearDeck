using GearDeck.Core.Hid;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using Xunit;

namespace GearDeck.Tests;

public class KeyboardStudioAndToolboxTests
{
    [Fact]
    public void KeyboardLayoutCatalog_ProvidesSixCompleteGenericLayoutsAndAccurateMagneticDetection()
    {
        var all = KeyboardLayoutCatalog.All;
        Assert.Equal(7, all.Count);
        Assert.Equal(97, KeyboardLayoutCatalog.MelGeekMade90.Keys.Count);
        Assert.Equal(101, KeyboardLayoutCatalog.Ansi98.Keys.Count);
        Assert.Equal("ansi_98", KeyboardLayoutCatalog.Ansi98.LayoutId);
        Assert.DoesNotContain("LEOBOG", KeyboardLayoutCatalog.Ansi98.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(KeyboardLayoutCatalog.Ansi98.LayoutId, KeyboardLayoutCatalog.GetById("leobog_hi98").LayoutId);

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
            foreach (var key in layout.Keys)
            {
                Assert.True(key.X >= 0, $"{layout.LayoutId}:{key.Id} X < 0");
                Assert.True(key.Y >= 0, $"{layout.LayoutId}:{key.Id} Y < 0");
                Assert.True(key.X + key.Width <= layout.CanvasWidth, $"{layout.LayoutId}:{key.Id} clipped right");
                Assert.True(key.Y + key.Height <= layout.CanvasHeight, $"{layout.LayoutId}:{key.Id} clipped bottom");
            }
        }

        var rogHfx = new PeripheralDevice { Id = "rog:1C7D:kb", VendorId = 0x0B05, ProductId = 0x1C7D, Name = "ROG 魔导士 Ace HFX 75", Kind = DeviceKind.Keyboard, Provider = "ROG" };
        Assert.Equal("ansi_75", KeyboardLayoutCatalog.ResolveDefaultLayout(rogHfx).LayoutId);
        Assert.True(KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(rogHfx));

        var wooting = new PeripheralDevice { Id = "wooting:31E3-1310", VendorId = 0x31E3, ProductId = 0x1310, Name = "Wooting 60HE+", Kind = DeviceKind.Keyboard, Provider = "VIA/QMK" };
        Assert.True(KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(wooting));

        var leobog = new PeripheralDevice { Id = "leobog:3554-FA09", VendorId = 0x3554, ProductId = 0xFA09, Name = "LEOBOG Hi98C Pro", Kind = DeviceKind.Keyboard, Provider = "LEOBOG" };
        Assert.Equal("ansi_98", KeyboardLayoutCatalog.ResolveDefaultLayout(leobog).LayoutId);
        Assert.False(KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(leobog));

        var rogMech = new PeripheralDevice { Id = "rog:1A85:kb", VendorId = 0x0B05, ProductId = 0x1A85, Name = "ROG Azoth", Kind = DeviceKind.Keyboard, Provider = "ROG" };
        Assert.False(KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(rogMech));

        var mouse = new PeripheralDevice { Id = "razer:00AA:mouse", VendorId = 0x1532, ProductId = 0x00AA, Name = "Razer Viper HE", Kind = DeviceKind.Mouse, Provider = "Razer" };
        Assert.False(KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(mouse));

        Assert.Null(KeyboardLayoutCatalog.SelectActiveKeyboard([mouse]));
        var sleepingKb = new PeripheralDevice { Id = "leobog:1", Name = "Sleeping KB", Kind = DeviceKind.Keyboard, Provider = "LEOBOG", Connected = true, IsSleeping = true };
        var offlineKb = new PeripheralDevice { Id = "rog:2", Name = "Offline KB", Kind = DeviceKind.Keyboard, Provider = "ROG", Connected = false, IsSleeping = false };
        var awakeKb = new PeripheralDevice { Id = "leobog:3", Name = "LEOBOG Hi98C Pro", Kind = DeviceKind.Keyboard, Provider = "LEOBOG", Connected = true, IsSleeping = false };
        Assert.Equal("leobog:3", KeyboardLayoutCatalog.SelectActiveKeyboard([mouse, offlineKb, sleepingKb, awakeKb])?.Id);
        Assert.Equal("leobog:1", KeyboardLayoutCatalog.SelectActiveKeyboard([mouse, offlineKb, sleepingKb])?.Id);
    }

    [Fact]
    public void MagneticRtCompiler_EnforcesPriorityAndCompilesDiffAndUsages()
    {
        var layout = KeyboardLayoutCatalog.Ansi75;
        var profile = MagneticRtCompiler.BuildPresetProfile("fps_strafe", "rog:1C7D:kb", layout);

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
        Assert.Contains((byte)0x1A, usages);
        Assert.Contains((byte)0x04, usages);
        Assert.DoesNotContain((byte)0x0D, usages);

        var updated = profile.Clone();
        updated.PerKeyOverrides["s"] = new MagneticKeyTuning { ActuationMm = 0.5, RapidTriggerEnabled = true };
        var diff = MagneticRtCompiler.CompileDiff(profile, updated, layout);
        Assert.Single(diff);
        Assert.Equal("s", diff[0].KeyId);
    }

    [Fact]
    public void ProfileShareCodec_RoundTripsUniversalMouseHeadsetControllerAndMagneticProfiles()
    {
        // 1. Universal Headset snapshot
        var headset = new PeripheralDevice { Id = "rog:1AFA:hs", Name = "ROG Delta II", Kind = DeviceKind.Headset, Provider = "ROG" };
        var hsCaps = new DeviceTuningCapabilities
        {
            DeviceId = headset.Id,
            IsOnline = true,
            SupportsSidetone = true,
            SidetoneEnabled = true,
            CurrentSidetoneLevel = 12,
            SupportsAncMode = true,
            CurrentAncMode = 2,
            SupportsEqualizer = true,
            EqualizerEnabled = true,
            CurrentEqPreset = 1,
            SupportsLighting = true,
            CurrentLightingMode = 3,
            CurrentLightingBrightness = 80,
            MaxLightingBrightness = 100,
        };

        var hsSnap = UniversalDeviceProfileSnapshot.CaptureFrom("Delta FPS Audio", headset, hsCaps, autoPowerSaveEnabled: true, powerSavePollingHz: 500, dimLightingOnLowBattery: true);
        string hsCode = ProfileShareCodec.EncodeUniversalDeviceProfile(hsSnap);
        Assert.StartsWith("GD1:", hsCode);

        bool okHs = ProfileShareCodec.TryDecodeUniversalDeviceProfile(hsCode, out var decodedHs, out string? errHs);
        Assert.True(okHs, errHs);
        Assert.NotNull(decodedHs);
        Assert.Equal(DeviceKind.Headset, decodedHs!.Kind);
        Assert.True(decodedHs.AutoPowerSaveEnabled);

        // Apply to a headset target that supports audio, verify mouse-only fields stay null
        var update = decodedHs.ToTuningUpdate(hsCaps);
        Assert.NotNull(update);
        Assert.Null(update!.Dpi);
        Assert.Equal((true, 12), update.Sidetone);
        Assert.Equal(2, update.AncMode);
        Assert.Equal((true, 1), update.Equalizer);
        Assert.Equal((3, 80), update.Lighting);

        // 2. Legacy Magnetic & Mouse ShareCodes still decode via universal decoder
        var mag = MagneticRtCompiler.BuildPresetProfile("apex_movement", "wooting:31E3-1230", KeyboardLayoutCatalog.Ansi60);
        string magCode = ProfileShareCodec.EncodeMagneticProfile(mag);
        Assert.True(ProfileShareCodec.TryDecodeUniversalDeviceProfile(magCode, out var decodedMag, out _));
        Assert.NotNull(decodedMag?.MagneticProfile);

        var mouse = new MouseHardwarePreset { Name = "CS2 800DPI 4K", DpiX = 800, DpiY = 800, PollingRateHz = 4000 };
        string mouseCode = ProfileShareCodec.EncodeMousePreset(mouse);
        Assert.True(ProfileShareCodec.TryDecodeUniversalDeviceProfile(mouseCode, out var decodedMouse, out _));
        Assert.Equal(800, decodedMouse?.HardwarePreset?.DpiX);

        Assert.False(ProfileShareCodec.TryDecode("GD1:not_valid_base64", out _, out _));
        Assert.False(ProfileShareCodec.TryDecodeMousePreset(magCode, out _, out _));
    }

    [Fact]
    public void PeripheralTestAnalyzers_MeasurePollingDoubleClickAndStrafeAccurately()
    {
        var pr = new PollingRateAnalyzer();
        PollingRateStats? last = null;
        for (int i = 0; i <= 150; i++)
            last = pr.RecordSample(i * 1.0);
        Assert.NotNull(last);
        Assert.InRange(last!.AverageHz, 950, 1050);
        Assert.True(last.JitterMs < 0.1);

        var dc = new DoubleClickAnalyzer(80.0);
        dc.RecordClick("LMB", 100);
        dc.RecordClick("LMB", 145);
        var stat = dc.RecordClick("LMB", 400);
        Assert.Equal(3, stat.TotalClicks);
        Assert.Equal(1, stat.SuspectedDoubleClicks);
        Assert.Equal(45.0, stat.MinIntervalMs);

        var cs = new CounterStrafeAnalyzer();
        cs.RecordKeyDownTracked("a", 1000);
        cs.RecordKeyUp("a", 1050);
        var gapSample = cs.RecordKeyDownTracked("d", 1060);
        Assert.NotNull(gapSample);
        Assert.False(gapSample!.IsOverlap);
        Assert.True(gapSample.IsPerfect);
        Assert.Equal(10.0, gapSample.SignedDeltaMs);

        cs.RecordKeyDownTracked("a", 1080);
        var overlapSample = cs.RecordKeyUp("d", 1110);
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
