using System.Numerics;
using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>
/// 达摩鲨 Darmoshark dms_v2 私有协议（VID 0x1915，vendor usage page 0xFF0A / usage 0x0001）。
/// 64 字节固定帧：buf[0]=cmd|(wireless?0x40:0)、buf[1]=seq、buf[2]=lenFlag、buf[3]=subCmd、
/// buf[63]=(0xA1 - sum(buf[0..62]))；65 字节报表首字节 0x00 为 ReportId，读取时剥离。
/// 本类只做无副作用的组包/解包与映射，便于单元测试；HID 传输位于 DarmosharkProvider。
/// </summary>
public static class DarmosharkProtocol
{
    public const ushort VidNordic = 0x1915;
    public const ushort Pid8kplReceiver = 0x0801;
    public const ushort PidAir28Wired = 0x0814;
    public const ushort VendorUsagePage = 0xFF0A;
    public const ushort VendorUsage = 0x0001;

    public const int FrameLength = 64;
    public const int ReportLength = 65;
    public const byte WirelessFlag = 0x40;
    public const byte ChecksumBase = 0xA1;

    // 命令三元组 (cmd, lenFlag, subCmd)
    public const byte CmdState = 0x01;
    public const byte LenState = 0x81;
    public const byte SubState = 0x01;

    public const byte CmdSensor = 0x04;
    public const byte LenSensorRead = 0x81;
    public const byte SubSensorRead = 0x01;
    public const byte LenSensorWrite = 0xBC;
    public const byte SubSensorWrite = 0x02;

    public const byte LenSystemRead = 0x83;
    public const byte SubSystemRead = 0x03;
    public const byte LenSystemWrite = 0x90;
    public const byte SubSystemWrite = 0x04;

    public const byte CmdSlot = 0x02;
    public const byte LenSlot = 0x82;
    public const byte SubSlot = 0x02;

    public const byte CmdSaveData = 0x0A;
    public const byte LenSaveData = 0x81;
    public const byte SubSaveData = 0x01;

    public const byte CmdKey = 0x03;
    public const byte LenKeyRead = 0x82;
    public const byte SubKeyRead = 0x03;
    public const byte LenKeyWrite = 0x85;
    public const byte SubKeyWrite = 0x04;

    private const int RgbStart = 39;
    private const int RgbEnd = 53;
    private const int PreservedStart = 9;
    private const int PreservedEnd = 10;

    /// <summary>7 个可重映射槽位：0 左键、1 右键、2 中键、3 后退、4 前进、10 滚轮上、11 滚轮下。</summary>
    public static readonly int[] KeySlots = [0, 1, 2, 3, 4, 10, 11];

    /// <summary>Air28 支持的 LOD 档位编码。</summary>
    public static readonly int[] LodCodes = [0, 1, 12, 14, 16];

    public static readonly int[] PollingRates = [125, 250, 500, 1000, 2000, 4000, 8000];

    // ── 帧构建 ──────────────────────────────────────────────────────────────

    /// <summary>构建 64 字节协议帧；args 从 buf[4] 开始写入，校验和覆盖 buf[0..62]。</summary>
    public static byte[] BuildFrame(
        byte cmd,
        byte lenFlag,
        byte subCmd,
        byte seq = 0,
        bool wireless = false,
        ReadOnlySpan<byte> args = default)
    {
        var buf = new byte[FrameLength];
        buf[0] = (byte)(cmd | (wireless ? WirelessFlag : 0));
        buf[1] = seq;
        buf[2] = lenFlag;
        buf[3] = subCmd;
        if (!args.IsEmpty)
            args[..Math.Min(args.Length, FrameLength - 5)].CopyTo(buf.AsSpan(4));
        WriteChecksum(buf);
        return buf;
    }

