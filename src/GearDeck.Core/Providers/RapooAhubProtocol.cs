using HidSharp;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>
/// Rapoo A-Hub 2.0 私有协议（nRF54L / LM20RT，VID 0x24AE）：
/// - 0xFF00:0x000E Output 33B 命令帧：0x06 / conn / 0xA4(A4 读) / 0xA5(写) / len / addr LE32 / data；
/// - 0xFF00:0x000F Feature 33B 应答帧：首字节 0x08 时 ACK 位于 buf[1]，Windows 直返 ACK 时位于 buf[0]；
/// - 0xFF00:0x0002 Input 0x07 实时状态：连接协议、DPI、电量、回报率、配置槽位等。
/// 本类只做无副作用的组包 / 解包、字段映射与短生命周期 HID 读写；打开即用完释放，不长期占用通道。
/// </summary>
public static class RapooAhubProtocol
{
    public const ushort RapooVid = 0x24AE;

    public const int FrameLength = 33;
    public const int MaxEepromData = FrameLength - 8;

    public const byte ConfigReportId = 0x06;
    public const byte AnswerReportId = 0x08;
    public const byte StatusReportId = 0x07;

    public const byte CmdFirmwareVersion = 0xA3;
    public const byte CmdRead = 0xA4;
    public const byte CmdWrite = 0xA5;
    public const byte CmdBattery = 0xAA;

    public const byte AckOk = 0x01;
    public const byte AckBusy = 0x02;

    public const byte ConnReceiver = 0xA5;
    public const byte ConnWired = 0xFF;

    // ── 全局 EEPROM ───────────────────────────────────────────────────────────
    /// <summary>当前板载配置槽位（0..7）。</summary>
    public const uint AddrProfile = 0x010C;

    /// <summary>RF 传输协议（0=Turbo，2=Initial）。</summary>
    public const uint AddrRfProtocol = 0x0060;

    public const uint ProfileBase = 0x0600;
    public const uint ProfileStride = 0x0400;

    // ── 配置块内偏移 ──────────────────────────────────────────────────────────
    public const int OffReportRate = 640;
    public const int OffKeyScanRate = 641;
    public const int OffLod = 644;
    public const int OffMotionSync = 645;
    public const int OffDpiX = 648;
    public const int OffEnableGear = 662;
    public const int OffActiveStage = 664;
    public const int OffDebounce = 704;
    public const int OffLiftDelay = 705;
    public const int OffSleepMinutes = 706;
    public const int OffLinearRipple = 707;
    public const int OffSensorAngle = 708;
    public const int OffGlassTracking = 709;
    public const int OffDpiY = 712;
    public const int OffRfBoost = 728;
    public const int OffLowBatLed = 729;
    public const int OffSensorModes = 732;

    public const int OffRtLeftSwitch = 740;
    public const int OffRtLeftTravel = 744;
    public const int OffRtLeftRt = 745;
    public const int OffRtRightSwitch = 748;
    public const int OffRtRightTravel = 752;
    public const int OffRtRightRt = 753;
    public const int OffRtLeftVibPress = 756;
    public const int OffRtLeftVibRelease = 757;
    public const int OffRtVibType = 758;
    public const int OffRtRightVibPress = 760;
    public const int OffRtRightVibRelease = 761;

    public const int DpiStageSlots = 7;
    public const int MaxOnboardProfiles = 8;
    public const int MaxSensorModes = 7;

    public static readonly int[] SupportedPollingRates = [125, 250, 500, 1000, 2000, 4000, 8000];
    public static readonly int[] SupportedSleepSeconds = [120, 300, 600, 1200, 1800, 3600, 7200];
    public static readonly int[] ButtonSlotIndices = [0, 1, 2, 5, 6, 13];

    private static readonly Dictionary<ushort, string> ModelNames = new()
    {
        [0x4B21] = "VT2 RT MASTER V2",
        [0x1B21] = "VT2 RT MASTER V2",
        [0x145A] = "VT2 RT MASTER V2",
        [0x4B20] = "VT2 RT V2",
        [0x1B20] = "VT2 RT V2",
        [0x4B09] = "VT2 MAX V2",
        [0x1B09] = "VT2 MAX V2",
        [0x4675] = "VT2 MAX MASTER V2",
        [0x1475] = "VT2 MAX MASTER V2",
        [0x4B0A] = "VT1S MAX V2",
        [0x1B0A] = "VT1S MAX V2",
        [0x4B06] = "VT3 MAX V2",
        [0x1B06] = "VT3 MAX V2",
        [0x4B05] = "VT7 MAX V2",
        [0x1B05] = "VT7 MAX V2",
        [0x4B08] = "VT9 MAX V2",
        [0x1B08] = "VT9 MAX V2",
    };

    // ── 识别 ──────────────────────────────────────────────────────────────────

    /// <summary>0xFF00:0x000E 至少 33B Output，且 0xFF00:0x000F 至少 33B Feature。</summary>
    public static bool IsAhubDevice(List<HidDevice> ifaces)
        => ifaces.Any(d => HidSafe.PrimaryUsage(d) == (0xFF00, 0x000E) && HidSafe.MaxOutputLen(d) >= 33)
           && ifaces.Any(d => HidSafe.PrimaryUsage(d) == (0xFF00, 0x000F) && HidSafe.MaxFeatureLen(d) >= 33);

    public static bool IsRtModel(ushort pid)
        => pid is 0x4B21 or 0x1B21 or 0x4B20 or 0x1B20 or 0x145A;

    /// <summary>0x4405 或 0x4xxx（bit12..15 == 0x4）视为有线型号。</summary>
    public static bool IsWiredPid(ushort pid)
        => pid == 0x4405 || (pid & 0xF000) == 0x4000;

    public static bool TryLookupModelName(ushort pid, out string modelName)
    {
        if (ModelNames.TryGetValue(pid, out string? name))
        {
            modelName = name;
            return true;
        }
        modelName = $"Rapoo {pid:X4}";
        return false;
    }

    public static string? TryLookupModelName(ushort pid)
        => ModelNames.TryGetValue(pid, out string? name) ? name : null;

    // ── 33B EEPROM 命令帧 ────────────────────────────────────────────────────

    /// <summary>通用 33B 短命令帧：0x06 / conn / cmd / arg。</summary>
    public static byte[] BuildRawCommand(byte conn, byte cmd, byte arg = 0)
    {
        var pkt = new byte[FrameLength];
        pkt[0] = ConfigReportId;
        pkt[1] = conn;
        pkt[2] = cmd;
        pkt[3] = arg;
        return pkt;
    }

    /// <summary>从 0xA3(固件信息) 应答提取已配对鼠标的真实 USB PID（位于 payload[1..3] LE16）。</summary>
    public static ushort? ParsePairedPidFromFirmwareAnswer(ReadOnlySpan<byte> buf)
    {
        int offset = buf.Length > 0 && buf[0] == AnswerReportId ? 1 : 0;
        if (buf.Length < offset + 7 || buf[offset] != AckOk)
            return null;
        ushort paired = (ushort)ReadLe16(buf, offset + 5);
        return paired is > 0 and < 0xFFFF ? paired : null;
    }

