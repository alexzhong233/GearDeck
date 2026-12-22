using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using HidSharp;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;
using GearDeck.Core.Services;

namespace GearDeck.Core.Providers;

public sealed record MelGeekStudioSnapshot(
    string DeviceId,
    string DeviceName,
    string? FirmwareVersion,
    int? BatteryPercent,
    bool IsCharging,
    bool IsOnline,
    bool PermissionDenied,
    bool CodexMode,
    byte ActiveLayer,
    byte ActiveProfile,
    List<string> ProfileNames,
    bool SleepEnabled,
    int SleepSeconds,
    bool LedPower,
    byte LedModeId,
    byte LedR,
    byte LedG,
    byte LedB,
    byte LedBrightness,
    byte LedSpeed,
    List<byte> SupportedLedModes,
    Dictionary<byte, MelGeekKeyBinding[]> Layers,
    string? ErrorMessage);

public sealed record MelGeekWriteOutcome(bool Success, string Message);

/// <summary>
/// MelGeek MADE90（纯机械三模 + SuperDock / Codex 模式）：
/// - 0xFF00/0x01 (Report ID 0x06)：Codex Micro JSON-RPC（实时电量/充电状态/固件版本）；
/// - 0xFF60/0x61 (64B Raw HID, CRC-16/CCITT-FALSE)：4 层 × 97 键矩阵读写、RGB 矩阵灯效、氛围灯与 Codex 模式切换。
/// </summary>
public sealed class MelGeekMade90Provider : ITunablePeripheralProvider
{
    public const string ProviderName = "MelGeek";
    public const string DeviceIdConstant = "melgeek:303A-8360";

    private static readonly object IoLock = new();
    private static readonly ConcurrentDictionary<string, MelGeekStudioSnapshot> SnapshotCache = new(StringComparer.OrdinalIgnoreCase);

    public string Name => ProviderName;

    public bool CanHandleDevice(string deviceId)
        => deviceId.StartsWith("melgeek:", StringComparison.OrdinalIgnoreCase);

    public static bool TryGetCachedSnapshot(string? deviceId, out MelGeekStudioSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;
        return SnapshotCache.TryGetValue(deviceId, out snapshot);
    }

    public IReadOnlyList<PeripheralDevice> Enumerate()
    {
        var results = new List<PeripheralDevice>();

        if (OperatingSystem.IsMacOS())
        {
            var interfaces = MacIOKitHid.Enumerate(MelGeekMade90Protocol.VendorId, MelGeekMade90Protocol.ProductId);
            if (interfaces.Count == 0)
                return results;

            bool hasMade90 = interfaces.Any(i =>
                i.HasUsage(MelGeekMade90Protocol.ConfigUsagePage, MelGeekMade90Protocol.ConfigUsage)
                || i.Product.Contains("MADE90", StringComparison.OrdinalIgnoreCase));
            if (!hasMade90)
                return results;

            var first = interfaces.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.Product)) ?? interfaces[0];
            bool is24G = first.Product.Contains("2.4G", StringComparison.OrdinalIgnoreCase)
                || first.Product.Contains("Dongle", StringComparison.OrdinalIgnoreCase);
            string transport = is24G ? "2.4g" : "USB";

            int? battery = null;
            bool isCharging = false;
            string? fw = null;
            bool permDenied = false;

            if (ExternalConfiguratorGuard.IsBackgroundYieldActive(out _))
            {
                results.Add(new PeripheralDevice
                {
                    Id = DeviceIdConstant,
                    VendorId = MelGeekMade90Protocol.VendorId,
                    ProductId = MelGeekMade90Protocol.ProductId,
                    Name = NormalizeDisplayName(first.Product, is24G),
                    Kind = DeviceKind.Keyboard,
                    Provider = ProviderName,
                    Transport = transport,
                    Connected = true,
                    BatteryPercent = null,
                    State = BatteryState.Unknown,
                    Note = "官方驱动运行中，已暂停后台轮询",
                    LastUpdated = DateTimeOffset.Now,
                });
                return results;
            }

