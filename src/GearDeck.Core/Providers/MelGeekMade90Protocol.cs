using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GearDeck.Core.Providers;

/// <summary>
/// MelGeek MADE90（机械版）双通道协议：
/// - 配置通道（0xFF60 / Usage 0x61）：64B Raw HID，8B 帧头 [Mod][Cmd][LenLE][RouteLE][CRC16_CCITT_LE] + Payload；
/// - Codex Micro 通道（0xFF00 / Usage 0x01）：ReportID 0x06，[0x06][0x02][Len][UTF-8 JSON\r\n] 实时电量与状态灯。
/// </summary>
public static class MelGeekMade90Protocol
{
    public const ushort VendorId = 0x303A;
    public const ushort ProductId = 0x8360;

    public const ushort ConfigUsagePage = 0xFF60;
    public const ushort ConfigUsage = 0x61;
    public const int ConfigReportSize = 64;
    public const ushort DefaultRouteWireless = 0x0001;
    public const ushort DefaultRouteLocal = 0x0000;

    public const ushort CodexUsagePage = 0xFF00;
    public const ushort CodexUsage = 0x01;
    public const byte CodexReportId = 0x06;
    public const int CodexReportSize = 64;
    public const byte CodexFrameMarker = 0x02;

    public const int LayerCount = 4;
    public const int KeyCount = 97;

    public const byte ModSystem = 0x01;
    public const byte ModKeymap = 0x02;
    public const byte ModLighting = 0x06;
    public const byte ModBatteryEvent = 0x08;
    public const byte ModOutframe = 0x11;

    public const byte KeyTypeStandard = 0x01;
    public const byte KeyTypeMedia = 0x02;
    public const byte KeyTypeSystemSpecial = 0x07;
    public const byte KeyTypeMacLaunchpad = 0x12;
    public const byte KeyTypeCodex = 0x84;

    public static readonly string[] LayerNames = ["Win 默认层", "Win Fn 层", "Mac 默认层", "Mac Fn 层"];

    public static readonly IReadOnlyList<(byte Code, string Label, string Description)> CodexCodeCatalog =
    [
        (0x00, "A1 · 智能体 1", "Codex 智能体槽位 1"),
        (0x01, "A2 · 智能体 2", "Codex 智能体槽位 2"),
        (0x02, "A3 · 智能体 3", "Codex 智能体槽位 3"),
        (0x03, "A4 · 智能体 4", "Codex 智能体槽位 4"),
        (0x04, "A5 · 智能体 5", "Codex 智能体槽位 5"),
        (0x05, "A6 · 智能体 6", "Codex 智能体槽位 6"),
        (0x06, "C1 · 命令键 1", "Codex Command 1"),
        (0x07, "C2 · 命令键 2", "Codex Command 2"),
        (0x08, "C3 · 命令键 3", "Codex Command 3"),
        (0x09, "C4 · 命令键 4", "Codex Command 4"),
        (0x0A, "C5 · 麦克风 / 命令 5", "Codex Command 5 (Mic)"),
        (0x0B, "C6 · 命令键 6", "Codex Command 6"),
        (0x0C, "C7 · 命令键 7", "Codex Command 7"),
        (0x16, "JU · 摇杆上", "Codex Joystick Up"),
        (0x12, "JD · 摇杆下", "Codex Joystick Down"),
        (0x14, "JL · 摇杆左", "Codex Joystick Left"),
        (0x10, "JR · 摇杆右", "Codex Joystick Right"),
    ];

    public static readonly IReadOnlyList<(byte Code, string Label)> MatrixLedModes =
    [
        (0x00, "关闭灯光"),
        (0x01, "常亮"),
        (0x02, "渐变"),
        (0x03, "呼吸"),
        (0x04, "波浪"),
        (0x05, "涟漪"),
        (0x06, "单点亮"),
        (0x07, "随机闪烁"),
        (0x08, "流光 8"),
        (0x09, "流光 9"),
        (0x0A, "流光 10"),
        (0x0B, "流光 11"),
        (0x11, "律动 17"),
        (0x12, "律动 18"),
        (0x13, "律动 19"),
        (0x14, "律动 20"),
        (0x15, "律动 21"),
        (0x17, "律动 23"),
        (0x18, "律动 24"),
        (0x19, "律动 25"),
        (0x1A, "自定义灯效"),
    ];