    /// <summary>从 0xA5 0xAA 0x01 主动电量应答提取电量与充电状态。</summary>
    public static (int BatPercent, bool Charging)? ParseActiveBatteryAnswer(ReadOnlySpan<byte> buf)
    {
        int offset = buf.Length > 0 && buf[0] == AnswerReportId ? 1 : 0;
        if (buf.Length < offset + 3 || buf[offset] != AckOk)
            return null;
        byte marker = buf[offset + 1];
        byte pct = buf[offset + 2];
        return marker is 1 or 2 && pct <= 100 ? (pct, marker == 2) : null;
    }

    /// <summary>从 19B 状态包提取有效电量；无线正常放电且已连接时固件偶发上报 batStatus=0。</summary>
    public static (int BatPercent, bool Charging)? ExtractBatteryFromStatus(RapooAhubStatus status)
    {
        if (status.BatStatus is >= 1 and <= 3 && status.BatPercent <= 100)
            return (status.BatPercent, status.BatStatus == 2);
        if (status.ConProtocol == 0 && status.RfConnected && status.BatStatus == 0 && status.BatPercent is >= 1 and <= 100)
            return (status.BatPercent, false);
        return null;
    }

    /// <summary>读取帧：0x06 / conn / 0xA4 / len / addr LE32。</summary>
    public static byte[] BuildReadEeprom(byte conn, uint addr, byte len)
    {
        var pkt = new byte[FrameLength];
        pkt[0] = ConfigReportId;
        pkt[1] = conn;
        pkt[2] = CmdRead;
        pkt[3] = Math.Min(len, (byte)MaxEepromData);
        WriteLe32(pkt, 4, addr);
        return pkt;
    }

    /// <summary>写入帧：0x06 / conn / 0xA5 / len / addr LE32 / data（最多 25B）。</summary>
    public static byte[] BuildWriteEeprom(byte conn, uint addr, ReadOnlySpan<byte> data)
    {
        var pkt = new byte[FrameLength];
        pkt[0] = ConfigReportId;
        pkt[1] = conn;
        pkt[2] = CmdWrite;
        int copy = Math.Min(data.Length, MaxEepromData);
        pkt[3] = (byte)copy;
        WriteLe32(pkt, 4, addr);
        if (copy > 0)
            data[..copy].CopyTo(pkt.AsSpan(8));
        return pkt;
    }

    /// <summary>
    /// 解析 Feature 应答：首字节 0x08 时 offset=1，Windows 直返 ACK 时 offset=0；
    /// ack 0x01=Ok、0x02=Busy，payload 从 offset+4 开始。
    /// </summary>
    public static (bool Ok, bool IsBusy, byte[] Payload) DecodeFeatureAnswer(ReadOnlySpan<byte> buf)
    {
        int offset = buf.Length > 0 && buf[0] == AnswerReportId ? 1 : 0;
        if (buf.Length < offset + 4)
            return (false, false, []);
        byte ack = buf[offset];
        return (ack == AckOk, ack == AckBusy, buf[(offset + 4)..].ToArray());
    }

    // ── 状态上报 ──────────────────────────────────────────────────────────────

    /// <summary>19B Input 0x07；可带前导 0x07。</summary>
    public sealed record RapooAhubStatus
    {
        /// <summary>低 4 位：0=2.4G，2=USB。</summary>
        public int ConProtocol { get; init; }
        public int CpiStage { get; init; }
        public int DpiX { get; init; }
        public int DpiY { get; init; }
        /// <summary>1..3 有效，2=充电中。</summary>
        public int BatStatus { get; init; }
        public int BatPercent { get; init; }
        public int KeyScanRate { get; init; }
        public int PollRateCode { get; init; }
        public int ActiveProfile { get; init; }
        public ushort UsbPid { get; init; }
        public int SensorMode { get; init; }
        public bool RfConnected { get; init; }
        public int RfRssi { get; init; }
    }

    public static RapooAhubStatus? ParseStatusReport(ReadOnlySpan<byte> buf)
    {
        int offset = buf.Length > 0 && buf[0] == StatusReportId ? 1 : 0;
        if (buf.Length < offset + 18)
            return null;

        var b = buf.Slice(offset, 18);
        return new RapooAhubStatus
        {
            ConProtocol = b[0] & 0x0F,
            CpiStage = b[1],
            DpiX = ReadLe16(b, 2),
            DpiY = ReadLe16(b, 4),
            BatStatus = b[6],
            BatPercent = b[7],
            KeyScanRate = b[9],
            PollRateCode = b[10],
            ActiveProfile = b[11],
            UsbPid = (ushort)ReadLe16(b, 12),
            SensorMode = b[16],
            RfConnected = (b[17] & 0x80) != 0,
            RfRssi = b[17] & 0x7F,
        };
    }

    // ── 回报率 / 传感器性能档位 ───────────────────────────────────────────────

    public static int? DecodePollingRateHz(byte code) => code switch
    {
        0x08 => 125,
        0x04 => 250,
        0x02 => 500,
        0x01 => 1000,
        0x84 => 2000,
        0x82 => 4000,
        0x81 => 8000,
        _ => null,
    };

    public static byte? EncodePollingRateCode(int hz) => hz switch
    {
        125 => 0x08,
        250 => 0x04,
        500 => 0x02,
        1000 => 0x01,
        2000 => 0x84,
        4000 => 0x82,
        8000 => 0x81,
        _ => null,
    };

    /// <summary>0..6 对应 125 / 250 / 500 / 1000 / 2000 / 4000 / 8000 Hz。</summary>
    public static int? PollingRateSlotIndex(int hz) => hz switch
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

    /// <summary>不同回报率下允许写入的传感器性能档位。</summary>
    public static int[] GetValidSensorModes(int hz) => hz switch
    {
        125 or 250 => [1, 0],
        500 => [2, 1, 0],
        1000 => [5, 4, 3, 2, 1],
        2000 => [5, 4, 3, 2],
        4000 or 8000 => [5, 4, 3],
        _ => [],
    };

    // ── 直线修正 / 波纹修正（低有效） ─────────────────────────────────────────

    public static (bool AngleSnapping, bool RippleControl) DecodeLinearRipple(byte raw)
        => ((raw & 0x01) == 0, (raw & 0x02) == 0);

    public static byte EncodeLinearRipple(bool angleSnapping, bool rippleControl)
        => (byte)((angleSnapping ? 0 : 0x01) | (rippleControl ? 0 : 0x02));

    // ── 4B 按键动作 ──────────────────────────────────────────────────────────

    public const byte ActionDisabled = 1;
    public const byte ActionCombo = 2;
    public const byte ActionMouse = 3;
    public const byte ActionMedia = 4;
    public const byte ActionDpi = 8;
    public const byte ActionDiy = 10;

    private static readonly (byte Bit, string Label)[] MouseBits =
    [
        (0x01, "鼠标左键"),
        (0x02, "鼠标右键"),
        (0x04, "鼠标中键"),
        (0x08, "鼠标侧键4 (后退)"),
        (0x10, "鼠标侧键5 (前进)"),
    ];

    private static readonly (byte Code, string Label)[] DpiActions =
    [
        (0x01, "DPI 1"),
        (0x02, "DPI 2"),
        (0x03, "DPI 3"),
        (0x04, "DPI 4"),
        (0x05, "DPI +"),
        (0x06, "DPI -"),
    ];

