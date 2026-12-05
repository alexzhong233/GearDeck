using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>
/// Keychron 8K 私有协议（VID 0x3434，vendor usage page 0xFFC1，64B input / 64B output）。
/// TX: report id 0xB3(179)/0xB5(181) at tx[0], cmd at tx[1], payload from tx[2];
/// RX: report id 0xB4(180)/0xB6(182) at rx[0], normal reply echoes cmd at rx[1],
/// ACK uses rx[1]=0xE4, rx[2]=status(0=OK), rx[3]=acked cmd。
/// 本类只做无副作用的组包/解包与字段映射，HID / IOKit 传输位于 KeychronMouseProvider。
/// 所有写入帧固定 64 字节（由 <see cref="BuildRequest"/> 分配并零填充）。
/// </summary>
public static class Keychron8kProtocol
{
    public const ushort VidKeychron = 0x3434;
    public const ushort PidWired = 0xD09D;
    public const ushort PidTurboLinkDock = 0xD05A;
    public const ushort VendorUsagePage = 0xFFC1;

    public const int FrameLength = 64;
    /// <summary>DPI 表槽位上限（X/Y 表各 8 槽），实际档位数由 count 字段决定（设备常见 5 档）。</summary>
    public const int MaxDpiStages = 8;
    public const int AnalogEntryLength = 22;
    public const int MaxAnalogEntries = 2;

    public const byte ReportIdB3 = 0xB3;
    public const byte ReportIdB4 = 0xB4;
    public const byte ReportIdB5 = 0xB5;
    public const byte ReportIdB6 = 0xB6;

    /// <summary>ACK 帧的 rx[1]，rx[2] 为状态（0 成功），rx[3] 为被确认的命令。</summary>
    public const byte AckCommand = 0xE4;
    public const byte AckStatusOk = 0x00;

    // ── 命令号（tx[1] / rx[1]） ─────────────────────────────────────────────
    public const byte CmdB3Base = 6;
    public const byte CmdB3DpiGet = 73;
    public const byte CmdB3DpiSet = 72;
    public const byte CmdB3AnalogGet = 101;
    public const byte CmdB3AnalogSet = 85;

    public const byte CmdB5Info = 2;
    public const byte CmdB5PairedList = 3;
    public const byte CmdB5Sleep = 10;
    public const byte CmdB5Profile = 14;
    public const byte CmdB5Sensor = 66;
    public const byte CmdB5Debounce = 67;
    public const byte CmdB5PollingGet = 75;
    public const byte CmdB5PollingSet = 74;
    public const byte CmdB5PollingFallback = 65;

    /// <summary>TurboLink 8K 底座：32 读取灯光模式，36 写入；42 读取充电灯，43 写入。</summary>
    public const byte CmdB5DockLightGet = 32;
    public const byte CmdB5DockLightSet = 36;
    public const byte CmdB5ChargeLedGet = 42;
    public const byte CmdB5ChargeLedSet = 43;

    /// <summary>回报率编码（0..6），与 0xB5 cmd=75 的两张表一致。</summary>
    public static int? PollingCodeToHz(int code) => code switch
    {
        0 => 125,
        1 => 500,
        2 => 1000,
        3 => 2000,
        4 => 4000,
        5 => 8000,
        6 => 250,
        _ => null,
    };

    public static byte? HzToPollingCode(int hz) => hz switch
    {
        125 => 0,
        250 => 6,
        500 => 1,
        1000 => 2,
        2000 => 3,
        4000 => 4,
        8000 => 5,
        _ => null,
    };

    public static readonly (int Code, string Label)[] SwitchModes =
    [
        (1, "光学微动"),
        (2, "磁轴微动"),
    ];

    public static readonly (int Code, string Label)[] DockLightModes =
    [
        (0, "关闭"),
        (1, "常亮"),
        (2, "呼吸"),
        (3, "全彩循环"),
    ];

    // ── 帧构建 ──────────────────────────────────────────────────────────────

    /// <summary>构建 64B 请求；payload 从 tx[2] 开始，超出部分截断，剩余字节为 0。</summary>
    public static byte[] BuildRequest(byte reportId, byte cmd, ReadOnlySpan<byte> payload = default)
    {
        var tx = new byte[FrameLength];
        tx[0] = reportId;
        tx[1] = cmd;
        if (!payload.IsEmpty)
            payload[..Math.Min(payload.Length, FrameLength - 2)].CopyTo(tx.AsSpan(2));
        return tx;
    }