    public static readonly IReadOnlyList<(byte Code, string Label)> OutframeLedModes =
    [
        (0x00, "关闭氛围灯"),
        (0x01, "单色呼吸 / 常亮"),
        (0x02, "彩虹流动"),
        (0x03, "双色渐变"),
        (0x04, "霓虹闪烁"),
        (0x05, "随按键响应"),
        (0x06, "霓虹波纹"),
    ];

    public static ushort ComputeCrc16CcittFalse(ReadOnlySpan<byte> payload)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in payload)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }

    public static byte[] BuildConfigFrame(byte module, byte cmd, ReadOnlySpan<byte> payload, ushort route = DefaultRouteWireless)
    {
        if (payload.Length > ConfigReportSize - 8)
            throw new ArgumentOutOfRangeException(nameof(payload), "Payload exceeds 56 bytes.");

        var buf = new byte[ConfigReportSize];
        ushort crc = ComputeCrc16CcittFalse(payload);
        buf[0] = module;
        buf[1] = cmd;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), route);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), crc);
        if (!payload.IsEmpty)
            payload.CopyTo(buf.AsSpan(8));
        return buf;
    }

    public static bool TryParseConfigFrame(ReadOnlySpan<byte> raw, out MelGeekConfigFrame frame)
    {
        frame = default;
        ReadOnlySpan<byte> span = raw.Length == ConfigReportSize + 1 && raw[0] == 0
            ? raw.Slice(1)
            : raw;
        if (span.Length < 8)
            return false;

        byte mod = span[0];
        byte cmd = span[1];
        ushort len = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(2, 2));
        ushort route = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(4, 2));
        ushort crc = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(6, 2));
        if (8 + len > span.Length)
            return false;

        ReadOnlySpan<byte> payload = span.Slice(8, len);
        if (ComputeCrc16CcittFalse(payload) != crc)
            return false;

        frame = new MelGeekConfigFrame(mod, cmd, route, payload.ToArray());
        return true;
    }

    // ── Config Frame Builders ────────────────────────────────────────────────────

    public static byte[] BuildReadPairedInfo()
        => BuildConfigFrame(ModSystem, 0x88, [], DefaultRouteLocal);

    public static byte[] BuildReadDeviceName(ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModSystem, 0x89, [], route);

    public static byte[] BuildReadActiveProfile(ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModSystem, 0x8C, [], route);

    public static byte[] BuildReadProfileName(byte profileIndex, ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModSystem, 0x97, [profileIndex], route);

    public static byte[] BuildReadSleepConfig(ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModSystem, 0x8E, [], route);

    public static byte[] BuildReadCodexMode(ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModSystem, 0xAE, [], route);

    public static byte[] BuildSetCodexMode(bool enabled, ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModSystem, 0xAF, [0x00, (byte)(enabled ? 0x01 : 0x00)], route);

    public static byte[] BuildReadKeymapInfo(ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModKeymap, 0x80, [], route);

    public static byte[] BuildReadActiveLayer(ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModKeymap, 0x81, [], route);

    public static byte[] BuildSetActiveLayer(byte layer, ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModKeymap, 0x82, [layer], route);

    public static byte[] BuildReadKeymapRange(byte layer, byte startIndex, byte endIndex, ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModKeymap, 0x83, [layer, startIndex, endIndex, 0x00], route);

    public static byte[] BuildWriteSingleKey(byte layer, byte keyIndex, MelGeekKeyBinding binding, ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModKeymap, 0x84,
            [layer, keyIndex, keyIndex, binding.Flags, binding.Count, binding.TypeByte, binding.Code, 0x00],
            route);

    public static byte[] BuildReadLedPower(ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModLighting, 0xA0, [], route);

    public static byte[] BuildSetLedPower(bool on, ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModLighting, 0xA1, [(byte)(on ? 0x01 : 0x00)], route);

    public static byte[] BuildReadLedModeList(ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModLighting, 0xA2, [], route);

    public static byte[] BuildReadLedModeDetail(byte modeId, ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModLighting, 0xA3, [modeId], route);

    public static byte[] BuildWriteLedMode(
        byte modeId, byte r, byte g, byte b, byte brightness, byte speed, byte subMode = 0x00,
        ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModLighting, 0xA4,
            [modeId, r, g, b, Math.Clamp(brightness, (byte)0, (byte)100), Math.Clamp(speed, (byte)0, (byte)100), subMode],
            route);

    public static byte[] BuildWriteOutframeMode(byte zone, byte effectId, ushort route = DefaultRouteWireless)
        => BuildConfigFrame(ModOutframe, 0x84, [zone, effectId], route);

    public static bool TryParseAsyncBattery(MelGeekConfigFrame frame, out int batteryPercent)
    {
        batteryPercent = 0;
        if (frame.Module == ModBatteryEvent && frame.Command == 0x08 && frame.Payload.Length >= 3)
        {
            int pct = frame.Payload[2];
            if (pct is >= 0 and <= 100)
            {
                batteryPercent = pct;
                return true;
            }
        }
        return false;
    }

    public static string DecodeAsciiPayload(byte[] payload)
    {
        int len = payload.Length;
        while (len > 0 && payload[len - 1] == 0)
            len--;
        return len == 0 ? string.Empty : Encoding.ASCII.GetString(payload, 0, len).Trim();
    }

    // ── Codex 0xFF00 JSON-RPC Framing ────────────────────────────────────────────

    public static List<byte[]> BuildCodexJsonRpcReports(string json)
    {
        byte[] wire = Encoding.UTF8.GetBytes(json + "\r\n");
        var reports = new List<byte[]>();
        const int maxChunk = 61;
        for (int offset = 0; offset < wire.Length; offset += maxChunk)
        {
            int chunkLen = Math.Min(maxChunk, wire.Length - offset);
            var report = new byte[CodexReportSize];
            report[0] = CodexReportId;
            report[1] = CodexFrameMarker;
            report[2] = (byte)chunkLen;
            Array.Copy(wire, offset, report, 3, chunkLen);
            reports.Add(report);
        }
        return reports;
    }

    public static ReadOnlySpan<byte> ExtractCodexJsonBytes(ReadOnlySpan<byte> report)
    {
        int offset = (!report.IsEmpty && report[0] == CodexReportId) ? 1 : 0;
        if (report.Length - offset < 2 || report[offset] != CodexFrameMarker)
            return ReadOnlySpan<byte>.Empty;
        int len = report[offset + 1];
        if (len <= 0 || offset + 2 + len > report.Length)
            return ReadOnlySpan<byte>.Empty;
        return report.Slice(offset + 2, len);
    }

    public static string? ExtractCodexJsonChunk(ReadOnlySpan<byte> report)
    {
        var bytes = ExtractCodexJsonBytes(report);
        return bytes.IsEmpty ? null : Encoding.UTF8.GetString(bytes);
    }

    public static bool TryParseCodexDeviceStatus(string json, out int? battery, out bool isCharging, out string? version)
    {
        battery = null;
        isCharging = false;
        version = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var res) || res.ValueKind != JsonValueKind.Object)
                return false;

            if (res.TryGetProperty("battery", out var bProp) && bProp.TryGetInt32(out int bVal) && bVal is >= 0 and <= 100)
                battery = bVal;
            if (res.TryGetProperty("is_charging", out var cProp) && (cProp.ValueKind is JsonValueKind.True or JsonValueKind.False))
                isCharging = cProp.GetBoolean();
            if (res.TryGetProperty("version", out var vProp) && vProp.ValueKind == JsonValueKind.String)
                version = vProp.GetString();
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public readonly record struct MelGeekConfigFrame(byte Module, byte Command, ushort Route, byte[] Payload);

