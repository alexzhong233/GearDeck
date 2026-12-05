using GearDeck.Core.Models;
using GearDeck.Core.Providers;
using Xunit;

public class Keychron8kProtocolTests
{
    [Fact]
    public void FrameLayout_UsesB3B5ReportIdsAndFull64ByteBuffer()
    {
        var baseQuery = Keychron8kProtocol.BuildBaseQuery();
        Assert.Equal(64, baseQuery.Length);
        Assert.Equal(Keychron8kProtocol.ReportIdB3, baseQuery[0]);
        Assert.Equal(Keychron8kProtocol.CmdB3Base, baseQuery[1]);
        Assert.All(baseQuery.AsSpan(2).ToArray(), b => Assert.Equal(0, b));

        foreach (var query in new[]
                 {
                     Keychron8kProtocol.BuildInfoQuery(),
                     Keychron8kProtocol.BuildPairedListQuery(),
                     Keychron8kProtocol.BuildPollingQuery(),
                     Keychron8kProtocol.BuildDockLightQuery(),
                     Keychron8kProtocol.BuildChargeLedQuery(),
                 })
        {
            Assert.Equal(64, query.Length);
            Assert.Equal(Keychron8kProtocol.ReportIdB5, query[0]);
        }

        var sensor = Keychron8kProtocol.BuildSensorFrame(
            wave: true, line: false, motion: true, scrollInverted: false,
            fps20k: true, lodLevelSupport: false, lod: 1, lodLevel: 0);
        Assert.Equal(64, sensor.Length);
        Assert.Equal(Keychron8kProtocol.CmdB5Sensor, sensor[1]);
        Assert.All(sensor.AsSpan(13).ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void ParseInfo_LiveCapture()
    {
        // 实机抓包：B6 02 | version=0x0512, workMode=3, feature 21 22 23 00 25 26
        var rx = FromCapture("B60212050000000000000300212223002526");
        var info = Keychron8kProtocol.ParseInfo(rx);

        Assert.NotNull(info);
        Assert.Equal(0x0512, info!.Version);
        Assert.Equal(3, info.WorkMode);
        Assert.Equal(0x21, info.Feature1);
        Assert.Equal(0x22, info.Feature2);
        Assert.Equal(0x23, info.Feature3);
        Assert.Equal(0x25, info.Feature4);
        Assert.Equal(0x26, info.Feature5);
        Assert.Null(Keychron8kProtocol.ParseInfo(FromCapture("B6E40002")));
    }

    [Fact]
    public void ParsePairedList_TurboLinkDock()
    {
        // 实机抓包：底座配对表，两条 5B 记录（在线 0xD09D / 休眠 0xD05A）
        var rx = FromCapture("B6030234349DD00134345AD000");
        var paired = Keychron8kProtocol.ParsePairedList(rx);

        Assert.Equal(2, paired.Count);
        Assert.Equal(0x3434, paired[0].Vid);
        Assert.Equal(0xD09D, paired[0].Pid);
        Assert.True(paired[0].Online);
        Assert.Equal(0xD05A, paired[1].Pid);
        Assert.False(paired[1].Online);
    }

    [Fact]
    public void ParseBase_LiveCapture_AllOffsets()
    {
        // 实机抓包：profile=2, dpiStage=3, pollIdx=5, sys=0x1E, dpiCount=4,
        // debounce=8, sleep=10min, battery=76%+charging, maxDpi=26000, step=50,
        // pollCount=5, profileCount=4, fps20k, angle=-5, lodLevel=3/lodCount=4
        var rx = Capture(Keychron8kProtocol.ReportIdB4, Keychron8kProtocol.CmdB3Base,
            (2, 2), (3, 0x53), (16, 0x1E), (17, 4), (18, 8), (19, 10),
            (20, 0xCC), (41, 0x90), (42, 0x65), (43, 50),
            (50, 5), (51, 4), (53, 1), (56, 0xFB), (62, 0x43));

        var b = Keychron8kProtocol.ParseBase(rx);
        Assert.NotNull(b);
        Assert.Equal(2, b!.Profile);
        Assert.Equal(4, b.ProfileCount);
        Assert.Equal(3, b.DpiStage);
        Assert.Equal(4, b.DpiCount);
        Assert.Equal(26000, b.MaxDpi);
        Assert.Equal(50, b.DpiStep);
        Assert.Equal(5, b.PollIndex);
        Assert.Equal(5, b.PollCount);
        Assert.Equal(2, b.SysLod);
        Assert.True(b.SysWave);
        Assert.True(b.SysLine);
        Assert.True(b.SysMotion);
        Assert.Equal(8, b.DebounceMs);
        Assert.Equal(10, b.SleepMinutes);
        Assert.Equal(76, b.BatteryRaw);
        Assert.True(b.Charging);
        Assert.True(b.Fps20k);
        Assert.Equal(-5, b.Angle);
        Assert.Equal(3, b.LodLevel);
        Assert.Equal(4, b.LodCount);

        Assert.Equal(BatteryState.Charging,
            Keychron8kProtocol.ToBatteryState(
                Keychron8kProtocol.NormalizeBattery(b.BatteryRaw), b.Charging));
    }

    [Fact]
    public void Dpi_ParseAndWrite_ReplicatesStagesAndMask()
    {
        // 实机抓包：3 档 800 / 1600 / 3200，enableMask=0x07，levels=0,1,2
        var rx = Capture(Keychron8kProtocol.ReportIdB4, Keychron8kProtocol.CmdB3DpiGet,
            (2, 0), (3, 1), (4, 2), (5, 3),
            (6, 0x20), (7, 0x03), (8, 0x40), (9, 0x06), (10, 0x80), (11, 0x0C),
            (22, 0x20), (23, 0x03), (24, 0x40), (25, 0x06), (26, 0x80), (27, 0x0C),
            (38, 0x07));

        var dpi = Keychron8kProtocol.ParseDpi(rx);
        Assert.NotNull(dpi);
        Assert.Equal(3, dpi!.Count);
        Assert.Equal(new byte[] { 0, 1, 2 }, dpi.Levels);
        Assert.Equal(0x07, dpi.EnableMask);
        Assert.Equal(new[] { (800, 800), (1600, 1600), (3200, 3200) }, dpi.Stages);

        var write = Keychron8kProtocol.BuildDpiSetFrame(
            3, new[] { (400, 400), (800, 800), (1600, 1600) }, 0x07, dpi.Levels);
        Assert.Equal(Keychron8kProtocol.ReportIdB3, write[0]);
        Assert.Equal(Keychron8kProtocol.CmdB3DpiSet, write[1]);
        Assert.Equal(new byte[] { 0, 1, 2 }, write[2..5]);
        Assert.Equal(3, write[5]);
        Assert.Equal(400, write[6] | (write[7] << 8));
        Assert.Equal(800, write[8] | (write[9] << 8));
        Assert.Equal(1600, write[10] | (write[11] << 8));
        Assert.Equal(400, write[22] | (write[23] << 8));
        Assert.Equal(800, write[24] | (write[25] << 8));
        Assert.Equal(1600, write[26] | (write[27] << 8));
        Assert.Equal(0x07, write[38]);
    }

    [Fact]
    public void Dpi_FiveStages_IndependentXY_PreservesLevelsAndMask()
    {
        // V6 独立 X/Y 5 档：X 表 6..22、Y 表 22..38（各 8 槽位），count=5
        var stages = new List<(int X, int Y)>
        {
            (400, 400), (800, 1600), (1600, 3200), (3200, 6400), (6400, 12800),
        };
        var write = Keychron8kProtocol.BuildDpiSetFrame(5, stages, 0x1F, [1, 2, 3]);
        Assert.Equal(5, write[5]);
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(stages[i].X, write[6 + i * 2] | (write[7 + i * 2] << 8));
            Assert.Equal(stages[i].Y, write[22 + i * 2] | (write[23 + i * 2] << 8));
        }
        Assert.Equal(0x1F, write[38]);
        Assert.Equal(0, write[16] | (write[17] << 8)); // 未使用槽位保持 0
        Assert.Equal(0, write[32] | (write[33] << 8));
    }

    [Fact]
    public void Polling_ParseSeparateTables_AndWriteWithFallback()
    {
        // 实机抓包：wiredIdx=3(2000Hz), wirelessIdx=5(8000Hz)
        var rx = Capture(Keychron8kProtocol.ReportIdB6, Keychron8kProtocol.CmdB5PollingGet,
            (2, 3), (3, 5), (4, 5), (5, 6),
            (6, 0), (7, 1), (8, 2), (9, 3), (10, 4), (11, 6),
            (12, 0), (13, 1), (14, 2), (15, 3), (16, 5), (17, 6));

        var cfg = Keychron8kProtocol.ParsePolling(rx);
        Assert.NotNull(cfg);
        Assert.Equal(3, cfg!.WiredIndex);
        Assert.Equal(5, cfg.WirelessIndex);
        Assert.Equal(5, cfg.WiredCount);
        Assert.Equal(6, cfg.WirelessCount);
        Assert.Equal(new[] { 125, 500, 1000, 2000, 4000 },
            Keychron8kProtocol.DecodePollingTable(cfg.WiredTable, cfg.WiredCount));
        Assert.Equal(new[] { 125, 500, 1000, 2000, 8000, 250 },
            Keychron8kProtocol.DecodePollingTable(cfg.WirelessTable, cfg.WirelessCount));

        Assert.Equal(2000, Keychron8kProtocol.PollingCodeToHz(3));
        Assert.Equal(250, Keychron8kProtocol.PollingCodeToHz(6));
        Assert.Equal((byte)6, Keychron8kProtocol.HzToPollingCode(250));

        var set = Keychron8kProtocol.BuildPollingSetFrame(2, 5);
        Assert.Equal(Keychron8kProtocol.ReportIdB5, set[0]);
        Assert.Equal(Keychron8kProtocol.CmdB5PollingSet, set[1]);
        Assert.Equal(2, set[2]);
        Assert.Equal(5, set[3]);

        var fallback = Keychron8kProtocol.BuildPollingSetFrame(2, 5, fallback: true);
        Assert.Equal(Keychron8kProtocol.CmdB5PollingFallback, fallback[1]);
    }

    [Fact]
    public void AnalogSwitch_ParseBothEntries_MapsLevelsTruthfully()
    {
        // 实机抓包：左键 index=0（光学 0x11, press=30, RT=15），右键 index=2（磁轴 0x02, press=45, RT=20）
        var rx = BuildAnalogCapture();
        var analog = Keychron8kProtocol.ParseAnalog(rx);

        Assert.NotNull(analog);
        Assert.Equal(2, analog!.Count);

        var left = analog.Find(0);
        Assert.NotNull(left);
        Assert.Equal(120, left!.DeadBand);
        Assert.Equal(80, left.PercentPoint);
        Assert.Equal(100, left.PercentValue);
        Assert.Equal(300, left.ScaleValue);
        Assert.Equal(1, left.TriggerMode);
        Assert.True(left.RapidTriggerEnabled);
        Assert.Equal(30, left.PressRaw);
        Assert.Equal(20, left.ReleaseRaw);
        Assert.Equal(5, left.ActuationLevel);
        Assert.Equal(3, left.RapidTriggerLevel);

        var right = analog.Find(2);
        Assert.NotNull(right);
        Assert.Equal(2, right!.TriggerMode);
        Assert.False(right.RapidTriggerEnabled);
        Assert.Equal(8, right.ActuationLevel);
        Assert.Equal(4, right.RapidTriggerLevel);

        var cfg = right.ToButtonConfig(1);
        Assert.Equal(8, cfg.Actuation);
        Assert.Equal(4, cfg.RapidTrigger);
        Assert.False(cfg.HapticsEnabled);
        Assert.Equal(0, cfg.Haptics);
    }

    [Fact]
    public void AnalogSwitch_WritePreservesRawEntryAndClampsRt()
    {
        var analog = Keychron8kProtocol.ParseAnalog(BuildAnalogCapture())!;
        var left = analog.Find(0)!;

        var updated = Keychron8kProtocol.UpdateAnalogEntry(
            left.Raw,
            actuationLevel: 7,
            rapidTriggerLevel: 4,
            rapidTriggerEnabled: true,
            triggerMode: 2);

        Assert.Equal(22, updated.Length);
        Assert.Equal(0, updated[0]);
        Assert.Equal(120, updated[1] | (updated[2] << 8));   // deadBand 原样
        Assert.Equal(80, updated[3] | (updated[4] << 8));    // percentPoint 原样
        Assert.Equal(40, updated[5] | (updated[6] << 8));    // press 7 -> 40
        Assert.Equal(30, updated[7] | (updated[8] << 8));    // release=max(5,40-10)
        Assert.Equal(100, updated[9]);                        // percentValue 原样
        Assert.Equal(300, updated[10] | (updated[11] << 8));  // scaleValue 原样
        Assert.Equal(0x12, updated[12]);                      // RT on + 磁轴
        Assert.Equal(20, updated[13] | (updated[14] << 8));   // RT 4 -> 20
        Assert.Equal(20, updated[15] | (updated[16] << 8));   // RT release 对称写入 20
        Assert.Equal(0xAA, updated[17]);                      // 保留区原样
        Assert.Equal(0xBB, updated[18]);

        // 按压 0.65mm 时，RT 只能压到 0.05mm。
        var clamped = Keychron8kProtocol.UpdateAnalogEntry(
            left.Raw, actuationLevel: 12, rapidTriggerLevel: 11,
            rapidTriggerEnabled: true, triggerMode: 1);
        Assert.Equal(65, clamped[5] | (clamped[6] << 8));
        Assert.Equal(55, clamped[7] | (clamped[8] << 8));
        Assert.Equal(5, clamped[13] | (clamped[14] << 8));
        Assert.Equal(5, clamped[15] | (clamped[16] << 8));
        Assert.Equal(0x11, clamped[12]);

        var write = Keychron8kProtocol.BuildAnalogSetFrame([updated, analog.Find(2)!.Raw]);
        Assert.Equal(Keychron8kProtocol.ReportIdB3, write[0]);
        Assert.Equal(Keychron8kProtocol.CmdB3AnalogSet, write[1]);
        Assert.Equal(2, write[2]);
        Assert.Equal(updated, write[3..25]);
        Assert.Equal(analog.Find(2)!.Raw, write[25..47]);
    }

    [Fact]
    public void SensorAndAngleFrames_RespectInvertedFlagSemantics()
    {
        // wave/line/motion: 1=ON, 2=OFF；fps20k: 2=ON, 1=OFF；scroll: 2=反向。
        var frame = Keychron8kProtocol.BuildSensorFrame(
            wave: true, line: false, motion: true, scrollInverted: false,
            fps20k: true, lodLevelSupport: true, lod: 2, lodLevel: 3);

        Assert.Equal(Keychron8kProtocol.ReportIdB5, frame[0]);
        Assert.Equal(Keychron8kProtocol.CmdB5Sensor, frame[1]);
        Assert.Equal(0, frame[2]);   // 有显式 LOD 档位时旧字段写 0
        Assert.Equal(1, frame[3]);   // wave ON
        Assert.Equal(2, frame[4]);   // line OFF
        Assert.Equal(1, frame[5]);   // motion ON
        Assert.Equal(1, frame[7]);   // scroll 正向
        Assert.Equal(2, frame[9]);   // fps20k ON（与上面相反）
        Assert.Equal(3, frame[12]);

        var legacy = Keychron8kProtocol.BuildSensorFrame(
            wave: false, line: false, motion: false, scrollInverted: true,
            fps20k: false, lodLevelSupport: false, lod: 2, lodLevel: 0);
        Assert.Equal(2, legacy[2]);  // 旧 LOD
        Assert.Equal(2, legacy[3]);
        Assert.Equal(2, legacy[4]);
        Assert.Equal(2, legacy[5]);
        Assert.Equal(2, legacy[7]);  // scroll 反向
        Assert.Equal(1, legacy[9]);
        Assert.Equal(0, legacy[12]);

        var angle = Keychron8kProtocol.BuildAngleFrame(-5);
        Assert.Equal(Keychron8kProtocol.CmdB5Sensor, angle[1]);
        Assert.Equal(2, angle[10]);
        Assert.Equal(0xFB, angle[11]);
        Assert.Equal(0xFF, angle[12]);

        var zero = Keychron8kProtocol.BuildAngleFrame(0);
        Assert.Equal(0, zero[10]);
        Assert.Equal(0, zero[11]);
        Assert.Equal(0xFF, zero[12]);

        // 11 档 LOD（1-based）：0.7mm 起每档 +0.1mm（1..11 -> 0.7..1.7 mm）
        Assert.Equal("0.7 mm", Keychron8kProtocol.LodLevelLabel(1));
        Assert.Equal("1.0 mm", Keychron8kProtocol.LodLevelLabel(4));
        Assert.Equal("1.7 mm", Keychron8kProtocol.LodLevelLabel(11));
    }

    [Fact]
    public void SleepDebounceAndProfileFrames_MatchSpec()
    {
        var never = Keychron8kProtocol.BuildSleepFrame(255);
        Assert.Equal(Keychron8kProtocol.ReportIdB5, never[0]);
        Assert.Equal(Keychron8kProtocol.CmdB5Sleep, never[1]);
        Assert.Equal(1, never[2]);
        Assert.Equal(255, never[3]);

        Assert.Equal(30, Keychron8kProtocol.BuildSleepFrame(30)[3]);
        Assert.Equal(1, Keychron8kProtocol.BuildSleepFrame(0)[3]);       // 下限 1 分钟
        Assert.Equal(240, Keychron8kProtocol.BuildSleepFrame(241)[3]);   // 上限 240 分钟

        var debounce = Keychron8kProtocol.BuildDebounceFrame(12);
        Assert.Equal(Keychron8kProtocol.CmdB5Debounce, debounce[1]);
        Assert.Equal(12, debounce[2]);
        Assert.Equal(20, Keychron8kProtocol.BuildDebounceFrame(25)[2]);  // 防抖 0-20ms

        var profile = Keychron8kProtocol.BuildProfileFrame(3);
        Assert.Equal(Keychron8kProtocol.CmdB5Profile, profile[1]);
        Assert.Equal(3, profile[2]);
        Assert.Equal(0, Keychron8kProtocol.BuildProfileFrame(-1)[2]);    // 配置槽 0-4
        Assert.Equal(4, Keychron8kProtocol.BuildProfileFrame(9)[2]);
    }

    [Fact]
    public void DockLightAndChargeLed_ParseAndWrite()
    {
        // 实机抓包：B6-20-00-01-03-03-FF-99-FF-00-00 -> mode=rx[5]=3, brightness=0xFF, speed=0x99, RGB=FF,00,00
        var full = Keychron8kProtocol.ParseDockLightFull(
            FromCapture("B62000010303FF99FF0000"));
        Assert.NotNull(full);
        Assert.Equal(3, full!.Mode);
        Assert.Equal(0xFF, full.Brightness);
        Assert.Equal(0x99, full.Speed);
        Assert.Equal(0xFF, full.R);
        Assert.Equal(0x00, full.G);
        Assert.Equal(0x00, full.B);

        Assert.Equal(2, Keychron8kProtocol.ParseDockLight(
            Capture(Keychron8kProtocol.ReportIdB6, Keychron8kProtocol.CmdB5DockLightGet, (5, 2))));
        Assert.Null(Keychron8kProtocol.ParseDockLight(
            Capture(Keychron8kProtocol.ReportIdB6, Keychron8kProtocol.CmdB5DockLightGet, (5, 9))));

        var light = Keychron8kProtocol.BuildDockLightSetFrame(2, 0xCC, 0x88, 0x11, 0x22, 0x33);
        Assert.Equal(Keychron8kProtocol.ReportIdB5, light[0]);
        Assert.Equal(Keychron8kProtocol.CmdB5DockLightSet, light[1]);
        Assert.Equal(0, light[2]);
        Assert.Equal(2, light[3]);
        Assert.Equal(0xCC, light[4]);
        Assert.Equal(0x88, light[5]);
        Assert.Equal(0x11, light[6]);
        Assert.Equal(0x22, light[7]);
        Assert.Equal(0x33, light[8]);

        Assert.Equal(1, Keychron8kProtocol.ParseChargeLed(
            Capture(Keychron8kProtocol.ReportIdB6, Keychron8kProtocol.CmdB5ChargeLedGet, (5, 1))));
        Assert.Null(Keychron8kProtocol.ParseChargeLed(
            Capture(Keychron8kProtocol.ReportIdB6, Keychron8kProtocol.CmdB5ChargeLedGet, (5, 0))));

        var ledOn = Keychron8kProtocol.BuildChargeLedSetFrame(true);
        Assert.Equal(Keychron8kProtocol.CmdB5ChargeLedSet, ledOn[1]);
        Assert.Equal(0, ledOn[2]);
        Assert.Equal(1, ledOn[5]);

        var ledOff = Keychron8kProtocol.BuildChargeLedSetFrame(false);
        Assert.Equal(0, ledOff[2]);
        Assert.Equal(2, ledOff[5]);
    }

    [Fact]
    public void LiveCaptures_G6He8kAndTurboLink_ParseAccurately()
    {
        // 3434:D09D cmd 2
        var info = Keychron8kProtocol.ParseInfo(
            FromCapture("B602060034349DD003015800BB9F9B003801"));
        Assert.NotNull(info);
        Assert.Equal(6, info!.Version);
        Assert.Equal(0, info.WorkMode);

        // 3434:D09D cmd 6（真实电量 0x3E=62%，lodLevel=4/lodCount=11，fps20k=true）
        var b = Keychron8kProtocol.ParseBase(FromCapture(
            "B40600212101900120034006800C00000105040A3E000000000000BB0000010404040404040404040450C3010001020304050605FF019F0100000000009BB400"));
        Assert.NotNull(b);
        Assert.Equal(0x3E, b!.BatteryRaw);
        Assert.False(b.Charging);
        Assert.Equal(62, Keychron8kProtocol.NormalizeBattery(b.BatteryRaw));
        Assert.Equal(4, b.LodLevel);
        Assert.Equal(11, b.LodCount);
        Assert.True(b.Fps20k);
        Assert.Equal(50000, b.MaxDpi);
        Assert.Equal(5, b.ProfileCount);

        // 3434:D09D cmd 73（5 档 400..5000）
        var dpi = Keychron8kProtocol.ParseDpi(FromCapture(
            "B44901010105900120034006800C8813000000000000900120034006800C88130000000000001F00"));
        Assert.NotNull(dpi);
        Assert.Equal(new[] { (400, 400), (800, 800), (1600, 1600), (3200, 3200), (5000, 5000) }, dpi!.Stages);

        // 3434:D09D cmd 75（wired=2(1000Hz), wireless=3(2000Hz)）
        var poll = Keychron8kProtocol.ParsePolling(FromCapture(
            "B64B02030606000102030405000102030405"));
        Assert.NotNull(poll);
        Assert.Equal(2, poll!.WiredIndex);
        Assert.Equal(3, poll.WirelessIndex);

        // 3434:D09D cmd 101（双键磁轴 mode=0x12，press=0x1E(30->Lv5), rt=0x0F(15->Lv3)）
        var analog = Keychron8kProtocol.ParseAnalog(FromCapture(
            "B4650200000014051E001400000000120F000F0001DD06DE0602000014051E001400000000120F000F0001E606E706"));
        Assert.NotNull(analog);
        Assert.Equal(2, analog!.Count);
        Assert.Equal(2, analog.Find(0)!.TriggerMode);
        Assert.True(analog.Find(0)!.RapidTriggerEnabled);
        Assert.Equal(5, analog.Find(0)!.ActuationLevel);
        Assert.Equal(3, analog.Find(0)!.RapidTriggerLevel);

        // 3434:D05A cmd 3 / 32 / 42
        var paired = Keychron8kProtocol.ParsePairedList(FromCapture("B6030134349DD000"));
        var pSingle = Assert.Single(paired);
        Assert.Equal(Keychron8kProtocol.PidWired, pSingle.Pid);
        Assert.False(pSingle.Online);
        Assert.Equal(3, Keychron8kProtocol.ParseDockLight(FromCapture("B62000010303FF99FF")));
        Assert.Equal(2, Keychron8kProtocol.ParseChargeLed(FromCapture("B62A00000002")));
    }

    [Fact]
    public void AckFrames_StatusAndCommandAreChecked()
    {
        var ack = FromCapture("B6E40024"); // ACK cmd=0x24(36) status=0
        Assert.True(Keychron8kProtocol.IsAckOk(ack, 36));
        Assert.False(Keychron8kProtocol.IsAckOk(ack, 37));
        Assert.True(Keychron8kProtocol.IsReplyFor(ack, 36));

        var failed = Capture(Keychron8kProtocol.ReportIdB6, Keychron8kProtocol.AckCommand,
            (2, 1), (3, 36));
        Assert.False(Keychron8kProtocol.IsAckOk(failed, 36));

        var normal = Capture(Keychron8kProtocol.ReportIdB4, Keychron8kProtocol.CmdB3Base);
        Assert.True(Keychron8kProtocol.IsReplyFor(normal, Keychron8kProtocol.CmdB3Base));
        Assert.False(Keychron8kProtocol.IsReplyFor(normal, Keychron8kProtocol.CmdB3DpiGet));
    }

    [Fact]
    public void NormalizeReply_StripsOptionalLeadingZero()
    {
        var frame = Capture(Keychron8kProtocol.ReportIdB4, Keychron8kProtocol.CmdB3Base, (2, 4));
        var padded = new byte[65];
        frame.CopyTo(padded, 1);

        var normalized = Keychron8kProtocol.NormalizeReply(padded);
        Assert.NotNull(normalized);
        Assert.Equal(64, normalized!.Length);
        Assert.Equal(frame, normalized);
        Assert.Null(Keychron8kProtocol.NormalizeReply(new byte[10]));
    }

    [Fact]
    public void BatteryPercent_IsNeverFabricated()
    {
        Assert.Null(Keychron8kProtocol.NormalizeBattery(0));
        Assert.Null(Keychron8kProtocol.NormalizeBattery(101));
        Assert.Equal(76, Keychron8kProtocol.NormalizeBattery(76));

        Assert.Equal(BatteryState.Unknown, Keychron8kProtocol.ToBatteryState(null, charging: true));
        Assert.Equal(BatteryState.Charging, Keychron8kProtocol.ToBatteryState(76, charging: true));
        Assert.Equal(BatteryState.FullyCharged, Keychron8kProtocol.ToBatteryState(100, charging: true));
        Assert.Equal(BatteryState.Normal, Keychron8kProtocol.ToBatteryState(76, charging: false));
    }

    [Fact]
    public void ModelNameAndProviderIdentity_AreStable()
    {
        Assert.Equal("Keychron Q1 8K",
            Keychron8kProtocol.ResolveModelName(Keychron8kProtocol.PidWired, "Keychron Q1 8K"));
        Assert.Equal("Keychron G6 HE 8K",
            Keychron8kProtocol.ResolveModelName(Keychron8kProtocol.PidWired, null));
        Assert.Equal("Keychron TurboLink 8K",
            Keychron8kProtocol.ResolveModelName(Keychron8kProtocol.PidTurboLinkDock, "Receiver"));
        Assert.Equal("Keychron G6 HE 8K",
            Keychron8kProtocol.ResolveModelName(Keychron8kProtocol.PidTurboLinkDock, "Keychron TurboLink 8K", Keychron8kProtocol.PidWired));
        Assert.Equal("Keychron Link 8K",
            Keychron8kProtocol.ResolveModelName(Keychron8kProtocol.PidTurboLinkDock, "Keychron Link 8K Receiver"));

        var provider = new KeychronMouseProvider();
        Assert.Equal("Keychron", provider.Name);
        Assert.True(provider.CanHandleDevice("keychron-mouse:3434-D09D"));
        Assert.True(provider.CanHandleDevice("keychron-mouse:3434-D05A"));
        Assert.False(provider.CanHandleDevice("darmoshark:1915-0814"));
    }

    // ── 抓包构造 ────────────────────────────────────────────────────────────

    private static byte[] BuildAnalogCapture()
        => Capture(Keychron8kProtocol.ReportIdB4, Keychron8kProtocol.CmdB3AnalogGet,
            (2, 2),
            // 左键 22B：index=0, deadBand=120, percentPoint=80, press=30, release=20,
            // percentValue=100, scaleValue=300, mode=0x11, RT=15, RT release=10
            (3, 0), (4, 0x78), (5, 0x00), (6, 0x50), (7, 0x00),
            (8, 0x1E), (9, 0x00), (10, 0x14), (11, 0x00),
            (12, 100), (13, 0x2C), (14, 0x01), (15, 0x11),
            (16, 0x0F), (17, 0x00), (18, 0x0A), (19, 0x00),
            (20, 0xAA), (21, 0xBB),
            // 右键 22B：index=2, deadBand=50, percentPoint=40, press=45, release=35,
            // percentValue=90, scaleValue=200, mode=0x02, RT=20, RT release=15
            (25, 2), (26, 0x32), (27, 0x00), (28, 0x28), (29, 0x00),
            (30, 0x2D), (31, 0x00), (32, 0x23), (33, 0x00),
            (34, 90), (35, 0xC8), (36, 0x00), (37, 0x02),
            (38, 0x14), (39, 0x00), (40, 0x0F), (41, 0x00),
            (42, 0xCC), (43, 0xDD));

    private static byte[] Capture(byte reportId, byte cmd, params (int Offset, int Value)[] fields)
    {
        var buf = new byte[64];
        buf[0] = reportId;
        buf[1] = cmd;
        foreach (var (offset, value) in fields)
            buf[offset] = (byte)value;
        return buf;
    }

    private static byte[] FromCapture(string hex)
    {
        var buf = new byte[64];
        Convert.FromHexString(hex).CopyTo(buf, 0);
        return buf;
    }
}
