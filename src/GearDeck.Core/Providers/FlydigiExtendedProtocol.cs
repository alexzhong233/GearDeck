namespace GearDeck.Core.Providers;

/// <summary>
/// 飞智扩展协议（纯字节工具，便于单元测试）：
/// - 八爪鱼 5 (`0x5A 0xA5`) 硬件开关、休眠、摇杆精度/灵敏度、配置保存与固件版本；
/// - 八爪鱼 5 RGB 380B 灯效 Blob（20B 头 + 10 帧 × 12 灯 × RGB）；
/// - 飞智 CD2 充电底座 65B 帧：心跳、灯效头、开关与 162 灯动画 Blob 分包写入。
/// </summary>
internal static class FlydigiExtendedProtocol
{
    public const int DockBufferLength = 65;
    public const byte DockReportId = 0x00;

    public const int Apex5BlobHeaderBytes = 20;
    public const int Apex5BlobMaxFrames = 10;
    public const int Apex5BlobLedsPerFrame = 12;
    public const int Apex5BlobBytesPerLed = 3;
    public const int Apex5BlobFrameBytes = Apex5BlobLedsPerFrame * Apex5BlobBytesPerLed;
    public const int Apex5BlobLength = Apex5BlobHeaderBytes + Apex5BlobMaxFrames * Apex5BlobFrameBytes;
    public const int Apex5BlobPacketBytes = 20;

    private const int BlobClickFeedbackOffset = 2;
    private const int BlobLoopStartOffset = 3;
    private const int BlobLoopEndOffset = 4;
    private const int BlobCycleTimeOffset = 5;
    private const int BlobBrightnessOffset = 6;
    private const int BlobLedCountOffset = 7;
    private const int BlobModeOffset = 8;
    private const int BlobGripSyncOffset = 9;

    public const int DockLedCount = 162;
    public const int DockLedBytes = DockLedCount * 3;

    private const byte CmdApex5HardwareSettings = 0x03;
    private const byte CmdApex5Info = 0x01;
    private const byte CmdApex5ProfileStatus = 0xA1;
    private const byte CmdApex5LedWriteStart = 168;
    private const byte CmdApex5LedWriteData = 169;

    private const byte CmdDockHeartbeat = 1;
    private const byte CmdDockLedHeader = 20;
    private const byte CmdDockLedAlloc = 97;
    private const byte CmdDockLedData = 98;

    private const int DockLedChunkBytes = 50;

    private static readonly int[] DockRowWidths = [14, 15, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3];

    private static readonly (byte R, byte G, byte B) ApexAccentColour = (0, 160, 255);
    private static readonly (byte R, byte G, byte B) ApexSolidColour = (255, 255, 255);

    internal sealed record Apex5HardwareSettings(
        byte SupportedFlags1,
        byte EnabledFlags1,
        byte SupportedFlags2,
        byte EnabledFlags2,
        int SleepMinutes,
        byte ReportRateRaw,
        byte StickPrecision,
        byte StickSensitivity)
    {
        public bool SupportsQuickSwitch => (SupportedFlags1 & 0x01) != 0;
        public bool QuickSwitchEnabled => (EnabledFlags1 & 0x01) != 0;
        public bool SupportsStickDebounce => (SupportedFlags1 & 0x10) != 0;
        public bool StickDebounceEnabled => (EnabledFlags1 & 0x10) != 0;
        public bool SupportsAutoCal => (SupportedFlags1 & 0x20) != 0;
        public bool AutoCalEnabled => (EnabledFlags1 & 0x20) != 0;
        public bool SupportsStickRebound => (SupportedFlags1 & 0x40) != 0;
        public bool StickReboundEnabled => (EnabledFlags1 & 0x40) != 0;
        public bool SupportsStatusBar => (SupportedFlags1 & 0x80) != 0;
        public bool StatusBarEnabled => (EnabledFlags1 & 0x80) != 0;
        public bool SupportsAlwaysOnDisplay => (SupportedFlags2 & 0x01) != 0;
        public bool AlwaysOnDisplayEnabled => (EnabledFlags2 & 0x01) != 0;
    }

    internal sealed record DockInfoParsed(
        byte DeviceType,
        string ModelName,
        string? FirmwareVersion,
        bool SleepWhenCharging,
        bool LedSync,
        bool CloseWithSystem,
        bool ShowAnimationWhenCharging);

