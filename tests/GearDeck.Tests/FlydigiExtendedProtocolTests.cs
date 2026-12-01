using GearDeck.Core.Providers;
using Xunit;

namespace GearDeck.Tests;

public sealed class FlydigiExtendedProtocolTests
{
    // ── 八爪鱼 5 硬件设置 ─────────────────────────────────────────────────────

    [Fact]
    public void ParseApex5HardwareSettings_ParsesRealApex5Frame()
    {
        // 实机回包帧头：04-5A-A5-03-01-00-FB-72-01-01-0F-00-02-11（HID 0x04 报告 + 0x5A 0xA5 帧）
        byte[] report = new byte[FlydigiExtendedProtocol.DockBufferLength];
        report[0] = 0x04;
        report[1] = 0x5A;
        report[2] = 0xA5;
        report[3] = 0x03;
        report[4] = 0x01;
        report[5] = 0x00;
        report[6] = 0xFB;
        report[7] = 0x72;
        report[8] = 0x01;
        report[9] = 0x01;
        report[10] = 0x0F;
        report[11] = 0x00;
        report[12] = 0x02;
        report[13] = 0x11;

        var settings = FlydigiExtendedProtocol.ParseApex5HardwareSettings(report);
        Assert.NotNull(settings);
        Assert.Equal(0xFB, settings!.SupportedFlags1);
        Assert.Equal(0x72, settings.EnabledFlags1);
        Assert.Equal(1, settings.SupportedFlags2);
        Assert.Equal(1, settings.EnabledFlags2);
        Assert.Equal(15, settings.SleepMinutes);
        Assert.Equal(0, settings.ReportRateRaw);
        Assert.Equal(2, settings.StickPrecision);
        Assert.Equal(17, settings.StickSensitivity);

        Assert.True(settings.AlwaysOnDisplayEnabled);
        Assert.True(settings.SupportsAlwaysOnDisplay);
        Assert.False(settings.StatusBarEnabled);
        Assert.True(settings.SupportsStatusBar);
        Assert.True(settings.SupportsQuickSwitch);
        Assert.False(settings.QuickSwitchEnabled);
        Assert.True(settings.StickDebounceEnabled);
        Assert.True(settings.AutoCalEnabled);
        Assert.True(settings.StickReboundEnabled);

        // 15 分钟 = 界面上的 900 秒
        Assert.Equal(900, settings.SleepMinutes * 60);

        // 无 0x5A 0xA5 帧头 / 命令码不符 / 帧过短 均视为无效
        var noisy = new byte[65];
        noisy[0] = 0x04;
        noisy[1] = 0x00;
        Assert.Null(FlydigiExtendedProtocol.ParseApex5HardwareSettings(noisy));

        report[3] = 0x01;
        Assert.Null(FlydigiExtendedProtocol.ParseApex5HardwareSettings(report));

        Assert.Null(FlydigiExtendedProtocol.ParseApex5HardwareSettings([0x5A, 0xA5, 0x03, 0x01]));
    }

    [Fact]
    public void ParseApex5FirmwareVersion_ParsesBcdAndRejectsZero()
    {
        // 实机信息回包：帧内 [15][16] = 0x70 0x45 -> 7.0.4.5
        byte[] report = new byte[65];
        report[0] = 0x04;
        report[1] = 0x5A;
        report[2] = 0xA5;
        report[3] = 0x01;
        report[4] = 0x11;
        report[5] = 0x00;
        report[6] = 0x80;
        report[7] = 0x00;
        report[16] = 0x70;
        report[17] = 0x45;

        Assert.Equal("7.0.4.5", FlydigiExtendedProtocol.ParseApex5FirmwareVersion(report));

        byte[] zeroVersion = (byte[])report.Clone();
        zeroVersion[16] = 0x00;
        zeroVersion[17] = 0x00;
        Assert.Null(FlydigiExtendedProtocol.ParseApex5FirmwareVersion(zeroVersion));

        // 命令码不是 0x01 或帧长不足 17B 时返回 null
        zeroVersion[3] = 0x03;
        Assert.Null(FlydigiExtendedProtocol.ParseApex5FirmwareVersion(zeroVersion));
        Assert.Null(FlydigiExtendedProtocol.ParseApex5FirmwareVersion([0x5A, 0xA5, 0x01, 0x11, 0x00]));
    }

    // ── 八爪鱼 5 写入命令 ────────────────────────────────────────────────────