    public static byte[] BuildInfoQuery() => BuildRequest(ReportIdB5, CmdB5Info);

    public static byte[] BuildPairedListQuery() => BuildRequest(ReportIdB5, CmdB5PairedList);

    public static byte[] BuildBaseQuery() => BuildRequest(ReportIdB3, CmdB3Base);

    public static byte[] BuildDpiQuery() => BuildRequest(ReportIdB3, CmdB3DpiGet);

    public static byte[] BuildAnalogQuery() => BuildRequest(ReportIdB3, CmdB3AnalogGet);

    public static byte[] BuildPollingQuery() => BuildRequest(ReportIdB5, CmdB5PollingGet);

    public static byte[] BuildDockLightQuery() => BuildRequest(ReportIdB5, CmdB5DockLightGet);

    public static byte[] BuildChargeLedQuery() => BuildRequest(ReportIdB5, CmdB5ChargeLedGet);

    /// <summary>
    /// 0xB3 cmd=72：写入 V6 独立 X/Y DPI（帧含 8 个槽位，实际档位数由 count 决定）。
    /// levels 为读取帧 rx[2..5) 的三字节档位标记，
    /// count 位于 tx[5]，X 表 6..22、Y 表 22..38，enableMask 位于 tx[38]。
    /// </summary>
    public static byte[] BuildDpiSetFrame(
        int count,
        IReadOnlyList<(int X, int Y)> stages,
        byte enableMask,
        ReadOnlySpan<byte> levels = default)
    {
        var tx = BuildRequest(ReportIdB3, CmdB3DpiSet);
        for (int i = 0; i < 3 && i < levels.Length; i++)
            tx[2 + i] = levels[i];

        int n = Math.Clamp(count, 1, MaxDpiStages);
        tx[5] = (byte)n;
        for (int i = 0; i < n && i < stages.Count; i++)
        {
            int x = Math.Clamp(stages[i].X, 0, 0xFFFF);
            int y = Math.Clamp(stages[i].Y, 0, 0xFFFF);
            WriteLe16(tx, 6 + i * 2, x);
            WriteLe16(tx, 22 + i * 2, y);
        }
        tx[38] = enableMask;
        return tx;
    }

    /// <summary>0xB5 cmd=74（或旧固件回退 cmd=65）：分别写入有线 / 无线回报率索引。</summary>
    public static byte[] BuildPollingSetFrame(int wiredIndex, int wirelessIndex, bool fallback = false)
    {
        var tx = BuildRequest(ReportIdB5, fallback ? CmdB5PollingFallback : CmdB5PollingSet);
        tx[2] = (byte)Math.Clamp(wiredIndex, 0, 6);
        tx[3] = (byte)Math.Clamp(wirelessIndex, 0, 6);
        return tx;
    }

    /// <summary>
    /// 0xB5 cmd=66 传感器包。注意 wave/line/motion 为 1=开 / 2=关，
    /// 而 fps20k 为 2=开 / 1=关；scrollInverted 同样为 2=反向 / 1=正常。
    /// </summary>
    public static byte[] BuildSensorFrame(
        bool wave,
        bool line,
        bool motion,
        bool scrollInverted,
        bool fps20k,
        bool lodLevelSupport,
        int lod,
        int lodLevel)
    {
        var tx = BuildRequest(ReportIdB5, CmdB5Sensor);
        tx[2] = (byte)(lodLevelSupport ? 0 : Math.Clamp(lod, 0, 3));      // 有显式档位时旧 LOD 字段写 0
        tx[3] = (byte)(wave ? 1 : 2);
        tx[4] = (byte)(line ? 1 : 2);
        tx[5] = (byte)(motion ? 1 : 2);
        tx[7] = (byte)(scrollInverted ? 2 : 1);
        tx[9] = (byte)(fps20k ? 2 : 1);
        tx[12] = (byte)(lodLevelSupport ? Math.Clamp(lodLevel, 0, 15) : 0);
        return tx;
    }