    internal sealed record DockLedHeader(
        byte Mode,
        byte Brightness,
        byte Period,
        byte Direction,
        List<(byte R, byte G, byte B)> Colours);

    // ── 帧头剥离 ────────────────────────────────────────────────────────────────

    /// <summary>剥离 HID 报告前缀，返回以 `0x5A 0xA5` 开头的协议帧；不匹配时返回空。</summary>
    internal static ReadOnlySpan<byte> SliceFrame(ReadOnlySpan<byte> report)
    {
        if (report.Length >= 15 && report[0] is 0x00 or 0x04 && report[1] == 0x5A && report[2] == 0xA5)
            return report[1..];
        if (report.Length >= 2 && report[0] == 0x5A && report[1] == 0xA5)
            return report;
        return [];
    }

    // ── 八爪鱼 5 硬件设置 ──────────────────────────────────────────────────────

    internal static Apex5HardwareSettings? ParseApex5HardwareSettings(ReadOnlySpan<byte> report)
    {
        var frame = SliceFrame(report);
        if (frame.Length < 13 || frame[2] != CmdApex5HardwareSettings) return null;

        return new Apex5HardwareSettings(
            frame[5], frame[6], frame[7], frame[8],
            frame[9], frame[10], frame[11], frame[12]);
    }

    internal static string? ParseApex5FirmwareVersion(ReadOnlySpan<byte> report)
    {
        var frame = SliceFrame(report);
        if (frame.Length < 17 || frame[2] != CmdApex5Info) return null;
        return FormatBcdVersion(frame[15], frame[16]);
    }

    internal static (int ActiveSlot, ushort[] SlotVersions)? ParseProfileStatusWithVersions(ReadOnlySpan<byte> report)
    {
        var frame = SliceFrame(report);
        if (frame.Length < 14 || frame[2] != CmdApex5ProfileStatus) return null;

        var versions = new ushort[4];
        for (int i = 0; i < versions.Length; i++)
            versions[i] = (ushort)(frame[6 + i * 2] | (frame[6 + i * 2 + 1] << 8));
        int slot = frame[5] < 8 ? frame[5] % 4 : 0;
        return (slot, versions);
    }

    internal static byte[] BuildApex5FeatureToggleCommand(byte reportId, byte subId, bool enable)
        => FlydigiProvider.BuildApex5Command(reportId, 19, [subId, (byte)(enable ? 1 : 0)]);

    internal static byte[] BuildApex5SleepCommand(byte reportId, int minutes)
        => FlydigiProvider.BuildApex5Command(reportId, 23, [(byte)Math.Clamp(minutes, 0, 60)]);

    internal static byte[] BuildApex5StickPrecisionCommand(byte reportId, byte code)
        => FlydigiProvider.BuildApex5Command(reportId, 21, [code]);

    internal static byte[] BuildApex5StickSensitivityCommand(byte reportId, byte code)
        => FlydigiProvider.BuildApex5Command(reportId, 22, [code]);

    internal static byte[] BuildApex5SaveConfigCommand(byte reportId, ushort tag)
        => FlydigiProvider.BuildApex5Command(reportId, 166, [(byte)(tag & 0xFF), (byte)(tag >> 8)]);

    // ── 八爪鱼 5 灯效 ──────────────────────────────────────────────────────────

    /// <summary>解析 20B 灯效数据包（cmd 168 起始包 / 169 数据包）分包头与负载。</summary>
    internal static bool TryParseBlobPacket(
        ReadOnlySpan<byte> report,
        byte cmd,
        out int total,
        out int index,
        out byte configId,
        out byte[] payload)
    {
        total = 0;
        index = 0;
        configId = 0;
        payload = [];

        var frame = SliceFrame(report);
        if (frame.Length < 26 || frame[2] != cmd) return false;

        total = frame[3];
        index = frame[4];
        configId = frame[5];
        payload = frame[6..26].ToArray();
        return true;
    }