    [Fact]
    public void Apex5CommandBuilders_ProduceExpectedPayloadsAndChecksums()
    {
        byte[] toggle = FlydigiExtendedProtocol.BuildApex5FeatureToggleCommand(0x03, 9, true);
        Assert.Equal(32, toggle.Length);
        Assert.Equal((byte)0x03, toggle[0]);
        Assert.Equal((byte)0x5A, toggle[1]);
        Assert.Equal((byte)0xA5, toggle[2]);
        Assert.Equal((byte)19, toggle[3]);
        Assert.Equal((byte)4, toggle[4]);
        Assert.Equal((byte)9, toggle[5]);
        Assert.Equal((byte)1, toggle[6]);
        Assert.Equal((byte)(19 + 4 + 9 + 1), toggle[7]);

        byte[] toggleOff = FlydigiExtendedProtocol.BuildApex5FeatureToggleCommand(0x00, 8, false);
        Assert.Equal((byte)8, toggleOff[5]);
        Assert.Equal((byte)0, toggleOff[6]);
        Assert.Equal((byte)(19 + 4 + 8), toggleOff[7]);

        byte[] sleep = FlydigiExtendedProtocol.BuildApex5SleepCommand(0x03, 15);
        Assert.Equal((byte)23, sleep[3]);
        Assert.Equal((byte)3, sleep[4]);
        Assert.Equal((byte)15, sleep[5]);
        Assert.Equal((byte)(23 + 3 + 15), sleep[6]);

        // 超过 60 分钟与负数都会被夹到 [0, 60]
        Assert.Equal((byte)60, FlydigiExtendedProtocol.BuildApex5SleepCommand(0x03, 180)[5]);
        Assert.Equal((byte)0, FlydigiExtendedProtocol.BuildApex5SleepCommand(0x03, -5)[5]);

        byte[] precision = FlydigiExtendedProtocol.BuildApex5StickPrecisionCommand(0x03, 2);
        Assert.Equal((byte)21, precision[3]);
        Assert.Equal((byte)3, precision[4]);
        Assert.Equal((byte)2, precision[5]);
        Assert.Equal((byte)(21 + 3 + 2), precision[6]);

        byte[] sensitivity = FlydigiExtendedProtocol.BuildApex5StickSensitivityCommand(0x03, 17);
        Assert.Equal((byte)22, sensitivity[3]);
        Assert.Equal((byte)3, sensitivity[4]);
        Assert.Equal((byte)17, sensitivity[5]);
        Assert.Equal((byte)(22 + 3 + 17), sensitivity[6]);

        // 保存配置：cmd 166 + 小端 16 位配置标签
        byte[] save = FlydigiExtendedProtocol.BuildApex5SaveConfigCommand(0x03, 0x1234);
        Assert.Equal((byte)166, save[3]);
        Assert.Equal((byte)4, save[4]);
        Assert.Equal((byte)0x34, save[5]);
        Assert.Equal((byte)0x12, save[6]);
        Assert.Equal((byte)(166 + 4 + 0x34 + 0x12), save[7]);

        byte[] saveZero = FlydigiExtendedProtocol.BuildApex5SaveConfigCommand(0x00, 0);
        Assert.Equal((byte)166, saveZero[3]);
        Assert.Equal((byte)0, saveZero[5]);
        Assert.Equal((byte)0, saveZero[6]);
        Assert.Equal((byte)(166 + 4), saveZero[7]);
    }

    // ── 八爪鱼 5 灯效 ────────────────────────────────────────────────────────

    [Fact]
    public void ApplyApex5LedEffect_KeepsFramesWhenOnlyBrightnessChanges()
    {
        byte[] blob = NewApex5Blob(mode: 4, brightness: 50);

        FlydigiExtendedProtocol.ApplyApex5LedEffect(blob, mode: 4, brightness: 80);

        Assert.Equal(380, blob.Length);
        Assert.Equal(0, blob[2]);          // ClickFeedback 始终为 0，避免固件锁帧
        Assert.Equal(0, blob[3]);          // LoopStart
        Assert.Equal(80, blob[6]);         // 新的亮度
        Assert.Equal(4, blob[8]);          // 模式未变
        Assert.Equal(0, blob[4]);          // 单帧模式的 LoopEnd 仍为 0
        Assert.Equal(12, blob[7]);         // 每帧灯数保持原值

        // 亮度单独变化 -> 动画帧必须原样保留
        Assert.Equal(_originalFrames, blob[FlydigiExtendedProtocol.Apex5BlobHeaderBytes..]);
    }