    /// <summary>0xB5 cmd=66 角度包：tx[12]=0xFF 表示本次仅应用角度设置。</summary>
    public static byte[] BuildAngleFrame(int angleDeg)
    {
        var tx = BuildRequest(ReportIdB5, CmdB5Sensor);
        int angle = Math.Clamp(angleDeg, sbyte.MinValue, sbyte.MaxValue);
        tx[10] = (byte)(angle != 0 ? 2 : 0);
        tx[11] = unchecked((byte)(sbyte)angle);
        tx[12] = 0xFF;
        return tx;
    }

    public static byte[] BuildDebounceFrame(int milliseconds)
        => BuildRequest(ReportIdB5, CmdB5Debounce, [(byte)Math.Clamp(milliseconds, 0, 20)]);

    /// <summary>0xB5 cmd=10 休眠包：[cmd, 1, minutes]；minutes 1..240，255 表示永不休眠。</summary>
    public static byte[] BuildSleepFrame(int minutes)
    {
        var tx = BuildRequest(ReportIdB5, CmdB5Sleep);
        tx[2] = 1;
        tx[3] = minutes == 255 ? (byte)255 : (byte)Math.Clamp(minutes, 1, 240);
        return tx;
    }

    /// <summary>0xB5 cmd=14 切换板载配置：[cmd, idx]，配置槽 0..4。</summary>
    public static byte[] BuildProfileFrame(int index)
        => BuildRequest(ReportIdB5, CmdB5Profile, [(byte)Math.Clamp(index, 0, 4)]);

    public static byte[] BuildDockLightSetFrame(
        int mode,
        byte brightness = 0xFF,
        byte speed = 0x99,
        byte r = 0xFF,
        byte g = 0xFF,
        byte b = 0xFF)
    {
        var tx = BuildRequest(ReportIdB5, CmdB5DockLightSet);
        tx[2] = 0;
        tx[3] = (byte)Math.Clamp(mode, 0, 3);
        tx[4] = brightness;
        tx[5] = speed;
        tx[6] = r;
        tx[7] = g;
        tx[8] = b;
        return tx;
    }

    /// <summary>0xB5 cmd=43：充电指示灯 [cmd, target=0, 0, 0, 1=ON/2=OFF]。</summary>
    public static byte[] BuildChargeLedSetFrame(bool enabled)
    {
        var tx = BuildRequest(ReportIdB5, CmdB5ChargeLedSet);
        tx[2] = 0;
        tx[5] = (byte)(enabled ? 1 : 2);
        return tx;
    }

    /// <summary>
    /// 0xB3 cmd=85：写回光磁微动条目。count 位于 tx[2]，22B 条目从 tx[3] 开始，
    /// 调用方应先通过 cmd=101 读取并按需原地修改，未改动字节原样保留。
    /// </summary>
    public static byte[] BuildAnalogSetFrame(IReadOnlyList<byte[]> entries)
    {
        var tx = BuildRequest(ReportIdB3, CmdB3AnalogSet);
        int n = Math.Min(entries.Count, MaxAnalogEntries);
        tx[2] = (byte)n;
        for (int i = 0; i < n; i++)
            entries[i].AsSpan(0, Math.Min(entries[i].Length, AnalogEntryLength))
                .CopyTo(tx.AsSpan(3 + i * AnalogEntryLength));
        return tx;
    }

    // ── 回包规范化 / ACK ────────────────────────────────────────────────────

    /// <summary>接受带 ReportId 的 64B 报文；剥离 HidSharp 偶发的 65B 前导 0x00。</summary>
    public static byte[]? NormalizeReply(byte[]? raw)
    {
        if (raw == null) return null;
        if (raw.Length >= FrameLength + 1 && raw[0] == 0)
            return raw.AsSpan(1, FrameLength).ToArray();
        return raw.Length >= FrameLength ? raw.AsSpan(0, FrameLength).ToArray() : null;
    }

    /// <summary>判断回包是否对 cmd 作出响应（普通回显或 ACK）。</summary>
    public static bool IsReplyFor(ReadOnlySpan<byte> rx, byte cmd)
    {
        if (rx.Length < 4) return false;
        if (rx[1] == AckCommand) return rx[3] == cmd;
        return rx[1] == cmd;
    }