    /// <summary>
    /// 写入灯效模式/亮度/握把灯同步；仅在切换模式且亮度大于 0（或关灯）时重建动画帧，始终保持 ClickFeedback=0 避免锁帧。
    /// </summary>
    internal static void ApplyApex5LedEffect(
        byte[] blob,
        byte mode,
        int brightness,
        bool? gripSync = null,
        bool preserveFramesIfSameMode = true)
    {
        if (blob.Length < Apex5BlobHeaderBytes + Apex5BlobBytesPerLed) return;

        int ledsPerFrame = blob[BlobLedCountOffset] > 0 ? blob[BlobLedCountOffset] : Apex5BlobLedsPerFrame;
        int frameBytes = ledsPerFrame * Apex5BlobBytesPerLed;
        int maxFrames = Math.Max(1, (blob.Length - Apex5BlobHeaderBytes) / frameBytes);

        byte bright = (byte)Math.Clamp(brightness, 0, 100);
        byte effectiveMode = bright == 0 ? (byte)0 : mode;
        bool modeChanged = blob[BlobModeOffset] != effectiveMode;

        blob[BlobClickFeedbackOffset] = 0; // 保持 0 防止固件锁死当前帧不刷新
        blob[BlobLoopStartOffset] = 0;
        blob[BlobBrightnessOffset] = bright;
        if (gripSync is { } gs)
            blob[BlobGripSyncOffset] = (byte)(gs ? 1 : 0);
        blob[BlobModeOffset] = effectiveMode;

        if (!modeChanged && preserveFramesIfSameMode && effectiveMode != 0) return;

        RegenerateApex5Frames(blob, effectiveMode, ledsPerFrame, maxFrames);
    }

    /// <summary>按 20B 分包比对旧/新 Blob 的连续变更段，生成 Start + Data 写入序列。</summary>
    internal static List<byte[]> BuildApex5LedWriteRuns(byte reportId, byte configId, byte[]? oldBlob, byte[] newBlob)
    {
        var packets = new List<byte[]>();
        int chunkCount = (newBlob.Length + Apex5BlobPacketBytes - 1) / Apex5BlobPacketBytes;

        int chunk = 0;
        while (chunk < chunkCount)
        {
            if (!IsApex5ChunkChanged(oldBlob, newBlob, chunk))
            {
                chunk++;
                continue;
            }

            int start = chunk;
            while (chunk < chunkCount && IsApex5ChunkChanged(oldBlob, newBlob, chunk))
                chunk++;
            int count = chunk - start;

            packets.Add(FlydigiProvider.BuildApex5Command(
                reportId, CmdApex5LedWriteStart,
                [configId, (byte)start, (byte)count, (byte)Apex5BlobPacketBytes]));

            for (int i = 0; i < count; i++)
            {
                var data = new byte[1 + Apex5BlobPacketBytes];
                data[0] = (byte)(start + i);
                int offset = (start + i) * Apex5BlobPacketBytes;
                int length = Math.Min(Apex5BlobPacketBytes, newBlob.Length - offset);
                newBlob.AsSpan(offset, length).CopyTo(data.AsSpan(1));
                packets.Add(FlydigiProvider.BuildApex5Command(reportId, CmdApex5LedWriteData, data));
            }
        }

        return packets;
    }

    private static bool IsApex5ChunkChanged(byte[]? oldBlob, byte[] newBlob, int chunk)
    {
        int offset = chunk * Apex5BlobPacketBytes;
        int length = Math.Min(Apex5BlobPacketBytes, newBlob.Length - offset);
        if (oldBlob == null || oldBlob.Length < offset + length) return true;
        return !newBlob.AsSpan(offset, length).SequenceEqual(oldBlob.AsSpan(offset, length));
    }

    private static void RegenerateApex5Frames(byte[] blob, byte mode, int ledsPerFrame, int maxFrames)
    {
        int frameBytes = ledsPerFrame * Apex5BlobBytesPerLed;
        int activeFrames = mode is 0 or 4 ? 1 : maxFrames;
        blob[BlobLoopStartOffset] = 0;
        blob[BlobLoopEndOffset] = (byte)Math.Max(0, activeFrames - 1);
        Array.Clear(blob, Apex5BlobHeaderBytes, maxFrames * frameBytes);

        for (int f = 0; f < activeFrames; f++)
        {
            int frameOffset = Apex5BlobHeaderBytes + f * frameBytes;
            for (int led = 0; led < ledsPerFrame; led++)
            {
                var colour = Apex5LedColour(mode, f, activeFrames, led, ledsPerFrame);
                int offset = frameOffset + led * Apex5BlobBytesPerLed;
                blob[offset] = colour.R;
                blob[offset + 1] = colour.G;
                blob[offset + 2] = colour.B;
            }
        }
    }