    [Fact]
    public void ApplyApex5LedEffect_RegeneratesFull380BBlobWhenModeChanges()
    {
        byte[] blob = NewApex5Blob(mode: 4, brightness: 50);

        FlydigiExtendedProtocol.ApplyApex5LedEffect(blob, mode: 1, brightness: 100);

        Assert.Equal(FlydigiExtendedProtocol.Apex5BlobLength, blob.Length);
        Assert.Equal(380, blob.Length);
        Assert.Equal(0, blob[2]);
        Assert.Equal(0, blob[3]);
        Assert.Equal(9, blob[4]);          // 10 帧动画 -> LoopEnd = 9
        Assert.Equal(100, blob[6]);
        Assert.Equal(1, blob[8]);
        Assert.NotEqual(_originalFrames, blob[FlydigiExtendedProtocol.Apex5BlobHeaderBytes..]);
        Assert.Contains(blob[FlydigiExtendedProtocol.Apex5BlobHeaderBytes..], b => b != 0);

        byte[] afterMode = (byte[])blob.Clone();

        // 亮度归零时强制回到关灯模式，并清空动画数据
        FlydigiExtendedProtocol.ApplyApex5LedEffect(blob, mode: 1, brightness: 0);
        Assert.Equal(0, blob[8]);
        Assert.Equal(0, blob[2]);
        Assert.Equal(0, blob[4]);
        Assert.All(blob[FlydigiExtendedProtocol.Apex5BlobHeaderBytes..], b => Assert.Equal(0, b));
        Assert.Contains(afterMode[FlydigiExtendedProtocol.Apex5BlobHeaderBytes..], b => b != 0);
    }

    [Fact]
    public void BuildApex5LedWriteRuns_WritesOnlyChangedChunks()
    {
        byte[] blob = NewApex5Blob(mode: 4, brightness: 50);
        FlydigiExtendedProtocol.ApplyApex5LedEffect(blob, mode: 1, brightness: 100);

        // 无旧帧时全量写入：19 个 20B 分包 = 1 个起始包 + 19 个数据包
        var fullRuns = FlydigiExtendedProtocol.BuildApex5LedWriteRuns(0x03, 0, null, blob);
        Assert.Equal(20, fullRuns.Count);
        Assert.Equal((byte)168, fullRuns[0][3]);
        Assert.Equal((byte)6, fullRuns[0][4]);
        Assert.Equal((byte)0, fullRuns[0][5]);
        Assert.Equal((byte)0, fullRuns[0][6]);
        Assert.Equal((byte)19, fullRuns[0][7]);
        Assert.Equal((byte)20, fullRuns[0][8]);
        Assert.Equal((byte)(168 + 6 + 19 + 20), fullRuns[0][9]);
        Assert.All(fullRuns.Skip(1), p => Assert.Equal((byte)169, p[3]));
        Assert.Equal((byte)0, fullRuns[1][5]);            // 起始分包序号
        Assert.Equal(blob[0..20], fullRuns[1][6..26]);

        // 仅第 3 个分包变化时只下发该段
        byte[] oldBlob = (byte[])blob.Clone();
        oldBlob[60] ^= 0xFF;

        var partial = FlydigiExtendedProtocol.BuildApex5LedWriteRuns(0x03, 5, oldBlob, blob);
        Assert.Equal(2, partial.Count);
        Assert.Equal((byte)168, partial[0][3]);
        Assert.Equal((byte)6, partial[0][4]);
        Assert.Equal((byte)5, partial[0][5]);             // configId 透传
        Assert.Equal((byte)3, partial[0][6]);             // 起始分包
        Assert.Equal((byte)1, partial[0][7]);             // 变更包数
        Assert.Equal((byte)20, partial[0][8]);
        Assert.Equal((byte)(168 + 6 + 5 + 3 + 1 + 20), partial[0][9]);

        Assert.Equal((byte)169, partial[1][3]);
        Assert.Equal((byte)23, partial[1][4]);            // 1B 包序号 + 20B 负载 + 2
        Assert.Equal((byte)3, partial[1][5]);
        Assert.Equal(blob[60..80], partial[1][6..26]);

        // 内容完全一致时不下发任何包
        Assert.Empty(FlydigiExtendedProtocol.BuildApex5LedWriteRuns(0x03, 0, (byte[])blob.Clone(), blob));
    }

    // ── CD2 充电底座 ─────────────────────────────────────────────────────────