    private static readonly (ushort Code, string Label)[] MediaActions =
    [
        (0x00B3, "播放"),
        (0x00B4, "暂停"),
        (0x00B5, "下一曲"),
        (0x00B6, "上一曲"),
        (0x00B7, "停止"),
        (0x00CD, "播放/暂停"),
        (0x00E2, "静音"),
        (0x00E9, "音量 +"),
        (0x00EA, "音量 -"),
        (0x018A, "浏览器主页"),
        (0x0192, "计算器"),
        (0x0194, "我的电脑"),
        (0x0221, "搜索"),
        (0x0223, "浏览器后退"),
        (0x0224, "浏览器前进"),
        (0x006F, "亮度 +"),
        (0x0070, "亮度 -"),
    ];

    public const string DisabledAction = "禁用按键";
    public const string DiyAction = "DIY 键";

    public static readonly IReadOnlyList<string> SelectableButtonActions = BuildSelectableActions();

    public static string DecodeButtonAction(ReadOnlySpan<byte> b4)
    {
        if (b4.Length < 4)
            return "未知动作";

        switch (b4[0])
        {
            case ActionMouse:
            {
                byte mask = b4[2];
                if (mask == 0) return "无动作";
                var labels = new List<string>();
                foreach (var (bit, label) in MouseBits)
                    if ((mask & bit) != 0)
                        labels.Add(label);
                return labels.Count > 0 ? string.Join(" + ", labels) : $"鼠标 0x{mask:X2}";
            }
            case ActionDpi:
            {
                byte code = b4[2];
                foreach (var (known, label) in DpiActions)
                    if (known == code)
                        return label;
                return code is >= 1 and <= 4 ? $"DPI {code}" : $"DPI 0x{code:X2}";
            }
            case ActionMedia:
            {
                ushort code = (ushort)((b4[2] << 8) | b4[3]);
                foreach (var (known, label) in MediaActions)
                    if (known == code)
                        return label;
                return $"多媒体 0x{code:X4}";
            }
            case ActionCombo:
            {
                byte key = b4[1];
                byte mods = b4[2];
                if (key == 0 && mods == 0) return "未设置";
                return HidKeyCatalog.FormatModifiersAndKey(mods, key);
            }
            case 0:
            {
                byte key = b4[2];
                return key == 0 ? "未设置" : HidKeyCatalog.DescribeKeyCode(key);
            }
            case ActionDiy:
                return b4[2] == 0 ? DiyAction : $"{DiyAction} {b4[2]}";
            case ActionDisabled:
                return DisabledAction;
            default:
                return $"未知动作 (0x{b4[0]:X2})";
        }
    }

    public static bool TryEncodeButtonAction(string action, out byte[] b4)
    {
        b4 = [];
        if (string.IsNullOrWhiteSpace(action))
            return false;

        string text = action.Trim();

        foreach (var (bit, label) in MouseBits)
        {
            if (Matches(text, label) || Matches(text, MouseShortLabel(bit)))
            {
                b4 = [ActionMouse, 0, bit, 0];
                return true;
            }
        }

        foreach (var (code, label) in DpiActions)
        {
            if (Matches(text, label) || Matches(text, label.Replace(" ", "")) || Matches(text, $"DPI 档位 {code}"))
            {
                b4 = [ActionDpi, 0, code, 0];
                return true;
            }
        }

        if (Matches(text, DisabledAction) || Matches(text, "禁用") || Matches(text, "无动作"))
        {
            b4 = [ActionDisabled, 0, 0, 0];
            return true;
        }

        if (Matches(text, DiyAction) || Matches(text, "DIY键") || Matches(text, "DIY"))
        {
            b4 = [ActionDiy, 0, 0, 0];
            return true;
        }

        foreach (var (code, label) in MediaActions)
        {
            if (Matches(text, label))
            {
                b4 = [ActionMedia, 0, (byte)(code >> 8), (byte)(code & 0xFF)];
                return true;
            }
        }

        if (text.StartsWith("多媒体 0x", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(text[6..], System.Globalization.NumberStyles.HexNumber, null, out ushort rawMedia))
        {
            b4 = [ActionMedia, 0, (byte)(rawMedia >> 8), (byte)(rawMedia & 0xFF)];
            return true;
        }

        if (TryEncodeKeyboard(text, out byte usage, out byte mods))
        {
            if (mods == 0)
                b4 = [0, 0, usage, 0];
            else
                b4 = [ActionCombo, usage, mods, 0];
            return true;
        }

        return false;
    }

    private static string MouseShortLabel(byte bit) => bit switch
    {
        0x01 => "左键",
        0x02 => "右键",
        0x04 => "中键",
        0x08 => "后退",
        0x10 => "前进",
        _ => "",
    };

    private static bool Matches(string text, string label)
        => string.Equals(text, label, StringComparison.OrdinalIgnoreCase);

    private static bool TryEncodeKeyboard(string text, out byte usage, out byte mods)
    {
        usage = 0;
        mods = 0;

        if (HidKeyCatalog.TryParseKeyboardBinding(text, out mods, out usage) && usage != 0)
            return true;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 2)
        {
            byte comboMods = 0;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                byte? bit = parts[i].ToLowerInvariant() switch
                {
                    "ctrl" or "control" => HidKeyCatalog.ModLeftCtrl,
                    "shift" => HidKeyCatalog.ModLeftShift,
                    "alt" => HidKeyCatalog.ModLeftAlt,
                    "win" or "meta" => HidKeyCatalog.ModLeftWin,
                    _ => null,
                };
                if (bit == null)
                    return false;
                comboMods |= bit.Value;
            }

            if (TryFindKey(parts[^1], out usage))
            {
                mods = comboMods;
                return true;
            }
            return false;
        }