    private static (byte R, byte G, byte B) Apex5LedColour(byte mode, int frame, int frames, int led, int ledsPerFrame)
    {
        double phase = frames <= 1 ? 0 : (double)frame / frames;

        switch (mode)
        {
            case 0:
                return (0, 0, 0);
            case 1:
                return HsvToRgb((led * 360.0 / Math.Max(1, ledsPerFrame) + phase * 360.0) % 360.0, 1.0, 1.0);
            case 2:
            {
                int head = frame * ledsPerFrame / Math.Max(1, frames);
                int behind = (head - led + ledsPerFrame) % ledsPerFrame;
                int span = Math.Max(1, ledsPerFrame / 3);
                double lvl = behind < span ? Math.Max(0.0, 1.0 - (double)behind / span) : 0.0;
                return ScaleColour((0, 116, 255), lvl);
            }
            case 3:
                return ScaleColour((0, 116, 255), 1.0 - Math.Abs(2.0 * phase - 1.0));
            case 4:
                return (0, 116, 255);
            case 6:
                return HsvToRgb((led * 360.0 / Math.Max(1, ledsPerFrame) + phase * 360.0) % 360.0, 1.0, 1.0);
            case 7:
            {
                double wave = 0.5 + 0.5 * Math.Sin(led * 0.6 - frame * 0.9);
                return ScaleColour(ApexAccentColour, 0.15 + 0.85 * wave);
            }
            case 8:
                return frame % 2 == 0 ? ((byte)0, (byte)116, (byte)255) : ((byte)0, (byte)0, (byte)0);
            default:
                return ApexSolidColour;
        }
    }

    // ── CD2 充电底座 ───────────────────────────────────────────────────────────

    internal static byte[] BuildDockCommand(byte cmd, ReadOnlySpan<byte> payload, int bufLen = DockBufferLength)
    {
        var buf = new byte[Math.Max(bufLen, 8)];
        buf[0] = DockReportId;
        buf[1] = 0x5A;
        buf[2] = 0xA5;
        buf[3] = cmd;

        int length = Math.Min(payload.Length, buf.Length - 6);
        byte total = (byte)(length + 2);
        buf[4] = total;
        if (length > 0) payload[..length].CopyTo(buf.AsSpan(5));

        byte sum = 0;
        for (int i = 3; i < 3 + total; i++) sum += buf[i];
        buf[3 + total] = sum;
        return buf;
    }

    internal static DockInfoParsed? ParseDockHeartbeat(ReadOnlySpan<byte> report)
    {
        var frame = SliceFrame(report);
        if (frame.Length < 22 || frame[2] != CmdDockHeartbeat) return null;

        byte deviceType = frame[6];
        return new DockInfoParsed(
            deviceType,
            ResolveDockModelName(deviceType),
            FormatBcdVersion(frame[16], frame[17]),
            frame[18] == 1,
            frame[19] == 1,
            frame[20] == 1,
            frame[21] == 1);
    }

    internal static DockLedHeader? ParseDockLedHeader(ReadOnlySpan<byte> report)
    {
        var frame = SliceFrame(report);
        if (frame.Length < 9 || frame[2] != CmdDockLedHeader) return null;

        int count = Math.Min(frame[8], (frame.Length - 9) / 3);
        var colours = new List<(byte R, byte G, byte B)>(count);
        for (int i = 0; i < count; i++)
        {
            int offset = 9 + i * 3;
            colours.Add((frame[offset], frame[offset + 1], frame[offset + 2]));
        }

        return new DockLedHeader(frame[4], frame[5], frame[6], frame[7], colours);
    }

    internal static byte[] BuildDockSwitchCommand(byte cmdId, bool enable)
        => BuildDockCommand(cmdId, [(byte)(enable ? 1 : 0)]);