    /// <summary>ACK 且状态为 0 才视为命令执行成功。</summary>
    public static bool IsAckOk(byte[]? raw, byte cmd)
    {
        var rx = NormalizeReply(raw);
        return rx != null && rx[1] == AckCommand && rx[2] == AckStatusOk && rx[3] == cmd;
    }

    // ── Info / 配对列表 ────────────────────────────────────────────────────

    public sealed class KeychronInfo
    {
        public ushort Version { get; init; }
        public int WorkMode { get; init; }
        public byte Feature1 { get; init; }
        public byte Feature2 { get; init; }
        public byte Feature3 { get; init; }
        public byte Feature4 { get; init; }
        public byte Feature5 { get; init; }
    }

    /// <summary>0xB5 cmd=2：version=rx[2]|rx[3]&lt;&lt;8，workMode=rx[10]&amp;7。</summary>
    public static KeychronInfo? ParseInfo(byte[]? raw)
    {
        var rx = NormalizeReply(raw);
        if (rx == null || rx[1] != CmdB5Info) return null;
        return new KeychronInfo
        {
            Version = (ushort)(rx[2] | (rx[3] << 8)),
            WorkMode = rx[10] & 7,
            Feature1 = rx[12],
            Feature2 = rx[13],
            Feature3 = rx[14],
            Feature4 = rx[16],
            Feature5 = rx[17],
        };
    }

    public sealed record KeychronPairedDevice(ushort Vid, ushort Pid, bool Online);

    /// <summary>0xB5 cmd=3：count=rx[2]，随后每 5B 一条（vid LE16 / pid LE16 / state）。</summary>
    public static IReadOnlyList<KeychronPairedDevice> ParsePairedList(byte[]? raw)
    {
        var rx = NormalizeReply(raw);
        var list = new List<KeychronPairedDevice>();
        if (rx == null || rx[1] != CmdB5PairedList) return list;

        int count = Math.Min((int)rx[2], (FrameLength - 3) / 5);
        for (int i = 0; i < count; i++)
        {
            int o = 3 + i * 5;
            ushort vid = (ushort)(rx[o] | (rx[o + 1] << 8));
            ushort pid = (ushort)(rx[o + 2] | (rx[o + 3] << 8));
            list.Add(new KeychronPairedDevice(vid, pid, rx[o + 4] == 1));
        }
        return list;
    }

    // ── Base ────────────────────────────────────────────────────────────────

    public sealed class KeychronBase
    {
        public int Profile { get; init; }
        public int ProfileCount { get; init; }
        public int DpiStage { get; init; }
        public int DpiCount { get; init; }
        public int MaxDpi { get; init; }
        public int DpiStep { get; init; }
        public int PollIndex { get; init; }
        public int PollCount { get; init; }

        /// <summary>rx[16] 位域：bit0..1=LOD，bit2=wave，bit3=line，bit4=motion。</summary>
        public int Sys { get; init; }
        public int SysLod => Sys & 0x3;
        public bool SysWave => (Sys & 0x04) != 0;
        public bool SysLine => (Sys & 0x08) != 0;
        public bool SysMotion => (Sys & 0x10) != 0;

        public int DebounceMs { get; init; }
        public int SleepMinutes { get; init; }
        public int BatteryRaw { get; init; }
        public bool Charging { get; init; }
        public bool Fps20k { get; init; }
        public int Angle { get; init; }
        public int LodLevel { get; init; }
        public int LodCount { get; init; }
    }

    /// <summary>0xB3 cmd=6：主状态帧，偏移见字段注释。</summary>
    public static KeychronBase? ParseBase(byte[]? raw)
    {
        var rx = NormalizeReply(raw);
        if (rx == null || rx[1] != CmdB3Base) return null;

        return new KeychronBase
        {
            Profile = rx[2],
            ProfileCount = rx[51],
            DpiStage = rx[3] & 0x0F,
            DpiCount = rx[17],
            MaxDpi = rx[41] | (rx[42] << 8),
            DpiStep = rx[43],
            PollIndex = (rx[3] >> 4) & 0x0F,
            PollCount = rx[50],
            Sys = rx[16],
            DebounceMs = rx[18],
            SleepMinutes = rx[19],
            BatteryRaw = rx[20] & 0x7F,
            Charging = (rx[20] & 0x80) != 0,
            Fps20k = (rx[53] & 0x01) != 0,
            Angle = (sbyte)rx[56],
            LodLevel = rx[62] & 0x0F,
            LodCount = rx[62] >> 4,
        };
    }