        return TryFindKey(text, out usage);
    }

    private static bool TryFindKey(string label, out byte usage)
    {
        foreach (var key in HidKeyCatalog.AllKeys)
        {
            if (Matches(label, key.Label))
            {
                usage = key.Usage;
                return true;
            }
        }
        usage = 0;
        return false;
    }

    private static IReadOnlyList<string> BuildSelectableActions()
    {
        var list = new List<string>();
        foreach (var (_, label) in MouseBits)
            list.Add(label);
        foreach (var (_, label) in DpiActions)
            list.Add(label);
        list.Add(DisabledAction);
        list.Add(DiyAction);
        foreach (var (_, label) in MediaActions)
            list.Add(label);
        foreach (var key in HidKeyCatalog.AllKeys)
        {
            if (!list.Contains(key.Label))
                list.Add(key.Label);
        }
        return list;
    }

    // ── HID 读写 ─────────────────────────────────────────────────────────────

    /// <summary>无线接收器模式下查询已配对鼠标的真实 USB PID（约 15ms）；有线直返自身 PID。</summary>
    public static ushort? QueryPairedMousePid(List<HidDevice> ifaces, ushort pid)
    {
        if (pid != 0 && IsWiredPid(pid))
            return pid;
        if (!TryOpenConfigPair(ifaces, out HidChannel? ch, out RawHidFeature? raw))
            return null;
        using (ch)
        using (raw)
            return QueryPairedMousePid(ch!, raw!, ConnReceiver);
    }

    /// <summary>优先通过 0xA5 0xAA 0x01（约 15ms）查询无线电量，回退 0xFF00:0x0002 心跳上报。</summary>
    public static (int BatPercent, bool Charging)? QueryBattery(List<HidDevice> ifaces, ushort pid = 0)
    {
        if ((pid == 0 || !IsWiredPid(pid)) && TryOpenConfigPair(ifaces, out HidChannel? ch, out RawHidFeature? raw))
        {
            using (ch)
            using (raw)
            {
                if (TryQueryActiveBattery(ch!, raw!, ConnReceiver) is { } activeHit)
                    return activeHit;
            }
        }

        RapooAhubStatus? status = TryReadStatus(ifaces, attempts: 7, timeoutMs: 500);
        return status != null ? ExtractBatteryFromStatus(status) : null;
    }

    public static DeviceTuningCapabilities QueryCapabilities(string deviceId, ushort pid, List<HidDevice> ifaces, string? modelName)
    {
        var caps = new DeviceTuningCapabilities { DeviceId = deviceId };
        RapooAhubStatus? status = TryReadStatus(ifaces, attempts: 1, timeoutMs: 120);

        if (!TryOpenConfigPair(ifaces, out HidChannel? ch, out RawHidFeature? raw))
        {
            caps.IsOnline = status != null;
            caps.StatusMessage = status != null
                ? $"{ResolveName(pid, modelName)} · 状态在线，但未找到 A-Hub 配置接口。"
                : "未检测到 Rapoo A-Hub 0xFF00:0x000E / 0x000F 配置通道。";
            return caps;
        }

        using (ch)
        using (raw)
        {
            byte conn = IsWiredPid(pid) ? ConnWired : ConnReceiver;
            ushort effectivePid = IsWiredPid(pid)
                ? pid
                : (QueryPairedMousePid(ch!, raw!, conn) ?? (status is { UsbPid: > 0 and < 0xFFFF } ? status.UsbPid : pid));
            bool lm20rt = IsRtModel(effectivePid) || IsRtModel(pid);

            byte[]? profBlk = ReadBlock(ch!, raw!, AddrProfile, 1, conn);
            int profile = profBlk is { Length: >= 1 } && profBlk[0] < MaxOnboardProfiles
                ? profBlk[0]
                : (status?.ActiveProfile ?? 0);
            profile = Math.Clamp(profile, 0, MaxOnboardProfiles - 1);

            uint basis = ProfileBase + (uint)profile * ProfileStride;
            byte[]? cfgA = ReadBlock(ch!, raw!, basis + OffReportRate, 6, conn);
            byte[]? dpiXBlk = ReadBlock(ch!, raw!, basis + OffDpiX, DpiStageSlots * 2, conn);
            byte[]? gearBlk = ReadBlock(ch!, raw!, basis + OffEnableGear, 3, conn);
            byte[]? advBlk = ReadBlock(ch!, raw!, basis + OffDebounce, 6, conn);
            byte[]? dpiYBlk = ReadBlock(ch!, raw!, basis + OffDpiY, DpiStageSlots * 2, conn);
            byte[]? extBlk = ReadBlock(ch!, raw!, basis + OffRfBoost, 11, conn);
            byte[]? rtBlk = lm20rt ? ReadBlock(ch!, raw!, basis + OffRtLeftSwitch, 22, conn) : null;
            byte[]? rfBlk = ReadBlock(ch!, raw!, AddrRfProtocol, 1, conn);

            bool anyEeprom = cfgA != null || dpiXBlk != null || advBlk != null || extBlk != null;
            if (!anyEeprom && status == null)
            {
                caps.StatusMessage = "Rapoo A-Hub 鼠标休眠或未响应 EEPROM / 状态读取，请晃动唤醒后重试。";
                return caps;
            }

            caps.IsOnline = true;

            int minDpi = lm20rt ? 10 : 50;
            int maxDpi = lm20rt ? 60000 : 45000;
            int dpiStep = lm20rt ? 10 : 50;
            int activeStage = gearBlk is { Length: >= 3 } ? gearBlk[2] : (status?.CpiStage ?? 0);
            activeStage = Math.Clamp(activeStage, 0, DpiStageSlots - 1);

            // ── 板载配置 ─────────────────────────────────────────────────────
            caps.OnboardProfileCount = MaxOnboardProfiles;
            caps.ActiveOnboardProfile = profile;
            caps.OnboardProfileNames = Enumerable.Range(1, MaxOnboardProfiles)
                .Select(i => $"板载配置 {i}")
                .ToList();

            // ── DPI ─────────────────────────────────────────────────────────
            caps.SupportsDpi = true;
            caps.SupportsIndependentXY = true;
            caps.SupportsDpiStagesWrite = true;
            caps.MinDpi = minDpi;
            caps.MaxDpi = maxDpi;
            caps.DpiStep = dpiStep;

            int enabledCount = gearBlk is { Length: >= 1 } ? Math.Clamp(gearBlk[0] + 1, 1, DpiStageSlots) : DpiStageSlots;
            var stages = new List<(int X, int Y)>();
            for (int i = 0; i < enabledCount; i++)
            {
                int x = dpiXBlk is { Length: >= DpiStageSlots * 2 } ? ReadLe16(dpiXBlk, i * 2) : 0;
                int y = dpiYBlk is { Length: >= DpiStageSlots * 2 } ? ReadLe16(dpiYBlk, i * 2) : 0;
                if (i == activeStage)
                {
                    if (x == 0 && status != null) x = status.DpiX;
                    if (y == 0 && status != null) y = status.DpiY;
                    if (x == 0) x = 800;
                    if (y == 0) y = x;
                }
                if (x == 0 && y == 0)
                    x = y = 800;
                stages.Add((ClampDpi(x, minDpi, maxDpi), ClampDpi(y, minDpi, maxDpi)));
            }

            if (stages.Count == 0 && status != null)
                stages.Add((ClampDpi(status.DpiX, minDpi, maxDpi), ClampDpi(status.DpiY, minDpi, maxDpi)));

            caps.DpiStages = stages;
            caps.ActiveDpiStage = Math.Clamp(activeStage, 0, Math.Max(0, stages.Count - 1));
            if (caps.DpiStages.Count > 0)
            {
                caps.CurrentDpiX = caps.DpiStages[caps.ActiveDpiStage].X;
                caps.CurrentDpiY = caps.DpiStages[caps.ActiveDpiStage].Y;
            }

            // ── 回报率 / 性能模式 ────────────────────────────────────────────
            int? pollHz = cfgA is { Length: >= 1 } ? DecodePollingRateHz(cfgA[0]) : null;
            if (pollHz == null && status != null)
                pollHz = DecodePollingRateHz((byte)status.PollRateCode);

            caps.SupportedPollingRates = [.. SupportedPollingRates];
            if (pollHz is { } hz)
            {
                caps.CurrentPollingRate = hz;
                int[] validModes = GetValidSensorModes(hz);
                if (validModes.Length == 0)
                    validModes = [5, 4, 3, 2, 1, 0];

                int? pollSlot = PollingRateSlotIndex(hz);
                int currentMode = (extBlk is { Length: >= 4 + MaxSensorModes } && pollSlot is { } ps)
                    ? extBlk[4 + ps]
                    : (status?.SensorMode ?? validModes[0]);
                var modes = validModes.ToList();
                if (!modes.Contains(currentMode))
                    modes.Add(currentMode);

                caps.SupportedPerformanceModes = modes
                    .Select(code => new PerformanceModeOption(code, SensorModeLabel(code)))
                    .ToList();
                caps.CurrentPerformanceMode = currentMode;
            }

            // ── LOD / 移动同步 ───────────────────────────────────────────────
            if (cfgA is { Length: >= 6 })
            {
                caps.SupportedLodOptions = Enumerable.Range(1, 11)
                    .Select(level => new LodOption(level, LodLabel(level)))
                    .ToList();
                caps.CurrentLod = Math.Clamp((int)cfgA[4], 1, 11);
                caps.SupportsMotionSync = true;
                caps.MotionSync = cfgA[5] != 0;
            }

            // ── 高级参数（防抖 / 休眠 / 角度 / 直线波纹 / 玻璃） ─────────────
            if (advBlk is { Length: >= 6 })
            {
                caps.SupportsDebounce = true;
                caps.MaxDebounceMs = 32;
                caps.CurrentDebounceMs = Math.Clamp((int)advBlk[0], 0, 32);

                caps.SupportsSleepTimeout = true;
                caps.MinSleepSeconds = 120;
                caps.MaxSleepSeconds = 7200;
                caps.SupportedSleepSeconds = [.. SupportedSleepSeconds];
                caps.CurrentSleepSeconds = Math.Clamp(advBlk[2] * 60, 120, 7200);

                (bool angleSnapping, bool rippleControl) = DecodeLinearRipple(advBlk[3]);
                caps.SupportsAngleSnapping = true;
                caps.AngleSnapping = angleSnapping;
                caps.SupportsRippleControl = true;
                caps.RippleControl = rippleControl;

                caps.SupportsAngleTuning = true;
                caps.AngleTuningDeg = Math.Clamp((int)(sbyte)advBlk[4], -30, 30);

                caps.FeatureToggles.Add(new DeviceFeatureToggle(
                    "rapoo_glass_tracking", "玻璃表面追踪", advBlk[5] != 0,
                    "优化玻璃等光滑表面的传感器追踪"));
            }

            // ── 扩展开关 ─────────────────────────────────────────────────────
            if (extBlk is { Length: >= 2 })
            {
                caps.FeatureToggles.Add(new DeviceFeatureToggle(
                    "rapoo_rf_boost", "RF 信号增强", extBlk[0] != 0,
                    "增强 2.4G 无线连接稳定性"));
                caps.FeatureToggles.Add(new DeviceFeatureToggle(
                    "rapoo_low_bat_led", "低电量指示灯", extBlk[1] != 0,
                    "电量过低时点亮指示灯"));
            }

            // ── 选项组 ───────────────────────────────────────────────────────
            if (cfgA is { Length: >= 2 })
            {
                int scanRate = cfgA[1];
                var scanOptions = new List<LodOption>
                {
                    new(3, "1000 Hz"),
                    new(4, "2000 Hz"),
                    new(5, "4000 Hz"),
                    new(6, "8000 Hz"),
                };
                if (!scanOptions.Any(o => o.Code == scanRate))
                    scanOptions.Add(new LodOption(scanRate, $"档位 {scanRate}"));
                caps.ChoiceGroups.Add(new DeviceChoiceGroup(
                    "rapoo_key_scan_rate", "按键扫描率", scanRate, scanOptions,
                    "鼠标板载按键扫描采样率"));
            }

            if (rfBlk is { Length: >= 1 })
            {
                int rfCode = rfBlk[0];
                var rfOptions = new List<LodOption>
                {
                    new(0, "Turbo"),
                    new(2, "Initial"),
                };
                if (!rfOptions.Any(o => o.Code == rfCode))
                    rfOptions.Add(new LodOption(rfCode, $"模式 {rfCode}"));
                caps.ChoiceGroups.Add(new DeviceChoiceGroup(
                    "rapoo_rf_protocol", "RF 传输协议", rfCode, rfOptions,
                    "0 = Turbo，2 = Initial"));
            }

            // ── LM20RT 模拟微动 / RT ─────────────────────────────────────────
            if (lm20rt && rtBlk is { Length: >= 22 })
            {
                bool leftRtOn = rtBlk[0] != 0;
                int leftTravel = Math.Clamp((int)rtBlk[4], 1, 10);
                int leftRt = Math.Clamp((int)rtBlk[5], 1, 10);
                bool rightRtOn = rtBlk[8] != 0;
                int rightTravel = Math.Clamp((int)rtBlk[12], 1, 10);
                int rightRt = Math.Clamp((int)rtBlk[13], 1, 10);
                int leftVibPress = Math.Clamp((int)rtBlk[16], 0, 10);
                int leftVibRelease = Math.Clamp((int)rtBlk[17], 0, 10);
                int vibType = rtBlk[18];
                int rightVibPress = Math.Clamp((int)rtBlk[20], 0, 10);
                int rightVibRelease = Math.Clamp((int)rtBlk[21], 0, 10);

                caps.SupportsAnalogSwitchTuning = true;
                caps.AnalogSwitchTechName = "LM20RT 磁感微动 & Rapid Trigger";
                caps.AnalogMaxActuation = 10;
                caps.AnalogMaxRapidTrigger = 10;
                caps.AnalogMaxHaptics = 10;
                caps.SupportsAnalogHapticsSwitch = false;

                caps.LeftAnalogButton = new AnalogButtonConfig(
                    ButtonIndex: 0,
                    Actuation: leftTravel,
                    RapidTriggerEnabled: leftRtOn,
                    RapidTrigger: leftRt,
                    HapticsEnabled: leftVibPress > 0 || leftVibRelease > 0,
                    Haptics: Math.Max(leftVibPress, leftVibRelease));

                caps.RightAnalogButton = new AnalogButtonConfig(
                    ButtonIndex: 1,
                    Actuation: rightTravel,
                    RapidTriggerEnabled: rightRtOn,
                    RapidTrigger: rightRt,
                    HapticsEnabled: rightVibPress > 0 || rightVibRelease > 0,
                    Haptics: Math.Max(rightVibPress, rightVibRelease));

                var vibOptions = new List<LodOption>
                {
                    new(0, "触感 1"),
                    new(1, "触感 2"),
                    new(2, "触感 3"),
                };
                if (!vibOptions.Any(o => o.Code == vibType))
                    vibOptions.Add(new LodOption(vibType, $"触感 {vibType + 1}"));
                caps.ChoiceGroups.Add(new DeviceChoiceGroup(
                    "rapoo_rt_tactile_type", "RT 触感类型", vibType, vibOptions,
                    "左右主键振动反馈类型"));
            }

            // ── 按键重映射 ───────────────────────────────────────────────────
            var availableActions = SelectableButtonActions.ToList();
            foreach (int slot in ButtonSlotIndices)
            {
                byte[]? actionBlk = ReadBlock(ch!, raw!, basis + (uint)(slot * 4), 4, conn);
                string current = actionBlk is { Length: >= 4 }
                    ? DecodeButtonAction(actionBlk)
                    : "默认";
                caps.ButtonBindings.Add(new ButtonBindingSlot(
                    slot, ButtonSlotName(slot), current, availableActions, IsReadOnly: slot == 0));
            }

            caps.StatusMessage = $"{ResolveName(effectivePid, modelName)} · Rapoo A-Hub 2.0 ({(IsWiredPid(pid) ? "有线" : "2.4G 无线")} · 配置 {profile + 1})";
            return caps;
        }
    }

    public static DeviceTuningResult ApplySettings(string deviceId, ushort pid, List<HidDevice> ifaces, string? modelName, DeviceTuningUpdate update)
    {
        if (!TryOpenConfigPair(ifaces, out HidChannel? ch, out RawHidFeature? raw))
            return new DeviceTuningResult(false, "无法打开 Rapoo A-Hub 配置通道。");

        byte conn = IsWiredPid(pid) ? ConnWired : ConnReceiver;
        bool lm20rt = IsRtModel(pid);

        var applied = new List<string>();
        var errors = new List<string>();

        using (ch)
        using (raw)
        {
            ushort effectivePid = IsWiredPid(pid) ? pid : (QueryPairedMousePid(ch!, raw!, conn) ?? pid);
            lm20rt = IsRtModel(effectivePid) || lm20rt;
            int minDpi = lm20rt ? 10 : 50;
            int maxDpi = lm20rt ? 60000 : 45000;
            int dpiStep = lm20rt ? 10 : 50;

            byte[]? profBlk = ReadBlock(ch!, raw!, AddrProfile, 1, conn);
            int profile = profBlk is { Length: >= 1 } && profBlk[0] < MaxOnboardProfiles
                ? profBlk[0]
                : 0;

            if (update.ActiveOnboardProfile is { } requestedProfile)
            {
                int target = Math.Clamp(requestedProfile, 0, MaxOnboardProfiles - 1);
                if (WriteBlock(ch!, raw!, AddrProfile, [(byte)target], conn))
                {
                    profile = target;
                    applied.Add($"板载配置 {target + 1}");
                }
                else
                {
                    errors.Add("板载配置");
                }
            }

            uint basis = ProfileBase + (uint)profile * ProfileStride;

            // ── DPI ─────────────────────────────────────────────────────────
            if (update.Dpi is not null || update.DpiStages is { Count: > 0 })
            {
                byte[]? xBlk = ReadBlock(ch!, raw!, basis + OffDpiX, DpiStageSlots * 2, conn);
                byte[]? yBlk = ReadBlock(ch!, raw!, basis + OffDpiY, DpiStageSlots * 2, conn);
                byte[]? gearBlk = ReadBlock(ch!, raw!, basis + OffEnableGear, 3, conn);

                if (xBlk is { Length: >= DpiStageSlots * 2 } && yBlk is { Length: >= DpiStageSlots * 2 })
                {
                    if (update.DpiStages is { Count: > 0 } newStages)
                    {
                        int count = Math.Clamp(newStages.Count, 1, DpiStageSlots);
                        for (int i = 0; i < count; i++)
                        {
                            WriteLe16(xBlk, i * 2, SnapDpi(newStages[i].X, minDpi, maxDpi, dpiStep));
                            WriteLe16(yBlk, i * 2, SnapDpi(newStages[i].Y, minDpi, maxDpi, dpiStep));
                        }
                        if (WriteBlock(ch!, raw!, basis + OffDpiX, xBlk[..(DpiStageSlots * 2)], conn)
                            && WriteBlock(ch!, raw!, basis + OffDpiY, yBlk[..(DpiStageSlots * 2)], conn))
                        {
                            WriteBlock(ch!, raw!, basis + OffEnableGear, [(byte)(count - 1)], conn);
                            applied.Add($"DPI 档位 × {count}");
                        }
                        else
                        {
                            errors.Add("DPI 档位");
                        }
                    }
                    else if (update.Dpi is { } dpi)
                    {
                        int idx = Math.Clamp(update.ActiveDpiStage ?? ReadActiveStage(ch!, raw!, basis, conn), 0, DpiStageSlots - 1);
                        WriteLe16(xBlk, idx * 2, SnapDpi(dpi.X, minDpi, maxDpi, dpiStep));
                        WriteLe16(yBlk, idx * 2, SnapDpi(dpi.Y, minDpi, maxDpi, dpiStep));
                        if (WriteBlock(ch!, raw!, basis + OffDpiX, xBlk[..(DpiStageSlots * 2)], conn)
                            && WriteBlock(ch!, raw!, basis + OffDpiY, yBlk[..(DpiStageSlots * 2)], conn))
                        {
                            applied.Add(dpi.X == dpi.Y ? $"DPI {dpi.X}" : $"DPI {dpi.X}/{dpi.Y}");
                        }
                        else
                        {
                            errors.Add("DPI");
                        }
                    }
                }
                else
                {
                    errors.Add("DPI");
                }
            }

            if (update.ActiveDpiStage is { } activeStage)
            {
                byte stage = (byte)Math.Clamp(activeStage, 0, DpiStageSlots - 1);
                if (WriteBlock(ch!, raw!, basis + OffActiveStage, [stage], conn))
                    applied.Add($"DPI 档位 {stage + 1}");
                else
                    errors.Add("DPI 当前档位");
            }

            // ── 回报率 ───────────────────────────────────────────────────────
            if (update.PollingRateHz is { } pollingHz && EncodePollingRateCode(pollingHz) is { } pollCode)
            {
                if (WriteBlock(ch!, raw!, basis + OffReportRate, [pollCode], conn))
                    applied.Add($"{pollingHz}Hz");
                else
                    errors.Add("回报率");
            }

            // ── 性能模式（写入当前回报率对应的传感器模式槽位） ───────────────
            if (update.PerformanceMode is { } performanceMode)
            {
                int? currentHz = ReadCurrentPollingHz(ch!, raw!, basis, conn);
                int[] validModes = currentHz is { } hz ? GetValidSensorModes(hz) : [];
                int? pollSlot = currentHz is { } hz2 ? PollingRateSlotIndex(hz2) : null;
                if (validModes.Length > 0 && !validModes.Contains(performanceMode))
                {
                    errors.Add($"性能模式 {performanceMode} 在当前回报率下不可用");
                }
                else if (pollSlot is { } slotIdx && performanceMode is >= 0 and < 6)
                {
                    if (WriteBlock(ch!, raw!, basis + OffSensorModes + (uint)slotIdx, [(byte)performanceMode], conn))
                        applied.Add(SensorModeLabel(performanceMode));
                    else
                        errors.Add("性能模式");
                }
                else
                {
                    errors.Add("性能模式");
                }
            }

            // ── LOD / 移动同步 ───────────────────────────────────────────────
            if (update.LodCode is { } lod)
            {
                if (WriteBlock(ch!, raw!, basis + OffLod, [(byte)Math.Clamp(lod, 1, 11)], conn))
                    applied.Add($"LOD {LodLabel(Math.Clamp(lod, 1, 11))}");
                else
                    errors.Add("LOD");
            }

            if (update.MotionSync is { } motionSync)
            {
                if (WriteBlock(ch!, raw!, basis + OffMotionSync, [(byte)(motionSync ? 1 : 0)], conn))
                    applied.Add("移动同步");
                else
                    errors.Add("移动同步");
            }

            // ── 直线 / 波纹 / 角度 ───────────────────────────────────────────
            if (update.AngleSnapping is not null || update.RippleControl is not null)
            {
                byte[]? advBlk = ReadBlock(ch!, raw!, basis + OffDebounce, 6, conn);
                if (advBlk is { Length: >= 4 })
                {
                    (bool angleSnapping, bool rippleControl) = DecodeLinearRipple(advBlk[3]);
                    byte encoded = EncodeLinearRipple(
                        update.AngleSnapping ?? angleSnapping,
                        update.RippleControl ?? rippleControl);
                    byte value = (byte)((advBlk[3] & 0xFC) | (encoded & 0x03));
                    if (WriteBlock(ch!, raw!, basis + OffLinearRipple, [value], conn))
                        applied.Add("直线 / 波纹修正");
                    else
                        errors.Add("直线 / 波纹修正");
                }
                else
                {
                    errors.Add("直线 / 波纹修正");
                }
            }

            if (update.AngleTuningDeg is { } angleDeg)
            {
                byte angle = unchecked((byte)(sbyte)Math.Clamp(angleDeg, -30, 30));
                if (WriteBlock(ch!, raw!, basis + OffSensorAngle, [angle], conn))
                    applied.Add($"角度 {Math.Clamp(angleDeg, -30, 30)}°");
                else
                    errors.Add("角度调整");
            }

            // ── 防抖 / 休眠 ─────────────────────────────────────────────────
            if (update.DebounceMs is { } debounceMs)
            {
                if (WriteBlock(ch!, raw!, basis + OffDebounce, [(byte)Math.Clamp(debounceMs, 0, 32)], conn))
                    applied.Add($"防抖 {Math.Clamp(debounceMs, 0, 32)}ms");
                else
                    errors.Add("防抖");
            }

            if (update.SleepSeconds is { } sleepSeconds)
            {
                int minutes = Math.Clamp((int)Math.Round(Math.Clamp(sleepSeconds, 120, 7200) / 60.0), 2, 120);
                if (WriteBlock(ch!, raw!, basis + OffSleepMinutes, [(byte)minutes], conn))
                    applied.Add($"休眠 {minutes * 60}s");
                else
                    errors.Add("休眠");
            }

            // ── 模拟微动 / RT ────────────────────────────────────────────────
            if (update.AnalogSwitches is { } analog)
            {
                if (!lm20rt)
                {
                    errors.Add("模拟微动（仅 LM20RT 支持）");
                }
                else
                {
                    AnalogButtonConfig left = analog.Left;
                    AnalogButtonConfig right = analog.IndependentButtons ? analog.Right : analog.Left;
                    bool ok = true;
                    ok &= WriteBlock(ch!, raw!, basis + OffRtLeftSwitch, [(byte)(left.RapidTriggerEnabled ? 1 : 0)], conn);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtLeftTravel, [(byte)Math.Clamp(left.Actuation, 1, 10)], conn);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtLeftRt, [(byte)Math.Clamp(left.RapidTrigger, 1, 10)], conn);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtRightSwitch, [(byte)(right.RapidTriggerEnabled ? 1 : 0)], conn);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtRightTravel, [(byte)Math.Clamp(right.Actuation, 1, 10)], conn);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtRightRt, [(byte)Math.Clamp(right.RapidTrigger, 1, 10)], conn);

                    byte leftVib = (byte)(left.HapticsEnabled ? Math.Clamp(left.Haptics, 0, 10) : 0);
                    byte rightVib = (byte)(right.HapticsEnabled ? Math.Clamp(right.Haptics, 0, 10) : 0);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtLeftVibPress, [leftVib], conn);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtLeftVibRelease, [leftVib], conn);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtRightVibPress, [rightVib], conn);
                    ok &= WriteBlock(ch!, raw!, basis + OffRtRightVibRelease, [rightVib], conn);

                    if (ok)
                        applied.Add("模拟微动 / RT");
                    else
                        errors.Add("模拟微动 / RT");
                }
            }

            // ── 按键重映射 ───────────────────────────────────────────────────
            if (update.ButtonBinding is { } binding)
            {
                if (!ButtonSlotIndices.Contains(binding.SlotIndex))
                {
                    errors.Add($"按键槽 {binding.SlotIndex}");
                }
                else if (TryEncodeButtonAction(binding.Action, out byte[] actionBytes))
                {
                    if (WriteBlock(ch!, raw!, basis + (uint)(binding.SlotIndex * 4), actionBytes, conn))
                        applied.Add($"{ButtonSlotName(binding.SlotIndex)} → {binding.Action}");
                    else
                        errors.Add("按键重映射");
                }
                else
                {
                    errors.Add($"无法编码按键动作「{binding.Action}」");
                }
            }

            // ── 选项组 / 开关 ────────────────────────────────────────────────
            if (update.FeatureChoice is { } choice)
            {
                bool ok = choice.Key switch
                {
                    "rapoo_key_scan_rate" => WriteBlock(ch!, raw!, basis + OffKeyScanRate, [(byte)Math.Clamp(choice.Code, 0, 255)], conn),
                    "rapoo_rf_protocol" => WriteBlock(ch!, raw!, AddrRfProtocol, [(byte)Math.Clamp(choice.Code, 0, 255)], conn),
                    "rapoo_rt_tactile_type" when lm20rt => WriteBlock(ch!, raw!, basis + OffRtVibType, [(byte)Math.Clamp(choice.Code, 0, 255)], conn),
                    _ => false,
                };
                if (ok)
                    applied.Add(choice.Key);
                else
                    errors.Add($"选项 {choice.Key}");
            }

            if (update.FeatureToggle is { } toggle)
            {
                uint? address = toggle.Key switch
                {
                    "rapoo_glass_tracking" => basis + OffGlassTracking,
                    "rapoo_rf_boost" => basis + OffRfBoost,
                    "rapoo_low_bat_led" => basis + OffLowBatLed,
                    _ => null,
                };
                if (address is { } addr && WriteBlock(ch!, raw!, addr, [(byte)(toggle.Enabled ? 1 : 0)], conn))
                    applied.Add(toggle.Key);
                else
                    errors.Add($"开关 {toggle.Key}");
            }
        }

        var refreshed = QueryCapabilities(deviceId, pid, ifaces, modelName);
        if (applied.Count == 0 && errors.Count == 0)
            return new DeviceTuningResult(true, "未变更 Rapoo A-Hub 参数", refreshed);
        return errors.Count > 0
            ? new DeviceTuningResult(applied.Count > 0, $"部分设置失败 ({string.Join("、", errors)})", refreshed)
            : new DeviceTuningResult(true, $"已写入 {string.Join(" / ", applied)}", refreshed);
    }

    // ── HID 通道 ─────────────────────────────────────────────────────────────

    private static ushort? QueryPairedMousePid(HidChannel ch, RawHidFeature raw, byte conn)
    {
        byte[] request = BuildRawCommand(conn, CmdFirmwareVersion, 0x00);
        for (int round = 0; round < 2; round++)
        {
            if (!ch.WriteOutput(request))
                return null;
            for (int poll = 0; poll < 15; poll++)
            {
                Thread.Sleep(12);
                byte[]? answer = raw.GetFeature(FrameLength, AnswerReportId);
                if (answer == null)
                    continue;
                if (ParsePairedPidFromFirmwareAnswer(answer) is { } paired)
                    return paired;
                (_, bool busy, _) = DecodeFeatureAnswer(answer);
                if (busy)
                    continue;
                break;
            }
        }
        return null;
    }

    private static (int BatPercent, bool Charging)? TryQueryActiveBattery(HidChannel ch, RawHidFeature raw, byte conn)
    {
        byte[] request = BuildRawCommand(conn, CmdBattery, 0x01);
        for (int round = 0; round < 2; round++)
        {
            if (!ch.WriteOutput(request))
                return null;
            for (int poll = 0; poll < 12; poll++)
            {
                Thread.Sleep(12);
                byte[]? answer = raw.GetFeature(FrameLength, AnswerReportId);
                if (answer == null)
                    continue;
                if (ParseActiveBatteryAnswer(answer) is { } bat)
                    return bat;
                (_, bool busy, _) = DecodeFeatureAnswer(answer);
                if (busy)
                    continue;
                break;
            }
        }
        return null;
    }

    private static RapooAhubStatus? TryReadStatus(List<HidDevice> ifaces, int attempts = 2, int timeoutMs = 350)
    {
        var dev = ifaces.FirstOrDefault(d => HidSafe.PrimaryUsage(d) == (0xFF00, 0x0002));
        if (dev == null)
            return null;

        using var ch = HidChannel.TryOpen(dev);
        if (ch == null)
            return null;

        for (int i = 0; i < attempts; i++)
        {
            byte[]? buf = ch.Read(timeoutMs);
            if (buf == null)
                continue;
            if (ParseStatusReport(buf) is { } status)
                return status;
        }
        return null;
    }

    private static bool TryOpenConfigPair(List<HidDevice> ifaces, out HidChannel? ch, out RawHidFeature? raw)
    {
        ch = null;
        raw = null;

        var outDev = ifaces.FirstOrDefault(d =>
            HidSafe.PrimaryUsage(d) == (0xFF00, 0x000E) && HidSafe.MaxOutputLen(d) >= FrameLength);
        var featDev = ifaces.FirstOrDefault(d =>
            HidSafe.PrimaryUsage(d) == (0xFF00, 0x000F) && HidSafe.MaxFeatureLen(d) >= FrameLength);
        if (outDev == null || featDev == null)
            return false;

        ch = HidChannel.TryOpen(outDev);
        raw = RawHidFeature.TryOpen(featDev.DevicePath);
        if (ch == null || raw == null)
        {
            ch?.Dispose();
            raw?.Dispose();
            ch = null;
            raw = null;
            return false;
        }
        return true;
    }

    private static byte[]? ReadBlock(HidChannel ch, RawHidFeature raw, uint addr, int len, byte conn)
    {
        if (len <= 0 || len > MaxEepromData)
            return null;

        byte[] request = BuildReadEeprom(conn, addr, (byte)len);
        for (int round = 0; round < 3; round++)
        {
            if (!ch.WriteOutput(request))
                return null;

            for (int poll = 0; poll < 15; poll++)
            {
                Thread.Sleep(12);
                byte[]? answer = raw.GetFeature(FrameLength, AnswerReportId);
                if (answer == null)
                    continue;

                (bool ok, bool busy, byte[] payload) = DecodeFeatureAnswer(answer);
                if (ok && payload.Length >= len)
                    return payload[..len];
                if (busy)
                    continue;
                break;
            }
            Thread.Sleep(25);
        }
        return null;
    }

    private static bool WriteBlock(HidChannel ch, RawHidFeature raw, uint addr, ReadOnlySpan<byte> data, byte conn)
    {
        if (data.IsEmpty || data.Length > MaxEepromData)
            return false;

        byte[] request = BuildWriteEeprom(conn, addr, data);
        for (int round = 0; round < 3; round++)
        {
            if (!ch.WriteOutput(request))
                return false;

            for (int poll = 0; poll < 15; poll++)
            {
                Thread.Sleep(15);
                byte[]? answer = raw.GetFeature(FrameLength, AnswerReportId);
                if (answer == null)
                    continue;

                (bool ok, bool busy, _) = DecodeFeatureAnswer(answer);
                if (ok)
                    return true;
                if (busy)
                    continue;
                break;
            }
            Thread.Sleep(30);
        }
        return false;
    }

    private static int ReadActiveStage(HidChannel ch, RawHidFeature raw, uint basis, byte conn)
    {
        byte[]? block = ReadBlock(ch, raw, basis + OffActiveStage, 1, conn);
        return block is { Length: >= 1 } ? Math.Clamp((int)block[0], 0, DpiStageSlots - 1) : 0;
    }

    private static int? ReadCurrentPollingHz(HidChannel ch, RawHidFeature raw, uint basis, byte conn)
    {
        byte[]? block = ReadBlock(ch, raw, basis + OffReportRate, 1, conn);
        return block is { Length: >= 1 } ? DecodePollingRateHz(block[0]) : null;
    }

    // ── 字段映射辅助 ─────────────────────────────────────────────────────────

    private static string ResolveName(ushort pid, string? modelName)
    {
        if (TryLookupModelName(pid) is { } known &&
            (string.IsNullOrWhiteSpace(modelName) || modelName.Contains("Gaming Device", StringComparison.OrdinalIgnoreCase)))
        {
            return $"Rapoo {known}";
        }
        if (!string.IsNullOrWhiteSpace(modelName))
            return modelName.Trim();
        return TryLookupModelName(pid) is { } fallback ? $"Rapoo {fallback}" : $"Rapoo {pid:X4}";
    }

    private static string ButtonSlotName(int slot) => slot switch
    {
        0 => "左键",
        1 => "中键",
        2 => "右键",
        5 => "侧键 5 (前进)",
        6 => "侧键 4 (后退)",
        13 => "DIY / DPI 键",
        _ => $"按键 {slot}",
    };

    private static string LodLabel(int level)
    {
        double mm = 0.7 + (Math.Clamp(level, 1, 11) - 1) * 0.1;
        return $"{mm:0.0} mm";
    }

    private static string SensorModeLabel(int code)
    {
        string[] labels = ["办公模式", "均衡模式", "火力模式", "超核模式", "竞技超核模式", "狂暴竞技模式"];
        return code >= 0 && code < labels.Length ? labels[code] : $"性能模式 {code}";
    }

    private static int ClampDpi(int dpi, int min, int max)
        => Math.Clamp(dpi, min, max);

    private static int SnapDpi(int dpi, int min, int max, int step)
    {
        int clamped = Math.Clamp(dpi, min, max);
        int snapped = (int)Math.Round(clamped / (double)step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(snapped, min, max);
    }

    private static int ReadLe16(ReadOnlySpan<byte> buf, int offset)
        => buf[offset] | (buf[offset + 1] << 8);

    private static void WriteLe16(Span<byte> buf, int offset, int value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
    }

    private static void WriteLe32(Span<byte> buf, int offset, uint value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
        buf[offset + 2] = (byte)((value >> 16) & 0xFF);
        buf[offset + 3] = (byte)((value >> 24) & 0xFF);
    }
}