    /// <summary>按 162 灯行宽生成 CD2 底座动画 Blob（头序：[frames, period, brightness, mode, direction, count, palette.., frames..]）。</summary>
    internal static byte[] SerializeDockLedBlob(byte mode, int brightness, IReadOnlyList<(byte R, byte G, byte B)>? colours = null)
    {
        List<(byte R, byte G, byte B)> palette = colours is { Count: > 0 }
            ? colours.ToList()
            : mode switch
            {
                0 or 6 or 8 => [],
                4 or 7 => [(195, 32, 230), (22, 230, 249)],
                _ => [(0, 116, 255)],
            };

        byte period = mode switch
        {
            5 => 3,
            6 => 5,
            4 or 7 or 8 or 9 => 2,
            _ => 1,
        };
        byte direction = mode is 7 or 8 ? (byte)1 : (byte)0;

        int frames = mode switch
        {
            0 or 1 => 1,
            4 or 5 or 6 or 7 or 8 or 9 => 50,
            _ => 1,
        };

        int headerLength = 6 + palette.Count * 3;
        var blob = new byte[headerLength + frames * DockLedBytes];

        blob[0] = (byte)frames;
        blob[1] = period;
        blob[2] = (byte)Math.Clamp(brightness, 1, 100);
        blob[3] = mode;
        blob[4] = direction;
        blob[5] = (byte)palette.Count;
        for (int i = 0; i < palette.Count; i++)
        {
            int offset = 6 + i * 3;
            blob[offset] = palette[i].R;
            blob[offset + 1] = palette[i].G;
            blob[offset + 2] = palette[i].B;
        }

        for (int f = 0; f < frames; f++)
        {
            var frame = blob.AsSpan(headerLength + f * DockLedBytes, DockLedBytes);
            FillDockFrame(frame, mode, f, frames, palette);
        }

        return blob;
    }

    /// <summary>按 50B 真实包数 ceil(len/50) 生成底座灯效写入包：cmd 97 分配 + cmd 98 逐包数据。</summary>
    internal static List<byte[]> BuildDockLedWritePackets(ReadOnlySpan<byte> blob)
    {
        var packets = new List<byte[]>();
        int totalBytes = blob.Length;
        int totalPacks = Math.Max(1, (totalBytes + DockLedChunkBytes - 1) / DockLedChunkBytes);
        byte packHi = (byte)(totalPacks >> 8);
        byte packLo = (byte)(totalPacks & 0xFF);

        packets.Add(BuildDockCommand(CmdDockLedAlloc, [10, 0, 0, packHi, packLo]));

        int index = 0;
        for (int offset = 0; offset < totalBytes; offset += DockLedChunkBytes, index++)
        {
            int length = Math.Min(DockLedChunkBytes, totalBytes - offset);
            var payload = new byte[5 + length];
            payload[0] = packHi;
            payload[1] = packLo;
            payload[2] = (byte)(index >> 8);
            payload[3] = (byte)(index & 0xFF);
            payload[4] = (byte)length;
            blob.Slice(offset, length).CopyTo(payload.AsSpan(5));
            packets.Add(BuildDockCommand(CmdDockLedData, payload));
        }

        return packets;
    }

    private static void FillDockFrame(
        Span<byte> frame,
        byte mode,
        int frameIndex,
        int frames,
        List<(byte R, byte G, byte B)> palette)
    {
        const double viewW = 450.0, viewH = 420.0;
        double centreX = 47.56 * viewW / 100.0;
        double centreY = 50.48 * viewH / 100.0;
        double pitchX = viewW / 20.0;
        double pitchY = pitchX * Math.Sqrt(3) / 2.0;
        int rows = DockRowWidths.Length;

        int led = 0;
        for (int row = 0; row < rows; row++)
        {
            int width = DockRowWidths[row];
            double left = centreX - ((width - 1) * pitchX) / 2.0;
            double gy = centreY + (row - rows / 2.0) * pitchY;
            for (int col = 0; col < width; col++, led++)
            {
                double gx = left + col * pitchX;
                var colour = DockLedColour(mode, frameIndex, frames, row, col, width, gx - centreX, gy - centreY, palette);
                int offset = led * 3;
                frame[offset] = colour.R;
                frame[offset + 1] = colour.G;
                frame[offset + 2] = colour.B;
            }
        }
    }