    [Fact]
    public void ParseDockHeartbeat_ParsesRealCd2Frame()
    {
        // 实机心跳回包（65B 缓冲）：00-5A-A5-01-14-...-70-45-01-01-00-01-CE
        byte[] report = new byte[FlydigiExtendedProtocol.DockBufferLength];
        report[0] = 0x00;
        report[1] = 0x5A;
        report[2] = 0xA5;
        report[3] = 0x01;
        report[4] = 0x14;
        report[5] = 0x00;
        report[6] = 0x01;
        report[7] = 0x00;
        report[17] = 0x70;
        report[18] = 0x45;
        report[19] = 0x01;
        report[20] = 0x01;
        report[21] = 0x00;
        report[22] = 0x01;
        report[23] = 0xCE;

        var dock = FlydigiExtendedProtocol.ParseDockHeartbeat(report);
        Assert.NotNull(dock);
        Assert.Equal(0, dock!.DeviceType);
        Assert.Equal("飞智充电底座 CD2 Pro", dock.ModelName);
        Assert.Equal("7.0.4.5", dock.FirmwareVersion);
        Assert.True(dock.SleepWhenCharging);
        Assert.True(dock.LedSync);
        Assert.False(dock.CloseWithSystem);
        Assert.True(dock.ShowAnimationWhenCharging);

        // 其它型号映射
        report[7] = 4;
        var eva = FlydigiExtendedProtocol.ParseDockHeartbeat(report);
        Assert.NotNull(eva);
        Assert.Equal("飞智充电底座 CD2 爱莉希雅联名版", eva!.ModelName);

        // 命令码不符 / 帧长不足 22B
        report[7] = 0;
        report[3] = 0x14;
        Assert.Null(FlydigiExtendedProtocol.ParseDockHeartbeat(report));
        report[3] = 0x01;
        Assert.Null(FlydigiExtendedProtocol.ParseDockHeartbeat(report[..21]));
    }

    [Fact]
    public void ParseDockLedHeader_ParsesRealCd2Frame()
    {
        // 实机灯效头回包：00-5A-A5-14-0D-01-50-01-00-02-00-74-FF-C3-20-E6-B1
        byte[] report = new byte[FlydigiExtendedProtocol.DockBufferLength];
        report[0] = 0x00;
        report[1] = 0x5A;
        report[2] = 0xA5;
        report[3] = 0x14;
        report[4] = 0x0D;
        report[5] = 0x01;
        report[6] = 80;
        report[7] = 0x01;
        report[8] = 0x00;
        report[9] = 0x02;
        report[10] = 0x00;
        report[11] = 116;
        report[12] = 255;
        report[13] = 195;
        report[14] = 32;
        report[15] = 230;
        report[16] = 0xB1;

        var header = FlydigiExtendedProtocol.ParseDockLedHeader(report);
        Assert.NotNull(header);
        Assert.Equal(1, header!.Mode);
        Assert.Equal(80, header.Brightness);
        Assert.Equal(1, header.Period);
        Assert.Equal(0, header.Direction);
        Assert.Equal(2, header.Colours.Count);
        Assert.Equal(((byte)0, (byte)116, (byte)255), header.Colours[0]);
        Assert.Equal(((byte)195, (byte)32, (byte)230), header.Colours[1]);

        Assert.Null(FlydigiExtendedProtocol.ParseDockLedHeader(report[..8]));
    }