            lock (IoLock)
            {
                TryReadCodexStatusMac(interfaces, out battery, out isCharging, out fw, out permDenied);
            }

            string? note = permDenied
                ? "需要 macOS「输入监控」权限以读取 MADE90 电量与配置"
                : !string.IsNullOrWhiteSpace(fw) ? $"固件 v{fw}" : null;

            results.Add(new PeripheralDevice
            {
                Id = DeviceIdConstant,
                VendorId = MelGeekMade90Protocol.VendorId,
                ProductId = MelGeekMade90Protocol.ProductId,
                Name = NormalizeDisplayName(first.Product, is24G),
                Kind = DeviceKind.Keyboard,
                Provider = ProviderName,
                Transport = transport,
                Connected = true,
                BatteryPercent = battery,
                State = isCharging ? BatteryState.Charging : (battery.HasValue ? BatteryState.Normal : BatteryState.Unknown),
                Note = note,
                LastUpdated = DateTimeOffset.Now,
            });
            return results;
        }

        // Windows / cross-platform HidSharp enumeration
        var winDevices = HidSafe.EnumerateDevices(MelGeekMade90Protocol.VendorId, MelGeekMade90Protocol.ProductId).ToList();
        if (winDevices.Count == 0)
            return results;

        var firstWin = winDevices[0];
        string prodName = HidSafe.ProductName(firstWin);
        if (string.IsNullOrWhiteSpace(prodName)) prodName = "MADE90";
        bool winIs24G = prodName.Contains("2.4G", StringComparison.OrdinalIgnoreCase);

        int? winBattery = null;
        bool winCharging = false;
        string? winFw = null;
        if (!ExternalConfiguratorGuard.IsBackgroundYieldActive(out _))
        {
            lock (IoLock)
            {
                TryReadCodexStatusWin(winDevices, out winBattery, out winCharging, out winFw);
            }
        }

        results.Add(new PeripheralDevice
        {
            Id = DeviceIdConstant,
            VendorId = MelGeekMade90Protocol.VendorId,
            ProductId = MelGeekMade90Protocol.ProductId,
            Name = NormalizeDisplayName(prodName, winIs24G),
            Kind = DeviceKind.Keyboard,
            Provider = ProviderName,
            Transport = winIs24G ? "2.4g" : "USB",
            Connected = true,
            BatteryPercent = winBattery,
            State = winCharging ? BatteryState.Charging : (winBattery.HasValue ? BatteryState.Normal : BatteryState.Unknown),
            Note = !string.IsNullOrWhiteSpace(winFw) ? $"固件 v{winFw}" : null,
            LastUpdated = DateTimeOffset.Now,
        });
        return results;
    }

    public DeviceTuningCapabilities QueryCapabilities(string deviceId)
    {
        var caps = new DeviceTuningCapabilities
        {
            DeviceId = deviceId,
            IsOnline = false,
            SupportsLighting = true,
            MaxLightingBrightness = 100,
            SupportsSleepTimeout = true,
            SupportedSleepSeconds = [60, 180, 300, 600, 900, 1800],
            SupportedLightingModes = MelGeekMade90Protocol.MatrixLedModes
                .Select(m => new LodOption(m.Code, m.Label))
                .ToList(),
        };

        if (ExternalConfiguratorGuard.IsBackgroundYieldActive(out _))
        {
            caps.StatusMessage = "官方驱动运行中，已暂停读取";
            return caps;
        }

        var snap = ReadStudioSnapshot(deviceId, includeKeymap: false);
        if (!snap.IsOnline)
        {
            caps.StatusMessage = snap.ErrorMessage ?? "未检测到 MADE90 配置通道";
            return caps;
        }

        caps.IsOnline = true;
        caps.OnboardProfileCount = snap.ProfileNames.Count;
        caps.ActiveOnboardProfile = snap.ActiveProfile;
        caps.OnboardProfileNames = snap.ProfileNames;
        caps.CurrentSleepSeconds = snap.SleepSeconds;
        caps.CurrentLightingBrightness = snap.LedPower ? snap.LedBrightness : 0;
        caps.CurrentLightingMode = snap.LedModeId;
        caps.StatusMessage = $"{snap.DeviceName} · {(snap.CodexMode ? "Codex 模式" : "标准模式")}";
        return caps;
    }

    public DeviceTuningResult ApplySettings(string deviceId, DeviceTuningUpdate update)
    {
        var messages = new List<string>();
        bool anyFailed = false;

        if (update.Lighting is { } led)
        {
            byte mode = (byte)Math.Clamp(led.Mode, 0, 255);
            byte bright = (byte)Math.Clamp(led.Brightness, 0, 100);
            var existing = SnapshotCache.TryGetValue(deviceId, out var snap) ? snap : null;
            byte r = existing?.LedR ?? 0xFF;
            byte g = existing?.LedG ?? 0xFF;
            byte b = existing?.LedB ?? 0xFF;
            byte speed = existing?.LedSpeed ?? 50;
            var res = SetMatrixLighting(deviceId, bright > 0 && mode != 0, mode, r, g, b, bright, speed);
            messages.Add(res.Message);
            if (!res.Success) anyFailed = true;
        }

        return new DeviceTuningResult(
            !anyFailed,
            messages.Count > 0 ? string.Join("；", messages) : "无可应用的 MADE90 参数",
            QueryCapabilities(deviceId));
    }

    public static MelGeekStudioSnapshot ReadStudioSnapshot(string deviceId, bool includeKeymap = true)
    {
        string? fw = null;
        int? battery = null;
        bool isCharging = false;
        bool permDenied = false;

        lock (IoLock)
        {
            using var session = OpenConfigSession(out permDenied, out string? openErr);
            if (session == null)
            {
                return EmptySnapshot(deviceId, permDenied, openErr ?? "未找到 MADE90 0xFF60 配置通道");
            }

            if (OperatingSystem.IsMacOS())
            {
                var macIfaces = MacIOKitHid.Enumerate(MelGeekMade90Protocol.VendorId, MelGeekMade90Protocol.ProductId);
                TryReadCodexStatusMac(macIfaces, out battery, out isCharging, out fw, out _);
            }
            else
            {
                var winIfaces = HidSafe.EnumerateDevices(MelGeekMade90Protocol.VendorId, MelGeekMade90Protocol.ProductId).ToList();
                TryReadCodexStatusWin(winIfaces, out battery, out isCharging, out fw);
            }

            ushort route = session.DetectRoute();

            string devName = "MADE90";
            var nameFrame = session.Exchange(MelGeekMade90Protocol.BuildReadDeviceName(route), 0x01, 0x09, 300);
            if (nameFrame is { } nf)
            {
                string decoded = MelGeekMade90Protocol.DecodeAsciiPayload(nf.Payload);
                if (!string.IsNullOrWhiteSpace(decoded)) devName = decoded;
            }

            byte activeProfile = 0;
            var profFrame = session.Exchange(MelGeekMade90Protocol.BuildReadActiveProfile(route), 0x01, 0x0C, 300);
            if (profFrame is { } pf && pf.Payload.Length >= 1)
                activeProfile = pf.Payload[0];

            var profileNames = new List<string>();
            for (byte i = 0; i < 4; i++)
            {
                var pn = session.Exchange(MelGeekMade90Protocol.BuildReadProfileName(i, route), 0x01, 0x17, 250);
                profileNames.Add(pn is { } pnf
                    ? (string.IsNullOrWhiteSpace(MelGeekMade90Protocol.DecodeAsciiPayload(pnf.Payload)) ? $"方案 {i + 1}" : MelGeekMade90Protocol.DecodeAsciiPayload(pnf.Payload))
                    : $"方案 {i + 1}");
            }

            bool sleepEnabled = true;
            int sleepSeconds = 300;
            var sleepFrame = session.Exchange(MelGeekMade90Protocol.BuildReadSleepConfig(route), 0x01, 0x0E, 250);
            if (sleepFrame is { } sf && sf.Payload.Length >= 3)
            {
                sleepEnabled = sf.Payload[0] != 0;
                sleepSeconds = BinaryPrimitives.ReadUInt16LittleEndian(sf.Payload.AsSpan(1, 2));
            }

            bool codexMode = false;
            var codexFrame = session.Exchange(MelGeekMade90Protocol.BuildReadCodexMode(route), 0x01, 0x2E, 250);
            if (codexFrame is { } cf && cf.Payload.Length >= 2)
                codexMode = cf.Payload[1] != 0;

            bool ledPower = true;
            var ledPowFrame = session.Exchange(MelGeekMade90Protocol.BuildReadLedPower(route), 0x06, 0x20, 250);
            if (ledPowFrame is { } lpf && lpf.Payload.Length >= 1)
                ledPower = lpf.Payload[0] != 0;

            byte ledModeId = 1;
            var supportedModes = new List<byte>();
            var modeListFrame = session.Exchange(MelGeekMade90Protocol.BuildReadLedModeList(route), 0x06, 0x22, 300);
            if (modeListFrame is { } mlf && mlf.Payload.Length >= 2)
            {
                ledModeId = mlf.Payload[0];
                for (int i = 6; i < mlf.Payload.Length; i++)
                    supportedModes.Add(mlf.Payload[i]);
            }

            byte ledR = 255, ledG = 255, ledB = 255, ledBright = 80, ledSpeed = 50;
            var detailFrame = session.Exchange(MelGeekMade90Protocol.BuildReadLedModeDetail(ledModeId, route), 0x06, 0x23, 250);
            if (detailFrame is { } df && df.Payload.Length >= 5)
            {
                ledR = df.Payload[0];
                ledG = df.Payload[1];
                ledB = df.Payload[2];
                ledBright = df.Payload[3];
                ledSpeed = df.Payload[4];
            }

            byte activeLayer = 0;
            var layerFrame = session.Exchange(MelGeekMade90Protocol.BuildReadActiveLayer(route), 0x02, 0x01, 250);
            if (layerFrame is { } lf && lf.Payload.Length >= 1)
                activeLayer = lf.Payload[0];

            var layers = new Dictionary<byte, MelGeekKeyBinding[]>();
            if (includeKeymap)
            {
                for (byte layer = 0; layer < MelGeekMade90Protocol.LayerCount; layer++)
                {
                    var keys = new MelGeekKeyBinding[MelGeekMade90Protocol.KeyCount];
                    for (int start = 0; start < MelGeekMade90Protocol.KeyCount; start += 12)
                    {
                        byte sIdx = (byte)start;
                        byte eIdx = (byte)Math.Min(MelGeekMade90Protocol.KeyCount - 1, start + 11);
                        var chunk = session.Exchange(
                            MelGeekMade90Protocol.BuildReadKeymapRange(layer, sIdx, eIdx, route),
                            0x02, 0x03, 350,
                            f => f.Payload.Length >= 3 && f.Payload[0] == layer && f.Payload[1] == sIdx);
                        if (chunk is { } ck && ck.Payload.Length >= 3)
                        {
                            int count = ck.Payload[2] - ck.Payload[1] + 1;
                            for (int i = 0; i < count && sIdx + i < MelGeekMade90Protocol.KeyCount; i++)
                            {
                                int off = 3 + i * 4;
                                if (off + 4 <= ck.Payload.Length)
                                    keys[sIdx + i] = new MelGeekKeyBinding(ck.Payload[off], ck.Payload[off + 1], ck.Payload[off + 2], ck.Payload[off + 3]);
                            }
                        }
                    }
                    layers[layer] = keys;
                }
            }

            var snapshot = new MelGeekStudioSnapshot(
                deviceId,
                devName,
                fw,
                battery,
                isCharging,
                IsOnline: true,
                PermissionDenied: false,
                codexMode,
                activeLayer,
                activeProfile,
                profileNames,
                sleepEnabled,
                sleepSeconds,
                ledPower,
                ledModeId,
                ledR,
                ledG,
                ledB,
                ledBright,
                ledSpeed,
                supportedModes,
                layers,
                null);
            if (includeKeymap)
                SnapshotCache[deviceId] = snapshot;
            return snapshot;
        }
    }

    public static MelGeekWriteOutcome WriteKeyBinding(string deviceId, byte layer, byte keyIndex, MelGeekKeyBinding binding)
    {
        if (layer >= MelGeekMade90Protocol.LayerCount || keyIndex >= MelGeekMade90Protocol.KeyCount)
            return new MelGeekWriteOutcome(false, "按键层或键索引超出 MADE90 范围。");

        lock (IoLock)
        {
            using var session = OpenConfigSession(out _, out string? err);
            if (session == null)
                return new MelGeekWriteOutcome(false, err ?? "未检测到 MADE90 配置接口。");

            ushort route = session.DetectRoute();
            _ = session.Exchange(MelGeekMade90Protocol.BuildSetActiveLayer(layer, route), 0x02, 0x02, 250);
            var ack = session.Exchange(MelGeekMade90Protocol.BuildWriteSingleKey(layer, keyIndex, binding, route), 0x02, 0x04, 400);
            if (ack == null)
                return new MelGeekWriteOutcome(false, "键盘未返回改键确认帧。");

            if (SnapshotCache.TryGetValue(deviceId, out var cached) && cached.Layers.TryGetValue(layer, out var arr))
            {
                var updated = (MelGeekKeyBinding[])arr.Clone();
                updated[keyIndex] = binding;
                var nextLayers = new Dictionary<byte, MelGeekKeyBinding[]>(cached.Layers) { [layer] = updated };
                SnapshotCache[deviceId] = cached with { ActiveLayer = layer, Layers = nextLayers };
            }
            return new MelGeekWriteOutcome(true, $"已写入键位：{binding.FormatLabel()}");
        }
    }

    public static MelGeekWriteOutcome SetActiveLayer(string deviceId, byte layer)
    {
        if (layer >= MelGeekMade90Protocol.LayerCount)
            return new MelGeekWriteOutcome(false, "无效的按键层。");

        lock (IoLock)
        {
            using var session = OpenConfigSession(out _, out string? err);
            if (session == null)
                return new MelGeekWriteOutcome(false, err ?? "未检测到 MADE90 配置接口。");

            ushort route = session.DetectRoute();
            var ack = session.Exchange(MelGeekMade90Protocol.BuildSetActiveLayer(layer, route), 0x02, 0x02, 350);
            if (ack == null)
                return new MelGeekWriteOutcome(false, "切换按键层未收到确认。");

            if (SnapshotCache.TryGetValue(deviceId, out var cached))
                SnapshotCache[deviceId] = cached with { ActiveLayer = layer };
            return new MelGeekWriteOutcome(true, $"已切换到 {MelGeekMade90Protocol.LayerNames[layer]}");
        }
    }

    public static MelGeekWriteOutcome SetCodexMode(string deviceId, bool enabled)
    {
        lock (IoLock)
        {
            using var session = OpenConfigSession(out _, out string? err);
            if (session == null)
                return new MelGeekWriteOutcome(false, err ?? "未检测到 MADE90 配置接口。");

            ushort route = session.DetectRoute();
            var ack = session.Exchange(MelGeekMade90Protocol.BuildSetCodexMode(enabled, route), 0x01, 0x2F, 500);
            if (ack == null)
                return new MelGeekWriteOutcome(false, "切换 Codex 模式未收到确认。");

            if (SnapshotCache.TryGetValue(deviceId, out var cached))
                SnapshotCache[deviceId] = cached with { CodexMode = enabled };
            return new MelGeekWriteOutcome(true, enabled ? "已切换至 Codex 模式" : "已切换至标准模式");
        }
    }

    public static MelGeekWriteOutcome SetMatrixLighting(
        string deviceId, bool powerOn, byte modeId, byte r, byte g, byte b, byte brightness, byte speed)
    {
        lock (IoLock)
        {
            using var session = OpenConfigSession(out _, out string? err);
            if (session == null)
                return new MelGeekWriteOutcome(false, err ?? "未检测到 MADE90 配置接口。");

            ushort route = session.DetectRoute();
            _ = session.Exchange(MelGeekMade90Protocol.BuildSetLedPower(powerOn, route), 0x06, 0x21, 300);
            var ack = session.Exchange(
                MelGeekMade90Protocol.BuildWriteLedMode(modeId, r, g, b, brightness, speed, 0x00, route),
                0x06, 0x24, 400);
            if (ack == null)
                return new MelGeekWriteOutcome(false, "写入灯效未收到键盘确认。");

            if (SnapshotCache.TryGetValue(deviceId, out var cached))
            {
                SnapshotCache[deviceId] = cached with
                {
                    LedPower = powerOn,
                    LedModeId = modeId,
                    LedR = r,
                    LedG = g,
                    LedB = b,
                    LedBrightness = brightness,
                    LedSpeed = speed,
                };
            }
            return new MelGeekWriteOutcome(true, "已应用 MADE90 矩阵灯效。");
        }
    }

    public static MelGeekWriteOutcome SetOutframeMode(string deviceId, byte zone, byte effectId)
    {
        lock (IoLock)
        {
            using var session = OpenConfigSession(out _, out string? err);
            if (session == null)
                return new MelGeekWriteOutcome(false, err ?? "未检测到 MADE90 配置接口。");

            ushort route = session.DetectRoute();
            var ack = session.Exchange(MelGeekMade90Protocol.BuildWriteOutframeMode(zone, effectId, route), 0x11, 0x04, 350);
            return ack != null
                ? new MelGeekWriteOutcome(true, "已更新 MADE90 顶部氛围灯。")
                : new MelGeekWriteOutcome(false, "设置氛围灯未收到确认。");
        }
    }

    // ── Platform HID Transport Helpers ───────────────────────────────────────────

    private static string NormalizeDisplayName(string? rawProduct, bool is24G)
    {
        string baseName = string.IsNullOrWhiteSpace(rawProduct) ? "MelGeek MADE90" : rawProduct.Trim();
        if (!baseName.Contains("MelGeek", StringComparison.OrdinalIgnoreCase))
            baseName = $"MelGeek {baseName}";
        if (is24G && !baseName.Contains("2.4G", StringComparison.OrdinalIgnoreCase))
            baseName += " (2.4G)";
        return baseName;
    }

    private static MelGeekStudioSnapshot EmptySnapshot(string deviceId, bool permissionDenied, string error)
        => new(deviceId, "MelGeek MADE90", null, null, false, false, permissionDenied, false, 0, 0,
            ["Onboard 1", "Onboard 2", "Onboard 3", "Onboard 4"], true, 300, true, 1, 255, 255, 255, 80, 50,
            [], new Dictionary<byte, MelGeekKeyBinding[]>(), error);

    private static bool TryReadCodexStatusMac(
        IReadOnlyList<MacHidInterfaceInfo> interfaces,
        out int? battery, out bool isCharging, out string? firmwareVersion, out bool permDenied)
    {
        battery = null;
        isCharging = false;
        firmwareVersion = null;
        permDenied = false;

        var codexIface = interfaces.FirstOrDefault(i => i.HasUsage(MelGeekMade90Protocol.CodexUsagePage, MelGeekMade90Protocol.CodexUsage));
        if (codexIface == null)
            return false;

        using var conn = MacIOKitHid.MacHidConnection.TryOpen(codexIface, out int openRet);
        if (conn == null)
        {
            permDenied = openRet == MacIOKitHid.kIOReturnNotPermitted;
            return false;
        }

        var reports = MelGeekMade90Protocol.BuildCodexJsonRpcReports("{\"id\":1,\"method\":\"device.status\"}");
        conn.DrainInputReports();
        foreach (var rep in reports)
        {
            if (!conn.WriteOutputReport(MelGeekMade90Protocol.CodexReportId, rep))
                return false;
        }

        using var ms = new MemoryStream();
        for (int i = 0; i < 6; i++)
        {
            var pkt = conn.ReadInputReport(280);
            if (pkt == null) break;
            var chunk = MelGeekMade90Protocol.ExtractCodexJsonBytes(pkt);
            if (chunk.IsEmpty) continue;
            ms.Write(chunk);
            string json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            if (MelGeekMade90Protocol.TryParseCodexDeviceStatus(json, out battery, out isCharging, out firmwareVersion))
                return true;
        }
        return false;
    }

    private static bool TryReadCodexStatusWin(
        IReadOnlyList<HidDevice> devices,
        out int? battery, out bool isCharging, out string? firmwareVersion)
    {
        battery = null;
        isCharging = false;
        firmwareVersion = null;

        var codexDev = devices.FirstOrDefault(d => d.GetMaxOutputReportLength() >= 64 && d.GetMaxFeatureReportLength() >= 64);
        if (codexDev == null || !codexDev.TryOpen(out var stream) || stream == null)
            return false;

        using (stream)
        {
            stream.ReadTimeout = 300;
            stream.WriteTimeout = 300;
            var reports = MelGeekMade90Protocol.BuildCodexJsonRpcReports("{\"id\":1,\"method\":\"device.status\"}");
            try
            {
                foreach (var rep in reports)
                    stream.Write(rep);

                var buf = new byte[64];
                using var ms = new MemoryStream();
                for (int i = 0; i < 6; i++)
                {
                    int read = stream.Read(buf, 0, buf.Length);
                    if (read <= 0) break;
                    var chunk = MelGeekMade90Protocol.ExtractCodexJsonBytes(buf.AsSpan(0, read));
                    if (chunk.IsEmpty) continue;
                    ms.Write(chunk);
                    string json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    if (MelGeekMade90Protocol.TryParseCodexDeviceStatus(json, out battery, out isCharging, out firmwareVersion))
                        return true;
                }
            }
            catch (Exception ex)
            {
                Diag.Log($"[MelGeek] Codex status read failed: {ex.Message}");
            }
        }
        return false;
    }

    private static ConfigSession? OpenConfigSession(out bool permDenied, out string? error)
    {
        permDenied = false;
        error = null;

        if (OperatingSystem.IsMacOS())
        {
            var interfaces = MacIOKitHid.Enumerate(MelGeekMade90Protocol.VendorId, MelGeekMade90Protocol.ProductId);
            var cfgIface = interfaces.FirstOrDefault(i => i.HasUsage(MelGeekMade90Protocol.ConfigUsagePage, MelGeekMade90Protocol.ConfigUsage));
            if (cfgIface == null)
            {
                error = "未找到 MADE90 0xFF60 配置通道。";
                return null;
            }
            var conn = MacIOKitHid.MacHidConnection.TryOpen(cfgIface, out int ret);
            if (conn == null)
            {
                permDenied = ret == MacIOKitHid.kIOReturnNotPermitted;
                error = permDenied
                    ? "缺少 macOS「输入监控」权限，请在系统设置中授权并重启 GearDeck。"
                    : $"无法打开 MADE90 配置通道（IOKit 0x{ret:X8}）。";
                return null;
            }
            return new ConfigSession(conn, null);
        }

        var winDev = HidSafe.EnumerateDevices(MelGeekMade90Protocol.VendorId, MelGeekMade90Protocol.ProductId)
            .FirstOrDefault(d => d.GetMaxFeatureReportLength() == 0 && d.GetMaxOutputReportLength() >= 64);
        if (winDev == null)
        {
            error = "未找到 MADE90 0xFF60 配置通道。";
            return null;
        }
        if (!winDev.TryOpen(out var stream) || stream == null)
        {
            error = "无法打开 MADE90 HID 配置接口（可能被官方驱动占用）。";
            return null;
        }
        stream.ReadTimeout = 350;
        stream.WriteTimeout = 350;
        return new ConfigSession(null, stream);
    }

    private sealed class ConfigSession : IDisposable
    {
        private readonly MacIOKitHid.MacHidConnection? _mac;
        private readonly HidStream? _win;
        private ushort? _route;

        public ConfigSession(MacIOKitHid.MacHidConnection? mac, HidStream? win)
        {
            _mac = mac;
            _win = win;
        }

        public ushort DetectRoute()
        {
            if (_route.HasValue) return _route.Value;
            // Try wireless paired keyboard route 0x0001 first, fall back to direct local route 0x0000
            if (Exchange(MelGeekMade90Protocol.BuildReadDeviceName(MelGeekMade90Protocol.DefaultRouteWireless), 0x01, 0x09, 240) != null)
            {
                _route = MelGeekMade90Protocol.DefaultRouteWireless;
                return _route.Value;
            }
            if (Exchange(MelGeekMade90Protocol.BuildReadDeviceName(MelGeekMade90Protocol.DefaultRouteLocal), 0x01, 0x09, 240) != null)
            {
                _route = MelGeekMade90Protocol.DefaultRouteLocal;
                return _route.Value;
            }
            _route = MelGeekMade90Protocol.DefaultRouteWireless;
            return _route.Value;
        }

        public MelGeekConfigFrame? Exchange(
            byte[] request, byte expectedMod, byte expectedCmd, int timeoutMs,
            Func<MelGeekConfigFrame, bool>? predicate = null)
        {
            if (_mac != null)
            {
                _mac.DrainInputReports();
                if (!_mac.WriteOutputReport(0, request))
                    return null;
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    var raw = _mac.ReadInputReport(timeoutMs);
                    if (raw == null) break;
                    if (!MelGeekMade90Protocol.TryParseConfigFrame(raw, out var frame)) continue;
                    if (frame.Module == MelGeekMade90Protocol.ModBatteryEvent) continue;
                    if (frame.Module == expectedMod && frame.Command == expectedCmd && (predicate == null || predicate(frame)))
                        return frame;
                }
                return null;
            }

            if (_win != null)
            {
                try
                {
                    // HidSharp Output Report expects leading Report ID 0x00 when MaxOutputReportLength == 65
                    byte[] tx = _win.Device.GetMaxOutputReportLength() > 64
                        ? new byte[] { 0x00 }.Concat(request).ToArray()
                        : request;
                    _win.Write(tx);

                    int bufLen = Math.Max(64, _win.Device.GetMaxInputReportLength());
                    var rx = new byte[bufLen];
                    for (int attempt = 0; attempt < 6; attempt++)
                    {
                        int n = _win.Read(rx, 0, rx.Length);
                        if (n <= 0) break;
                        if (!MelGeekMade90Protocol.TryParseConfigFrame(rx.AsSpan(0, n), out var frame)) continue;
                        if (frame.Module == MelGeekMade90Protocol.ModBatteryEvent) continue;
                        if (frame.Module == expectedMod && frame.Command == expectedCmd && (predicate == null || predicate(frame)))
                            return frame;
                    }
                }
                catch (Exception ex)
                {
                    Diag.Log($"[MelGeek] HID exchange failed (mod=0x{expectedMod:X2}, cmd=0x{expectedCmd:X2}): {ex.Message}");
                }
            }
            return null;
        }

        public void Dispose()
        {
            _mac?.Dispose();
            _win?.Dispose();
        }
    }
}