    /// <summary>电量 0 或超过 100 均视为未知，绝不返回虚构百分比。</summary>
    public static int? NormalizeBattery(int raw) => raw is >= 1 and <= 100 ? raw : null;

    public static BatteryState ToBatteryState(int? percent, bool charging)
    {
        if (percent == null) return BatteryState.Unknown;
        if (!charging) return BatteryState.Normal;
        return percent >= 100 ? BatteryState.FullyCharged : BatteryState.Charging;
    }

    /// <summary>LOD 档位标签（1-based）：0.7mm 起每档 +0.1mm（1..11 档对应 0.7..1.7 mm）。</summary>
    public static string LodLevelLabel(int level)
    {
        int tenths = 6 + Math.Max(1, level);
        return $"{tenths / 10}.{tenths % 10} mm";
    }

    // ── V6 XY DPI ──────────────────────────────────────────────────────────

    public sealed class KeychronDpiConfig
    {
        /// <summary>读取帧 rx[2..5) 的三字节档位标记，写回时原样带上。</summary>
        public byte[] Levels { get; init; } = [];
        public int Count { get; init; }
        public List<(int X, int Y)> Stages { get; init; } = [];
        public byte EnableMask { get; init; }
    }

    /// <summary>0xB3 cmd=73：count=rx[5]，X 表 6..22，Y 表 22..38，mask=rx[38]。</summary>
    public static KeychronDpiConfig? ParseDpi(byte[]? raw)
    {
        var rx = NormalizeReply(raw);
        if (rx == null || rx[1] != CmdB3DpiGet) return null;

        int count = Math.Min((int)rx[5], MaxDpiStages);
        var config = new KeychronDpiConfig
        {
            Levels = [rx[2], rx[3], rx[4]],
            Count = count,
            EnableMask = rx[38],
        };
        for (int i = 0; i < count; i++)
            config.Stages.Add((rx[6 + i * 2] | (rx[7 + i * 2] << 8),
                               rx[22 + i * 2] | (rx[23 + i * 2] << 8)));
        return config;
    }

    // ── 分离式回报率 ────────────────────────────────────────────────────────

    public sealed class KeychronPollingConfig
    {
        public int WiredIndex { get; init; }
        public int WirelessIndex { get; init; }
        public int WiredCount { get; init; }
        public int WirelessCount { get; init; }
        public byte[] WiredTable { get; init; } = [];
        public byte[] WirelessTable { get; init; } = [];
    }

    /// <summary>0xB5 cmd=75：索引 rx[2]/rx[3]，数量 rx[4]/rx[5]，表分别在 6..12 / 12..18。</summary>
    public static KeychronPollingConfig? ParsePolling(byte[]? raw)
    {
        var rx = NormalizeReply(raw);
        if (rx == null || rx[1] != CmdB5PollingGet) return null;

        return new KeychronPollingConfig
        {
            WiredIndex = rx[2],
            WirelessIndex = rx[3],
            WiredCount = Math.Min((int)rx[4], 6),
            WirelessCount = Math.Min((int)rx[5], 6),
            WiredTable = rx[6..12],
            WirelessTable = rx[12..18],
        };
    }

    /// <summary>把表内 0..count-1 的编码翻译为 Hz，去重后保持设备顺序。</summary>
    public static IReadOnlyList<int> DecodePollingTable(ReadOnlySpan<byte> table, int count)
    {
        var result = new List<int>();
        for (int i = 0; i < Math.Min(count, table.Length); i++)
        {
            if (PollingCodeToHz(table[i]) is { } hz && !result.Contains(hz))
                result.Add(hz);
        }
        return result;
    }

    // ── MagOptic HE + RT ───────────────────────────────────────────────────