public readonly record struct MelGeekKeyBinding(byte Flags, byte Count, byte TypeByte, byte Code)
{
    public bool IsCodexKey => TypeByte == MelGeekMade90Protocol.KeyTypeCodex;
    public bool IsStandardHidKey => TypeByte == MelGeekMade90Protocol.KeyTypeStandard;
    public bool IsMediaKey => TypeByte == MelGeekMade90Protocol.KeyTypeMedia;

    public static MelGeekKeyBinding FromStandardHid(byte usage)
        => new(0x00, 0x01, MelGeekMade90Protocol.KeyTypeStandard, usage);

    public static MelGeekKeyBinding FromCodex(byte code)
        => new(0x00, 0x01, MelGeekMade90Protocol.KeyTypeCodex, code);

    public static MelGeekKeyBinding FromMedia(byte code)
        => new(0x00, 0x01, MelGeekMade90Protocol.KeyTypeMedia, code);

    public string FormatLabel()
    {
        if (TypeByte == MelGeekMade90Protocol.KeyTypeCodex)
        {
            return Code switch
            {
                >= 0x00 and <= 0x05 => $"A{Code + 1}",
                >= 0x06 and <= 0x0C => $"C{Code - 0x05}",
                0x10 => "JR",
                0x12 => "JD",
                0x14 => "JL",
                0x16 => "JU",
                _ => $"AI:{Code:X2}",
            };
        }

        if (TypeByte == MelGeekMade90Protocol.KeyTypeMedia)
        {
            return Code switch
            {
                0x6F => "亮+",
                0x70 => "亮-",
                0x9F => "任务",
                0xB5 => "下曲",
                0xB6 => "上曲",
                0xCD => "播停",
                0xCF => "搜索",
                0xE2 => "静音",
                0xE9 => "音+",
                0xEA => "音-",
                _ => $"媒体:{Code:X2}",
            };
        }

        if (TypeByte == MelGeekMade90Protocol.KeyTypeSystemSpecial && Code == 0x02)
            return "Spotlight";
        if (TypeByte == MelGeekMade90Protocol.KeyTypeMacLaunchpad && Code == 0x9B)
            return "Launchpad";

        if (TypeByte == MelGeekMade90Protocol.KeyTypeStandard)
            return FormatHidUsage(Code);

        return $"{TypeByte:X2}:{Code:X2}";
    }

    public static string FormatHidUsage(byte usage) => usage switch
    {
        0x00 => "禁用",
        0x01 => "透明",
        >= 0x04 and <= 0x1D => ((char)('A' + (usage - 0x04))).ToString(CultureInfo.InvariantCulture),
        >= 0x1E and <= 0x26 => ((char)('1' + (usage - 0x1E))).ToString(CultureInfo.InvariantCulture),
        0x27 => "0",
        0x28 => "Enter",
        0x29 => "Esc",
        0x2A => "Bksp",
        0x2B => "Tab",
        0x2C => "Space",
        0x2D => "-",
        0x2E => "=",
        0x2F => "[",
        0x30 => "]",
        0x31 => "\\",
        0x33 => ";",
        0x34 => "'",
        0x35 => "`",
        0x36 => ",",
        0x37 => ".",
        0x38 => "/",
        0x39 => "Caps",
        >= 0x3A and <= 0x45 => $"F{usage - 0x39}",
        0x4A => "Home",
        0x4B => "PgUp",
        0x4C => "Del",
        0x4D => "End",
        0x4E => "PgDn",
        0x4F => "→",
        0x50 => "←",
        0x51 => "↓",
        0x52 => "↑",
        0x53 => "Num",
        0x54 => "/",
        0x55 => "*",
        0x56 => "-",
        0x57 => "+",
        0x58 => "NEnt",
        >= 0x59 and <= 0x61 => $"N{usage - 0x58}",
        0x62 => "N0",
        0x63 => "N.",
        0xE0 => "LCtrl",
        0xE1 => "LShift",
        0xE2 => "LAlt",
        0xE3 => "LWin",
        0xE4 => "RCtrl",
        0xE5 => "RShift",
        0xE6 => "RAlt",
        0xE7 => "RWin",
        0xF1 => "Fn",
        _ => $"0x{usage:X2}",
    };
}