    private static (byte R, byte G, byte B) DockLedColour(
        byte mode,
        int frame,
        int frames,
        int row,
        int col,
        int width,
        double dx,
        double dy,
        List<(byte R, byte G, byte B)> palette)
    {
        double phase = frames <= 1 ? 0 : (double)frame / frames;

        switch (mode)
        {
            case 0: // Close
                return (0, 0, 0);
            case 1: // Solid
                return PickColour(palette, 0);
            case 4: // DiagonalFlow
            {
                var c1 = PickColour(palette, 0);
                var c2 = PickColour(palette, 1);
                double angle = Math.Atan2(dy, dx) + phase * Math.PI * 2.0;
                double turn = (((angle + Math.PI) / (Math.PI * 2.0)) % 1.0 + 1.0) % 1.0;
                double across = turn < 0.5 ? turn * 2.0 : 2.0 - turn * 2.0;
                return LerpColour(c1, c2, across);
            }
            case 5: // Breath
                return ScaleColour(PickColour(palette, 0), 1.0 - Math.Abs(2.0 * phase - 1.0));
            case 6: // Gradient
                return HsvToRgb(phase * 360.0, 1.0, 1.0);
            case 7: // WaveGradient
            {
                var c1 = PickColour(palette, 0);
                var c2 = PickColour(palette, 1);
                double ripple = Math.Max(0, width - 1 - col);
                double across = width <= 1 ? 0 : (double)col / (width - 1);
                double level = (Math.Sin(phase * Math.PI * 2.0 + ripple * 0.3) + 1.0) / 2.0;
                return ScaleColour(LerpColour(c1, c2, across), level);
            }
            case 8: // Rainbow
            {
                double along = width <= 0 ? 0 : 1.0 - (double)col / width;
                return HsvToRgb(((phase + along) % 1.0) * 360.0, 1.0, 1.0);
            }
            case 9: // Pulse
            {
                double reach = Math.Min(10.0, Math.Sqrt(dx * dx + dy * dy) / 20.0);
                double level = (Math.Sin(phase * Math.PI * 2.0 - reach) + 1.0) / 2.0;
                return ScaleColour(PickColour(palette, 0), level);
            }
            default:
                return PickColour(palette, 0);
        }
    }

    private static (byte R, byte G, byte B) LerpColour((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, double t)
        => ((byte)Math.Clamp((int)Math.Floor(a.R + (b.R - a.R) * t + 0.5), 0, 255),
            (byte)Math.Clamp((int)Math.Floor(a.G + (b.G - a.G) * t + 0.5), 0, 255),
            (byte)Math.Clamp((int)Math.Floor(a.B + (b.B - a.B) * t + 0.5), 0, 255));

    // ── 公共工具 ───────────────────────────────────────────────────────────────

    private static (byte R, byte G, byte B) PickColour(List<(byte R, byte G, byte B)> palette, int index)
    {
        if (palette.Count == 0) return ApexSolidColour;
        int normalized = ((index % palette.Count) + palette.Count) % palette.Count;
        return palette[normalized];
    }

    private static (byte R, byte G, byte B) ScaleColour((byte R, byte G, byte B) colour, double factor)
    {
        double scale = Math.Clamp(factor, 0, 1);
        return ((byte)Math.Clamp((int)(colour.R * scale), 0, 255),
                (byte)Math.Clamp((int)(colour.G * scale), 0, 255),
                (byte)Math.Clamp((int)(colour.B * scale), 0, 255));
    }

    private static (byte R, byte G, byte B) HsvToRgb(double hue, double saturation, double value)
    {
        double h = ((hue % 360) + 360) % 360 / 60.0;
        int sector = (int)Math.Floor(h) % 6;
        double f = h - Math.Floor(h);
        double p = value * (1 - saturation);
        double q = value * (1 - f * saturation);
        double t = value * (1 - (1 - f) * saturation);

        (double r, double g, double b) = sector switch
        {
            0 => (value, t, p),
            1 => (q, value, p),
            2 => (p, value, t),
            3 => (p, q, value),
            4 => (t, p, value),
            _ => (value, p, q),
        };

        return ((byte)Math.Clamp((int)(r * 255), 0, 255),
                (byte)Math.Clamp((int)(g * 255), 0, 255),
                (byte)Math.Clamp((int)(b * 255), 0, 255));
    }

    private static string? FormatBcdVersion(byte high, byte low)
    {
        if (high == 0 && low == 0) return null;
        return $"{high >> 4}.{high & 0x0F}.{low >> 4}.{low & 0x0F}";
    }

    private static string ResolveDockModelName(byte deviceType) => deviceType switch
    {
        0 => "飞智充电底座 CD2 Pro",
        1 => "飞智充电底座 CD2 EVA 联名版",
        2 => "飞智充电底座 CD2 星铁遐蝶联名版",
        3 => "飞智充电底座 CD2 原神丝柯克联名版",
        4 => "飞智充电底座 CD2 爱莉希雅联名版",
        _ => $"飞智充电底座 CD2 (ID {deviceType})",
    };
}