    /// <summary>
    /// 22B 条目：e[0]=index(0=Left,2=Right)，e[1..3)=deadBand，e[3..5)=percentPoint，
    /// e[5..7)=按压点 LE16，e[7..9)=释放点 LE16，e[9]=percentValue，e[10..12)=scaleValue，
    /// e[12]=modeByte，e[13..15)=RT 值 LE16，e[15..22) 保留。
    /// </summary>
    public sealed class KeychronAnalogSwitch
    {
        public byte Index { get; init; }
        public ushort DeadBand { get; init; }
        public ushort PercentPoint { get; init; }
        public ushort PressRaw { get; init; }
        public ushort ReleaseRaw { get; init; }
        public byte PercentValue { get; init; }
        public ushort ScaleValue { get; init; }
        public byte ModeByte { get; init; }
        public ushort RapidTriggerRaw { get; init; }
        public ushort RapidTriggerReleaseRaw { get; init; }
        public byte[] Raw { get; init; } = [];

        public bool RapidTriggerEnabled => ((ModeByte >> 4) & 0x0F) != 0;
        public int TriggerMode => ModeByte & 0x0F;

        /// <summary>1..12，对应 0.10..0.65 mm（原始 10..65，步进 5）。</summary>
        public int ActuationLevel => Math.Clamp((PressRaw - 10) / 5 + 1, 1, 12);

        /// <summary>1..11，对应 0.05..0.55 mm（原始 5..55，步进 5）。</summary>
        public int RapidTriggerLevel => Math.Clamp(RapidTriggerRaw / 5, 1, 11);

        public AnalogButtonConfig ToButtonConfig(int buttonIndex)
            => new(buttonIndex, ActuationLevel, RapidTriggerEnabled, RapidTriggerLevel, false, 0);
    }

    public sealed class KeychronAnalogConfig
    {
        public int Count { get; init; }
        public List<KeychronAnalogSwitch> Switches { get; init; } = [];

        public KeychronAnalogSwitch? Find(int index) => Switches.FirstOrDefault(s => s.Index == index);
    }

    /// <summary>0xB3 cmd=101：count=rx[2]，22B 条目从 rx[3] 起。</summary>
    public static KeychronAnalogConfig? ParseAnalog(byte[]? raw)
    {
        var rx = NormalizeReply(raw);
        if (rx == null || rx[1] != CmdB3AnalogGet) return null;

        int count = Math.Min((int)rx[2], MaxAnalogEntries);
        var config = new KeychronAnalogConfig { Count = count };
        for (int i = 0; i < count; i++)
        {
            int o = 3 + i * AnalogEntryLength;
            var entry = rx.AsSpan(o, AnalogEntryLength);
            config.Switches.Add(new KeychronAnalogSwitch
            {
                Index = entry[0],
                DeadBand = (ushort)ReadLe16(entry, 1),
                PercentPoint = (ushort)ReadLe16(entry, 3),
                PressRaw = (ushort)ReadLe16(entry, 5),
                ReleaseRaw = (ushort)ReadLe16(entry, 7),
                PercentValue = entry[9],
                ScaleValue = (ushort)ReadLe16(entry, 10),
                ModeByte = entry[12],
                RapidTriggerRaw = (ushort)ReadLe16(entry, 13),
                RapidTriggerReleaseRaw = (ushort)ReadLe16(entry, 15),
                Raw = entry.ToArray(),
            });
        }
        return config;
    }

    /// <summary>档位 1..12 → 原始 10..65（0.10..0.65mm）。</summary>
    public static int LevelToPressRaw(int level) => Math.Clamp(level, 1, 12) * 5 + 5;

    /// <summary>档位 1..11 → 原始 5..55（0.05..0.55mm）。</summary>
    public static int LevelToRapidTriggerRaw(int level) => Math.Clamp(level, 1, 11) * 5;

    /// <summary>RT 原始值上限为 65-press，避免触发点越过释放点。</summary>
    public static int ClampRapidTriggerRaw(int rtRaw, int pressRaw)
        => Math.Clamp(rtRaw, 5, Math.Max(5, 65 - pressRaw));

