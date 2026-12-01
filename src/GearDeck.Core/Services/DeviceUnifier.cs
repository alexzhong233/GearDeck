using System.Text.RegularExpressions;
using GearDeck.Core.Models;

namespace GearDeck.Core.Services;

/// <summary>
/// 设备归一与路由表结果：合并同一物理设备的有线充电端与 2.4G 无线端，保留稳定主 ID 并将调参路由至活跃通道。
/// </summary>
public sealed record DeviceUnificationResult(
    List<PeripheralDevice> Devices,
    Dictionary<string, string> ActiveTransportRouting);

/// <summary>
/// 跨品牌双模/三模外设归一器：当外设通过 USB 有线连接（或充电）且其 2.4G 接收器同时插在电脑上时，
/// 按显式双 PID 映射表及严格型号键将其合并为单台设备，防止任务栏与设备页出现重复卡片。
/// </summary>
public static partial class DeviceUnifier
{
    private static readonly HashSet<string> NoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "logitech", "razer", "wlmouse", "lamzu", "atk", "vxe", "vgn", "mchose",
        "angry", "miao", "angrymiao", "aula", "rog", "asus", "flydigi",
        "darmoshark", "moji", "8kpl",
        "teevolution", "teevo", "rapidsync", "vancer", "gretxa", "btl",
        "corsair", "steelseries", "hyperx", "sony",
        "wired", "wireless", "dongle", "receiver", "omni", "lightspeed", "hyperpolling",
        "8k", "4k", "2.4g", "2.4ghz", "usb", "bt", "bluetooth",
        "gaming", "mouse", "keyboard", "headset", "controller",
    };

    private static readonly string[] CjkNoiseSubstrings =
    [
        "有线", "无线", "接收器", "磁轴", "鼠标", "键盘", "耳机", "手柄"
    ];

    public static bool IsKnownTransportPair(ushort vid, ushort wiredPid, ushort wirelessPid)
        => DeviceRegistry.IsKnownTransportPair(vid, wiredPid, vid, wirelessPid);

    public static bool IsKnownTransportPair(ushort wiredVid, ushort wiredPid, ushort wirelessVid, ushort wirelessPid)
        => DeviceRegistry.IsKnownTransportPair(wiredVid, wiredPid, wirelessVid, wirelessPid);

    public static bool IsKnownWiredPid(ushort? vid, ushort? pid)
        => DeviceRegistry.IsKnownWiredPid(vid, pid);

    public static bool IsKnownWirelessPid(ushort? vid, ushort? pid)
        => DeviceRegistry.IsKnownWirelessPid(vid, pid);

    public static string NormalizeModelKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";

        string trimmed = name.Trim().ToLowerInvariant();
        if (FallbackVidPidRegex().IsMatch(trimmed) || FallbackShortHexRegex().IsMatch(trimmed))
            return "";

        trimmed = trimmed
            .Replace("2.4ghz", " ", StringComparison.Ordinal)
            .Replace("2.4g", " ", StringComparison.Ordinal);

        foreach (string cjk in CjkNoiseSubstrings)
            trimmed = trimmed.Replace(cjk, " ", StringComparison.Ordinal);

        var cleaned = new System.Text.StringBuilder(trimmed.Length);
        foreach (char c in trimmed)
        {
            if (c is '(' or ')' or '（' or '）' or '[' or ']' or '/' or '\\' or '-' or '_' or ':' or '·')
                cleaned.Append(' ');
            else
                cleaned.Append(c);
        }

        var parts = cleaned.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var kept = new System.Text.StringBuilder();
        foreach (string token in parts)
        {
            if (NoiseTokens.Contains(token))
                continue;
            foreach (char c in token)
            {
                if (char.IsLetterOrDigit(c) || c == '+' || (c >= '\u4e00' && c <= '\u9fff'))
                    kept.Append(c);
            }
        }

        string key = kept.ToString();
        if (key.Length < 3 || PureHexKeyRegex().IsMatch(key))
            return "";

        return key;
    }

    public static DeviceUnificationResult Unify(IReadOnlyList<PeripheralDevice> rawDevices)
    {
        var output = new List<PeripheralDevice>(rawDevices.Count);
        var routing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (rawDevices.Count <= 1)
        {
            output.AddRange(rawDevices);
            return new DeviceUnificationResult(output, routing);
        }

        var wiredIndices = new List<int>();
        var wirelessIndices = new List<int>();
        for (int i = 0; i < rawDevices.Count; i++)
        {
            var d = rawDevices[i];
            if (IsWiredEndpoint(d))
                wiredIndices.Add(i);
            else if (IsWirelessDongleEndpoint(d))
                wirelessIndices.Add(i);
        }

        var pairedWireless = new HashSet<int>();
        var mergedByWirelessIdx = new Dictionary<int, PeripheralDevice>();
        var consumedWiredIdx = new HashSet<int>();

        // 第 1 轮：按显式 VID + (WiredPID, WirelessPID) 双模映射精确配对
        foreach (int wIdx in wiredIndices)
        {
            var wired = rawDevices[wIdx];
            if (wired.VendorId is not { } wVid || wired.ProductId is not { } wPid)
                continue;

            foreach (int wlIdx in wirelessIndices)
            {
                if (pairedWireless.Contains(wlIdx) || wlIdx == wIdx) continue;
                var wireless = rawDevices[wlIdx];
                if (wired.Kind != wireless.Kind) continue;
                if (wireless.VendorId is not { } wlVid || wireless.ProductId is not { } wlPid) continue;

                if (IsKnownTransportPair(wVid, wPid, wlVid, wlPid))
                {
                    pairedWireless.Add(wlIdx);
                    consumedWiredIdx.Add(wIdx);
                    mergedByWirelessIdx[wlIdx] = MergePair(wired, wireless, routing);
                    break;
                }
            }
        }

        // 第 2 轮：对未在显式表中的设备，按兼容厂商 + 精确归一化型号键配对
        foreach (int wIdx in wiredIndices)
        {
            if (consumedWiredIdx.Contains(wIdx)) continue;
            var wired = rawDevices[wIdx];
            string wiredKey = NormalizeModelKey(wired.Name);
            if (string.IsNullOrEmpty(wiredKey)) continue;

            foreach (int wlIdx in wirelessIndices)
            {
                if (pairedWireless.Contains(wlIdx) || wlIdx == wIdx) continue;
                var wireless = rawDevices[wlIdx];
                if (wired.Kind != wireless.Kind) continue;
                if (!AreBrandsCompatible(wired, wireless)) continue;

                string wirelessKey = NormalizeModelKey(wireless.Name);
                if (!string.IsNullOrEmpty(wirelessKey) && string.Equals(wiredKey, wirelessKey, StringComparison.Ordinal))
                {
                    pairedWireless.Add(wlIdx);
                    consumedWiredIdx.Add(wIdx);
                    mergedByWirelessIdx[wlIdx] = MergePair(wired, wireless, routing);
                    break;
                }
            }
        }

        for (int i = 0; i < rawDevices.Count; i++)
        {
            if (consumedWiredIdx.Contains(i))
                continue;

            output.Add(mergedByWirelessIdx.TryGetValue(i, out var merged) ? merged : rawDevices[i]);
        }

        return new DeviceUnificationResult(output, routing);
    }

    private static bool AreBrandsCompatible(PeripheralDevice a, PeripheralDevice b)
    {
        if (string.Equals(a.Provider, b.Provider, StringComparison.OrdinalIgnoreCase))
            return true;
        return a.VendorId.HasValue && b.VendorId.HasValue && a.VendorId == b.VendorId;
    }

    private static bool IsBluetooth(PeripheralDevice d)
    {
        string t = d.Transport ?? "";
        return t.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
            || string.Equals(t.Trim(), "BT", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWiredEndpoint(PeripheralDevice d)
    {
        if (IsBluetooth(d))
            return false;
        if (IsKnownWiredPid(d.VendorId, d.ProductId))
            return true;
        if (IsKnownWirelessPid(d.VendorId, d.ProductId))
            return false;

        string t = d.Transport ?? "";
        if (t.Contains("2.4G", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("Omni", StringComparison.OrdinalIgnoreCase))
            return false;

        return t.Contains("USB", StringComparison.OrdinalIgnoreCase)
            || t.Contains("Wired", StringComparison.OrdinalIgnoreCase)
            || t.Contains("有线", StringComparison.Ordinal)
            || d.Name.Contains("Wired", StringComparison.OrdinalIgnoreCase)
            || d.Name.Contains("有线", StringComparison.Ordinal);
    }

    private static bool IsWirelessDongleEndpoint(PeripheralDevice d)
    {
        if (IsBluetooth(d) || IsKnownWiredPid(d.VendorId, d.ProductId))
            return false;
        if (IsKnownWirelessPid(d.VendorId, d.ProductId))
            return true;

        string t = d.Transport ?? "";
        return t.Contains("2.4G", StringComparison.OrdinalIgnoreCase)
            || t.Contains("Omni", StringComparison.OrdinalIgnoreCase);
    }

    private static PeripheralDevice MergePair(
        PeripheralDevice wired,
        PeripheralDevice wireless,
        Dictionary<string, string> routing)
    {
        bool wiredActive = !wired.IsSleeping
            || wired.BatteryPercent.HasValue
            || wired.State is BatteryState.Charging or BatteryState.FullyCharged;

        var activeState = wiredActive && wired.State != BatteryState.Unknown
            ? wired.State
            : wireless.State;

        string effectiveTransport = wiredActive
            ? activeState switch
            {
                BatteryState.Charging => "USB 充电中",
                BatteryState.FullyCharged => "USB 已充满",
                _ => "USB 有线",
            }
            : wireless.Transport;

        string? mergedNote = wiredActive ? wired.Note : wireless.Note;
        if (wiredActive && wireless.CaseBatteryPercent is { } dockPct)
        {
            string dockNote = $"接收器备用电池仓 {dockPct}%" + (wireless.CaseCharging ? "⚡" : "");
            mergedNote = string.IsNullOrWhiteSpace(wired.Note)
                ? dockNote
                : $"{wired.Note} · {dockNote}";
        }
        else if (wiredActive && !string.IsNullOrWhiteSpace(wireless.Note) &&
                 wireless.Note.Contains("备用电池仓", StringComparison.Ordinal))
        {
            mergedNote = string.IsNullOrWhiteSpace(wired.Note)
                ? wireless.Note
                : $"{wired.Note} · {wireless.Note}";
        }

        if (wiredActive && !wired.IsSleeping &&
            !string.Equals(wired.Id, wireless.Id, StringComparison.OrdinalIgnoreCase))
        {
            routing[wireless.Id] = wired.Id;
        }

        return new PeripheralDevice
        {
            Id = wireless.Id,
            Name = PickPreferredName(wired.Name, wireless.Name),
            Kind = wireless.Kind,
            Provider = !string.IsNullOrWhiteSpace(wireless.Provider) ? wireless.Provider : wired.Provider,
            BatteryPercent = wiredActive ? (wired.BatteryPercent ?? wireless.BatteryPercent) : wireless.BatteryPercent,
            State = activeState,
            Connected = wired.Connected || wireless.Connected,
            IsSleeping = wiredActive ? wired.IsSleeping : wireless.IsSleeping,
            Transport = effectiveTransport,
            Note = mergedNote,
            VendorId = wireless.VendorId ?? wired.VendorId,
            ProductId = wireless.ProductId ?? wired.ProductId,
            LeftEarPercent = wired.LeftEarPercent ?? wireless.LeftEarPercent,
            LeftEarCharging = wired.LeftEarCharging || wireless.LeftEarCharging,
            RightEarPercent = wired.RightEarPercent ?? wireless.RightEarPercent,
            RightEarCharging = wired.RightEarCharging || wireless.RightEarCharging,
            CaseBatteryPercent = wired.CaseBatteryPercent ?? wireless.CaseBatteryPercent,
            CaseCharging = wired.CaseCharging || wireless.CaseCharging,
            LastUpdated = wired.LastUpdated >= wireless.LastUpdated ? wired.LastUpdated : wireless.LastUpdated,
        };
    }

    private static string PickPreferredName(string wiredName, string wirelessName)
    {
        static int Score(string s)
        {
            int score = s.Length;
            if (!s.Contains("Wired", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("有线", StringComparison.Ordinal) &&
                !s.Contains("Receiver", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("Dongle", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("接收器", StringComparison.Ordinal))
            {
                score += 100;
            }
            return score;
        }

        return Score(wirelessName) >= Score(wiredName) ? wirelessName : wiredName;
    }

    [GeneratedRegex(@"^[a-z]*\s*[0-9a-f]{4}[:\-][0-9a-f]{4}$", RegexOptions.IgnoreCase)]
    private static partial Regex FallbackVidPidRegex();

    [GeneratedRegex(@"^(razer|logitech|atk|aul[a]?|compx|mchose|rog)\s+[0-9a-f]{4}$", RegexOptions.IgnoreCase)]
    private static partial Regex FallbackShortHexRegex();

    [GeneratedRegex(@"^[0-9a-f]{4,8}$", RegexOptions.IgnoreCase)]
    private static partial Regex PureHexKeyRegex();
}