    /// <summary>校验 64B 帧尾校验和。</summary>
    public static bool IsValidChecksum(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < FrameLength) return false;
        int sum = 0;
        for (int i = 0; i < FrameLength - 1; i++) sum += frame[i];
        return frame[FrameLength - 1] == (byte)((ChecksumBase - (sum & 0xFF)) & 0xFF);
    }

    /// <summary>在 64B 载荷前补 ReportId 0x00，得到 65B 报表。</summary>
    public static byte[] PrependReportIdZero(byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Length >= ReportLength && packet[0] == 0)
            return packet.AsSpan(0, ReportLength).ToArray();
        var buf = new byte[ReportLength];
        packet.AsSpan(0, Math.Min(packet.Length, FrameLength)).CopyTo(buf.AsSpan(1));
        return buf;
    }

    /// <summary>剥离 65B 报表首字节 0x00；其他长度原样返回。</summary>
    public static byte[]? NormalizeReply(byte[]? raw)
    {
        if (raw == null) return null;
        return raw.Length >= ReportLength && raw[0] == 0
            ? raw.AsSpan(1, FrameLength).ToArray()
            : raw;
    }

    public static byte[] BuildStateQuery(bool wireless = false, byte seq = 0)
        => BuildFrame(CmdState, LenState, SubState, seq, wireless);

    public static byte[] BuildSensorQuery(bool wireless = false, byte seq = 0)
        => BuildFrame(CmdSensor, LenSensorRead, SubSensorRead, seq, wireless);

    public static byte[] BuildSystemQuery(bool wireless = false, byte seq = 0)
        => BuildFrame(CmdSensor, LenSystemRead, SubSystemRead, seq, wireless);

    public static byte[] BuildSlotSwitchFrame(int slot, bool wireless = false, byte seq = 0)
        => BuildFrame(CmdSlot, LenSlot, SubSlot, seq, wireless, [(byte)slot]);

    public static byte[] BuildSaveDataFrame(bool wireless = false, byte seq = 0)
        => BuildFrame(CmdSaveData, LenSaveData, SubSaveData, seq, wireless);

    public static byte[] BuildKeyReadFrame(int keyIdx, bool wireless = false, byte seq = 0)
        => BuildFrame(CmdKey, LenKeyRead, SubKeyRead, seq, wireless, [(byte)keyIdx]);

    public static byte[] BuildKeyWriteFrame(int keyIdx, ReadOnlySpan<byte> action, bool wireless = false, byte seq = 0)
    {
        var args = new byte[5];
        args[0] = (byte)keyIdx;
        action[..Math.Min(4, action.Length)].CopyTo(args.AsSpan(1));
        return BuildFrame(CmdKey, LenKeyWrite, SubKeyWrite, seq, wireless, args);
    }

    public static byte[] BuildKeyWriteFrame(int keyIdx, byte b0, byte b1, byte b2, byte b3, bool wireless = false, byte seq = 0)
        => BuildKeyWriteFrame(keyIdx, new byte[] { b0, b1, b2, b3 }, wireless, seq);

    // ── State ───────────────────────────────────────────────────────────────

    public sealed class DarmosharkState
    {
        public bool DmsV2 { get; set; }
        public bool IsDmsV2 => DmsV2;
        public bool Online { get; set; }
        public bool IsOnline => Online;
        public byte ReportRateMax { get; set; }
        public ushort PairedVid { get; set; }
        public ushort PairedPid { get; set; }
        public byte ChargeRaw { get; set; }
        public int? BatteryPercent { get; set; }
        public byte Profile { get; set; }
    }

    public static DarmosharkState? ParseState(byte[]? resp)
    {
        var r = NormalizeReply(resp);
        if (r == null || r.Length < 64) return null;

        bool online = r[3] == 0x01 && r[4] != 0;
        int level = r[11];
        return new DarmosharkState
        {
            DmsV2 = r[6] == 0x15 && r[7] == 0x19,
            Online = online,
            ReportRateMax = r[5],
            PairedVid = (ushort)(r[6] | (r[7] << 8)),
            PairedPid = (ushort)(r[8] | (r[9] << 8)),
            ChargeRaw = r[10],
            BatteryPercent = online && level is >= 1 and <= 100 ? level : null,
            Profile = r[12],
        };
    }

    /// <summary>chargeRaw 0/3=Normal、1=Charging、2=FullyCharged；1 且电量≥100 也视为已充满。</summary>
    public static BatteryState ToBatteryState(byte chargeRaw, int? percent)
    {
        if (percent == null) return BatteryState.Unknown;
        return chargeRaw switch
        {
            1 when percent >= 100 => BatteryState.FullyCharged,
            1 => BatteryState.Charging,
            2 => BatteryState.FullyCharged,
            0 or 3 => BatteryState.Normal,
            _ => BatteryState.Normal,
        };
    }

    public static string ResolveModelName(ushort vid, ushort pid, ushort pairedPid, string? rawName)
    {
        if (pid == PidAir28Wired || pairedPid == PidAir28Wired)
            return "Darmoshark AIR28";

        if (!string.IsNullOrWhiteSpace(rawName))
        {
            string name = rawName.Trim();
            foreach (var suffix in new[] { " Dongle", " Receiver", " RECEIVER", " 8K Receiver" })
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    name = name[..^suffix.Length].Trim();
            if (name.Length > 0 &&
                name.IndexOf("MOJI", StringComparison.OrdinalIgnoreCase) < 0 &&
                !name.Equals("Receiver", StringComparison.OrdinalIgnoreCase))
                return name;
        }

        return pid == Pid8kplReceiver
            ? "Darmoshark 8KPL Receiver"
            : $"Darmoshark {vid:X4}:{pid:X4}";
    }

    public static string ResolveModelName(ushort vid, ushort pid, int pairedPid, string? rawName)
        => ResolveModelName(vid, pid, (ushort)Math.Clamp(pairedPid, 0, ushort.MaxValue), rawName);

    // ── Sensor ──────────────────────────────────────────────────────────────

    public sealed class DarmosharkSensor
    {
        public bool AngleSnapping { get; set; }
        public bool Ripple { get; set; }
        public bool MotionSync { get; set; }
        public bool FullSpeed { get; set; }
        public bool MaxSpeed { get; set; }
        public bool LiftDown { get; set; }
        public bool Glass { get; set; }
        public byte Lod { get; set; }
        public int Angle { get; set; }
        public int DpiStage { get; set; }
        public int DpiCount { get; set; }
        public byte DpiMask { get; set; }
        public List<(int X, int Y)> DpiStages { get; set; } = [];
    }

    public sealed class DarmosharkSensorUpdate
    {
        public bool? AngleSnapping { get; set; }
        public bool? Ripple { get; set; }
        public bool? MotionSync { get; set; }
        public bool? FullSpeed { get; set; }
        public bool? MaxSpeed { get; set; }
        public byte? Lod { get; set; }
        public int? Angle { get; set; }
        public int? DpiStage { get; set; }
        public int? DpiCount { get; set; }
        public IReadOnlyList<(int X, int Y)>? DpiStages { get; set; }
    }

    public static DarmosharkSensor? ParseSensor(byte[]? resp)
    {
        var r = NormalizeReply(resp);
        if (r == null || r.Length < 64) return null;

        int count = BitOperations.PopCount(r[14]);
        var sensor = new DarmosharkSensor
        {
            AngleSnapping = r[4] != 0,
            Ripple = r[5] != 0,
            MotionSync = r[6] != 0,
            FullSpeed = r[7] != 0,
            MaxSpeed = r[8] != 0,
            LiftDown = r[9] != 0,
            Glass = r[10] != 0,
            Lod = r[11],
            Angle = r[12] <= 30 ? r[12] : r[12] - 256,
            DpiStage = r[13],
            DpiCount = Math.Clamp(count, 1, 5),
            DpiMask = r[14],
        };

        for (int i = 0; i < 5; i++)
        {
            int x = r[15 + i * 4] | (r[16 + i * 4] << 8);
            int y = r[17 + i * 4] | (r[18 + i * 4] << 8);
            sensor.DpiStages.Add((x, y));
        }
        return sensor;
    }

    /// <summary>1..5 档编码为连续位掩码（1/3/7/15/31）。</summary>
    public static byte EncodeDpiMask(int count)
        => (byte)((1 << Math.Clamp(count, 1, 5)) - 1);

    public static int DecodeDpiMask(byte mask)
        => Math.Clamp(BitOperations.PopCount(mask), 1, 5);

    /// <summary>基于当前 64B 传感器回包覆写改动字段；RGB[39..53] 与 [9..10] 原样保留。</summary>
    public static byte[] BuildSensorWriteFrame(byte[] rawSensor, DarmosharkSensorUpdate update, bool wireless = false, byte seq = 0)
    {
        ArgumentNullException.ThrowIfNull(rawSensor);
        ArgumentNullException.ThrowIfNull(update);
        var src = NormalizeReply(rawSensor) ?? rawSensor;
        var frame = new byte[FrameLength];
        for (int i = 4; i <= 62 && i < src.Length; i++) frame[i] = src[i];

        // RGB 与保留字段来自回包，绝不写入未知零值。
        for (int i = RgbStart; i <= RgbEnd && i < src.Length; i++) frame[i] = src[i];
        for (int i = PreservedStart; i <= PreservedEnd && i < src.Length; i++) frame[i] = src[i];

        frame[0] = (byte)(CmdSensor | (wireless ? WirelessFlag : 0));
        frame[1] = seq;
        frame[2] = LenSensorWrite;
        frame[3] = SubSensorWrite;

        if (update.AngleSnapping is { } snap) frame[4] = (byte)(snap ? 1 : 0);
        if (update.Ripple is { } ripple) frame[5] = (byte)(ripple ? 1 : 0);
        if (update.MotionSync is { } motionSync) frame[6] = (byte)(motionSync ? 1 : 0);
        if (update.FullSpeed is { } fullSpeed) frame[7] = (byte)(fullSpeed ? 1 : 0);
        if (update.MaxSpeed is { } maxSpeed) frame[8] = (byte)(maxSpeed ? 1 : 0);
        if (update.Lod is { } lod) frame[11] = lod;
        if (update.Angle is { } angle) frame[12] = (byte)(angle < 0 ? angle + 256 : angle);
        if (update.DpiStage is { } stage) frame[13] = (byte)Math.Clamp(stage, 0, byte.MaxValue);
        if (update.DpiCount is { } count) frame[14] = EncodeDpiMask(count);
        if (update.DpiStages is { Count: > 0 } stages)
        {
            int n = Math.Min(5, stages.Count);
            for (int i = 0; i < n; i++)
            {
                int x = Math.Clamp(stages[i].X, 0, 0xFFFF);
                int y = Math.Clamp(stages[i].Y, 0, 0xFFFF);
                frame[15 + i * 4] = (byte)(x & 0xFF);
                frame[16 + i * 4] = (byte)(x >> 8);
                frame[17 + i * 4] = (byte)(y & 0xFF);
                frame[18 + i * 4] = (byte)(y >> 8);
            }
        }

        WriteChecksum(frame);
        return frame;
    }

    public static byte[] BuildSensorWriteFrame(byte[] rawSensor, DarmosharkSensor config, bool wireless = false, byte seq = 0)
        => BuildSensorWriteFrame(rawSensor, new DarmosharkSensorUpdate
        {
            AngleSnapping = config.AngleSnapping,
            Ripple = config.Ripple,
            MotionSync = config.MotionSync,
            FullSpeed = config.FullSpeed,
            MaxSpeed = config.MaxSpeed,
            Lod = config.Lod,
            Angle = config.Angle,
            DpiStage = config.DpiStage,
            DpiCount = config.DpiCount,
            DpiStages = config.DpiStages,
        }, wireless, seq);

    // ── System ──────────────────────────────────────────────────────────────

    public sealed class DarmosharkSystem
    {
        public int Sleep { get; set; }
        public int BleSleep { get; set; }
        public int SleepRaw => Sleep;
        public int BleSleepRaw => BleSleep;
        public byte RateCode { get; set; }
        public int PollingRateHz { get; set; }
        public byte Debounce { get; set; }
    }

    public sealed class DarmosharkSystemUpdate
    {
        public int? Sleep { get; set; }
        public int? BleSleep { get; set; }
        public byte? RateCode { get; set; }
        public byte? Debounce { get; set; }
    }

    public static DarmosharkSystem? ParseSystem(byte[]? resp)
    {
        var r = NormalizeReply(resp);
        if (r == null || r.Length < 64) return null;

        byte rateCode = r[8];
        return new DarmosharkSystem
        {
            Sleep = r[4] | (r[5] << 8),
            BleSleep = r[6] | (r[7] << 8),
            RateCode = rateCode,
            PollingRateHz = RateCodeToHz(rateCode) ?? 0,
            Debounce = r[9],
        };
    }

    public static int? RateCodeToHz(byte code) => code switch
    {
        0 => 125,
        1 => 250,
        2 => 500,
        3 => 1000,
        4 => 2000,
        5 => 4000,
        6 => 8000,
        _ => null,
    };

    public static byte? HzToRateCode(int hz) => hz switch
    {
        125 => 0,
        250 => 1,
        500 => 2,
        1000 => 3,
        2000 => 4,
        4000 => 5,
        8000 => 6,
        _ => null,
    };

    /// <summary>基于当前 64B 系统回包覆写改动字段；sleep 与 bleSleep 同步写入（可单独再覆盖 bleSleep）。</summary>
    public static byte[] BuildSystemWriteFrame(byte[] rawSystem, DarmosharkSystemUpdate update, bool wireless = false, byte seq = 0)
    {
        ArgumentNullException.ThrowIfNull(rawSystem);
        ArgumentNullException.ThrowIfNull(update);
        var src = NormalizeReply(rawSystem) ?? rawSystem;
        var frame = new byte[FrameLength];
        for (int i = 4; i <= 19 && i < src.Length; i++) frame[i] = src[i];

        frame[0] = (byte)(CmdSensor | (wireless ? WirelessFlag : 0));
        frame[1] = seq;
        frame[2] = LenSystemWrite;
        frame[3] = SubSystemWrite;

        if (update.Sleep is { } sleep)
        {
            int v = Math.Clamp(sleep, 0, 0xFFFF);
            frame[4] = (byte)(v & 0xFF);
            frame[5] = (byte)(v >> 8);
            frame[6] = (byte)(v & 0xFF);
            frame[7] = (byte)(v >> 8);
        }
        if (update.BleSleep is { } bleSleep)
        {
            int v = Math.Clamp(bleSleep, 0, 0xFFFF);
            frame[6] = (byte)(v & 0xFF);
            frame[7] = (byte)(v >> 8);
        }
        if (update.RateCode is { } rateCode) frame[8] = rateCode;
        if (update.Debounce is { } debounce) frame[9] = debounce;

        WriteChecksum(frame);
        return frame;
    }

    public static byte[] BuildSystemWriteFrame(byte[] rawSystem, DarmosharkSystem config, bool wireless = false, byte seq = 0)
        => BuildSystemWriteFrame(rawSystem, new DarmosharkSystemUpdate
        {
            Sleep = config.Sleep,
            BleSleep = config.BleSleep,
            RateCode = config.RateCode,
            Debounce = config.Debounce,
        }, wireless, seq);

    // ── LOD / 性能模式 ──────────────────────────────────────────────────────

    public static string? LodLabel(int code) => code switch
    {
        0 => "0.7 mm",
        1 => "1.0 mm",
        12 => "1.2 mm",
        14 => "1.4 mm",
        16 => "1.6 mm",
        _ => null,
    };

    public static readonly (int Code, string Label, string? Description)[] PerformanceModes =
    [
        (0, "标准模式", "常规续航"),
        (1, "火力全开 (Full Speed)", "释放传感器全速追踪"),
        (2, "20000 FPS 竞技超频 (Max Speed)", "竞技模式，最高追踪性能"),
    ];

    public static int GetPerformanceMode(DarmosharkSensor sensor)
        => sensor.MaxSpeed ? 2 : sensor.FullSpeed ? 1 : 0;

    // ── 按键映射 ────────────────────────────────────────────────────────────

    public static readonly (string Label, byte[] Bytes)[] KeyActions =
    [
        ("左键点击", [0x01, 0x00, 0xF0, 0x00]),
        ("右键点击", [0x01, 0x00, 0xF1, 0x00]),
        ("中键点击", [0x01, 0x00, 0xF2, 0x00]),
        ("后退", [0x01, 0x00, 0xF4, 0x00]),
        ("前进", [0x01, 0x00, 0xF3, 0x00]),
        ("滚轮向上", [0x01, 0x00, 0xF8, 0x01]),
        ("滚轮向下", [0x01, 0x00, 0xF8, 0xFF]),
        ("双击", [0x01, 0x00, 0xF9, 0x00]),
        ("DPI 循环", [0x07, 0x00, 0x03, 0x00]),
        ("DPI +", [0x07, 0x00, 0x01, 0x00]),
        ("DPI -", [0x07, 0x00, 0x02, 0x00]),
        ("音量 +", [0x03, 0x00, 0xE9, 0x00]),
        ("音量 -", [0x03, 0x00, 0xEA, 0x00]),
        ("静音", [0x03, 0x00, 0xE2, 0x00]),
        ("播放暂停", [0x03, 0x00, 0xCD, 0x00]),
        ("禁用", [0x00, 0x00, 0x00, 0x00]),
    ];

    public static string[] KeyActionLabels
        => [.. KeyActions.Select(x => x.Label), "板载宏"];

    public static string GetKeySlotName(int keyIdx) => keyIdx switch
    {
        0 => "左键",
        1 => "右键",
        2 => "中键",
        3 => "后退侧键",
        4 => "前进侧键",
        10 => "滚轮向上",
        11 => "滚轮向下",
        _ => $"按键 {keyIdx}",
    };

    /// <summary>读取按键回包的有效动作字节（resp[5..8]）。</summary>
    public static byte[]? ParseKeyReply(byte[]? resp)
    {
        var r = NormalizeReply(resp);
        if (r == null || r.Length < 64) return null;
        return [r[5], r[6], r[7], r[8]];
    }

    public static bool IsMacroAction(ReadOnlySpan<byte> action) => action.Length > 0 && action[0] == 0x09;

    public static string FormatKeyAction(ReadOnlySpan<byte> action)
    {
        if (action.Length < 4) return "禁用";
        if (IsMacroAction(action))
        {
            int n = action[2] != 0 ? action[2] : action[1];
            return $"板载宏 #{n}";
        }
        foreach (var (label, bytes) in KeyActions)
            if (action[..4].SequenceEqual(bytes))
                return label;
        return $"自定义 ({action[0]:X2}{action[1]:X2}{action[2]:X2}{action[3]:X2})";
    }

    public static bool TryEncodeKeyAction(string? label, out byte[] action)
    {
        action = [];
        if (string.IsNullOrWhiteSpace(label)) return false;
        string text = label.Trim();
        foreach (var item in KeyActions)
        {
            if (string.Equals(item.Label, text, StringComparison.Ordinal))
            {
                action = (byte[])item.Bytes.Clone();
                return true;
            }
        }
        if (text.StartsWith("板载宏", StringComparison.Ordinal))
        {
            ReadOnlySpan<char> digits = text.AsSpan(3).TrimStart(['#', ' ', '第']);
            digits = digits.TrimEnd('号');
            if (int.TryParse(digits, out int n) && n is >= 0 and <= 255)
            {
                action = [0x09, 0x00, (byte)n, 0x00];
                return true;
            }
        }
        return false;
    }

    // ── 常用别名（便于单测按回包命名调用） ──────────────────────────────────

    public static DarmosharkState? ParseStateReply(byte[]? resp) => ParseState(resp);
    public static DarmosharkSensor? ParseSensorReply(byte[]? resp) => ParseSensor(resp);
    public static DarmosharkSystem? ParseSystemReply(byte[]? resp) => ParseSystem(resp);
    public static byte[]? ParseKeyAction(byte[]? resp) => ParseKeyReply(resp);

    public static byte[] BuildStateFrame(bool wireless = false, byte seq = 0) => BuildStateQuery(wireless, seq);
    public static byte[] BuildSensorFrame(bool wireless = false, byte seq = 0) => BuildSensorQuery(wireless, seq);
    public static byte[] BuildSystemFrame(bool wireless = false, byte seq = 0) => BuildSystemQuery(wireless, seq);
    public static byte[] BuildSaveData(bool wireless = false, byte seq = 0) => BuildSaveDataFrame(wireless, seq);
    public static byte[] BuildSlotSwitch(int slot, bool wireless = false, byte seq = 0) => BuildSlotSwitchFrame(slot, wireless, seq);

    private static void WriteChecksum(Span<byte> frame)
    {
        int sum = 0;
        for (int i = 0; i < FrameLength - 1; i++) sum += frame[i];
        frame[FrameLength - 1] = (byte)((ChecksumBase - (sum & 0xFF)) & 0xFF);
    }
}