    /// <summary>
    /// 只覆写显式传入的字段，其余字节（含 deadBand / percentValue / RT 释放值 / 保留区）
    /// 原样保留，供 cmd=85 读改写使用。
    /// </summary>
    public static byte[] UpdateAnalogEntry(
        ReadOnlySpan<byte> rawEntry,
        int? actuationLevel = null,
        int? rapidTriggerLevel = null,
        bool? rapidTriggerEnabled = null,
        int? triggerMode = null)
    {
        if (rawEntry.Length < AnalogEntryLength)
            throw new ArgumentException("Analog entry must be 22 bytes.", nameof(rawEntry));

        var e = rawEntry[..AnalogEntryLength].ToArray();
        int press = ReadLe16(e, 5);
        bool pressChanged = false;

        if (actuationLevel is { } level)
        {
            press = LevelToPressRaw(level);
            pressChanged = true;
            WriteLe16(e, 5, press);
            // 释放点固定落后按压点 10 个原始单位，且不低于 5。
            WriteLe16(e, 7, Math.Max(5, press - 10));
        }

        if (rapidTriggerLevel is { } rtLevel)
        {
            int rtRaw = ClampRapidTriggerRaw(LevelToRapidTriggerRaw(rtLevel), press);
            WriteLe16(e, 13, rtRaw);
            WriteLe16(e, 15, rtRaw);
        }
        else if (pressChanged)
        {
            // 按压点变化后，原有 RT 值仍需满足 <= 65-press。
            int rtPress = ClampRapidTriggerRaw(ReadLe16(e, 13), press);
            int rtRelease = ClampRapidTriggerRaw(ReadLe16(e, 15), press);
            WriteLe16(e, 13, rtPress);
            WriteLe16(e, 15, rtRelease);
        }

        if (rapidTriggerEnabled is { } rtEnabled)
            e[12] = (byte)(((rtEnabled ? 1 : 0) << 4) | (e[12] & 0x0F));
        if (triggerMode is { } mode)
            e[12] = (byte)((e[12] & 0xF0) | (Math.Clamp(mode, 0, 0x0F)));

        return e;
    }

    // ── TurboLink 底座 ─────────────────────────────────────────────────────

    public sealed record KeychronDockLight(int Mode, byte Brightness, byte Speed, byte R, byte G, byte B);

    /// <summary>0xB5 cmd=32：实机格式 rx[5]=模式(0..3), rx[6]=亮度, rx[7]=速度, rx[8..10]=RGB。</summary>
    public static KeychronDockLight? ParseDockLightFull(byte[]? raw)
    {
        var rx = NormalizeReply(raw);
        if (rx == null || rx.Length < 11 || rx[1] != CmdB5DockLightGet || rx[5] > 3)
            return null;
        return new KeychronDockLight(rx[5], rx[6], rx[7], rx[8], rx[9], rx[10]);
    }

    /// <summary>0xB5 cmd=32：返回灯光模式 0..3，越界视为未知。</summary>
    public static int? ParseDockLight(byte[]? raw) => ParseDockLightFull(raw)?.Mode;

    /// <summary>0xB5 cmd=42：充电指示灯位于 rx[5]，1=ON / 2=OFF。</summary>
    public static int? ParseChargeLed(byte[]? raw)
    {
        var rx = NormalizeReply(raw);
        return rx != null && rx.Length >= 6 && rx[1] == CmdB5ChargeLedGet && rx[5] is 1 or 2 ? rx[5] : null;
    }

    // ── 型号 ────────────────────────────────────────────────────────────────

    public static string ResolveModelName(ushort pid, string? rawName, ushort? pairedPid = null)
    {
        string? clean = CleanName(rawName);
        if (pid == PidTurboLinkDock && pairedPid == PidWired &&
            (clean == null || clean.Contains("TurboLink", StringComparison.OrdinalIgnoreCase)))
        {
            return "Keychron G6 HE 8K";
        }
        if (clean != null) return clean;
        return pid switch
        {
            PidWired => "Keychron G6 HE 8K",
            PidTurboLinkDock => "Keychron TurboLink 8K",
            _ => $"Keychron {pid:X4}",
        };
    }

    private static string? CleanName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return null;
        string name = rawName.Trim();
        foreach (string suffix in new[] { " Dongle", " Receiver", " RECEIVER", " 8K Receiver", " 8K RECEIVER" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                name = name[..^suffix.Length].Trim();
        }
        if (name.Length == 0 ||
            name.Equals("Receiver", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Dongle", StringComparison.OrdinalIgnoreCase))
            return null;
        return name;
    }

    // ── 小工具 ──────────────────────────────────────────────────────────────

    private static int ReadLe16(ReadOnlySpan<byte> buf, int offset)
        => buf[offset] | (buf[offset + 1] << 8);

    private static void WriteLe16(Span<byte> buf, int offset, int value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
    }
}