    [Fact]
    public void SerializeDockLedBlob_Uses162LedRowWidthAndCorrectHeaderOrder()
    {
        Assert.Equal(486, FlydigiExtendedProtocol.DockLedBytes);

        byte[] solid = FlydigiExtendedProtocol.SerializeDockLedBlob(1, 80);
        Assert.Equal(9 + FlydigiExtendedProtocol.DockLedBytes, solid.Length);
        Assert.Equal(1, solid[0]);          // frames
        Assert.Equal(1, solid[1]);          // period
        Assert.Equal(80, solid[2]);         // brightness
        Assert.Equal(1, solid[3]);          // mode
        Assert.Equal(0, solid[4]);          // direction
        Assert.Equal(1, solid[5]);          // palette 数量
        Assert.Equal(0, solid[6]);
        Assert.Equal(116, solid[7]);
        Assert.Equal(255, solid[8]);
        Assert.Contains(solid[9..], b => b != 0);

        // 4 号斜向流光：2 色调色板 + 50 帧动画
        byte[] flow = FlydigiExtendedProtocol.SerializeDockLedBlob(4, 65);
        Assert.Equal(6 + 2 * 3 + 50 * FlydigiExtendedProtocol.DockLedBytes, flow.Length);
        Assert.Equal(50, flow[0]);
        Assert.Equal(2, flow[1]);
        Assert.Equal(65, flow[2]);
        Assert.Equal(4, flow[3]);
        Assert.Equal(0, flow[4]);
        Assert.Equal(2, flow[5]);
        Assert.Equal(195, flow[6]);
        Assert.Equal(32, flow[7]);
        Assert.Equal(230, flow[8]);
        Assert.Equal(22, flow[9]);
        Assert.Equal(230, flow[10]);
        Assert.Equal(249, flow[11]);

        // 每一帧都是 162 灯 × 3B，且动画帧非全 0
        int headerLength = 12;
        for (int f = 0; f < 50; f++)
            Assert.Contains(flow[(headerLength + f * 486)..(headerLength + (f + 1) * 486)], b => b != 0);

        // 关灯模式全 0
        byte[] off = FlydigiExtendedProtocol.SerializeDockLedBlob(0, 50);
        Assert.All(off[9..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void BuildDockLedWritePackets_UsesRealCeilPacketCountAndCmds()
    {
        foreach (var (mode, brightness) in new[] { (1, 80), (4, 65) })
        {
            byte[] blob = FlydigiExtendedProtocol.SerializeDockLedBlob((byte)mode, brightness);
            int expectedPacks = (blob.Length + 49) / 50;

            var packets = FlydigiExtendedProtocol.BuildDockLedWritePackets(blob);

            Assert.Equal(expectedPacks + 1, packets.Count);
            Assert.All(packets, p => Assert.Equal(FlydigiExtendedProtocol.DockBufferLength, p.Length));

            // cmd 97 分配包：magic 10 + 总包数（大端）
            byte[] alloc = packets[0];
            Assert.Equal((byte)97, alloc[3]);
            Assert.Equal((byte)7, alloc[4]);
            Assert.Equal((byte)10, alloc[5]);
            Assert.Equal((byte)0, alloc[6]);
            Assert.Equal((byte)0, alloc[7]);
            Assert.Equal((byte)(expectedPacks >> 8), alloc[8]);
            Assert.Equal((byte)(expectedPacks & 0xFF), alloc[9]);
            Assert.Equal((byte)(97 + 7 + 10 + (expectedPacks >> 8) + (expectedPacks & 0xFF)), alloc[10]);

            // cmd 98 数据包：总包数（大端）+ 包序号（大端）+ 长度 + 负载
            for (int i = 0; i < expectedPacks; i++)
            {
                byte[] packet = packets[i + 1];
                int offset = i * 50;
                int length = Math.Min(50, blob.Length - offset);

                Assert.Equal((byte)98, packet[3]);
                Assert.Equal((byte)(length + 7), packet[4]);
                Assert.Equal((byte)(expectedPacks >> 8), packet[5]);
                Assert.Equal((byte)(expectedPacks & 0xFF), packet[6]);
                Assert.Equal((byte)(i >> 8), packet[7]);
                Assert.Equal((byte)(i & 0xFF), packet[8]);
                Assert.Equal((byte)length, packet[9]);
                Assert.Equal(blob[offset..(offset + length)], packet[10..(10 + length)]);
            }

            // 每个包的命令码 + 长度 + 负载的 8 位累加和
            foreach (var packet in packets)
            {
                byte total = packet[4];
                byte sum = 0;
                for (int i = 3; i < 3 + total; i++) sum += packet[i];
                Assert.Equal(sum, packet[3 + total]);
            }
        }

        // 162 灯常亮 495B -> ceil(495/50) = 10 个真实数据包
        byte[] solid = FlydigiExtendedProtocol.SerializeDockLedBlob(1, 80);
        Assert.Equal(495, solid.Length);
        Assert.Equal(11, FlydigiExtendedProtocol.BuildDockLedWritePackets(solid).Count);

        // 50 帧斜向流光 24312B -> 487 个数据包
        byte[] flow = FlydigiExtendedProtocol.SerializeDockLedBlob(4, 65);
        Assert.Equal(24312, flow.Length);
        var flowPackets = FlydigiExtendedProtocol.BuildDockLedWritePackets(flow);
        Assert.Equal(488, flowPackets.Count);
        Assert.Equal((byte)1, flowPackets[0][8]);
        Assert.Equal((byte)231, flowPackets[0][9]);
        Assert.Equal((byte)12, flowPackets[^1][9]);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static readonly byte[] _originalFrames = Enumerable.Repeat((byte)0xAB, 360).ToArray();

    /// <summary>构造 380B 灯效 Blob：12 灯/帧、ClickFeedback 非 0、动画帧填充 0xAB。</summary>
    private static byte[] NewApex5Blob(byte mode, int brightness)
    {
        var blob = new byte[FlydigiExtendedProtocol.Apex5BlobLength];
        blob[2] = 0x01;
        blob[6] = (byte)brightness;
        blob[7] = FlydigiExtendedProtocol.Apex5BlobLedsPerFrame;
        blob[8] = mode;
        _originalFrames.CopyTo(blob, FlydigiExtendedProtocol.Apex5BlobHeaderBytes);
        return blob;
    }
}
