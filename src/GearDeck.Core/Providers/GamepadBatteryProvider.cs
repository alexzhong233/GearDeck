using System.Runtime.InteropServices;
using HidSharp;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;
using GearDeck.Core.Services;

namespace GearDeck.Core.Providers;

/// <summary>
/// 手柄通用电量提供器：
/// 1. Sony DualShock 4 / DualSense / DualSense Edge (054C:05C4/09CC/0BA0/0CE6/0DF2) 被动 Input Report 解析；
/// 2. Nintendo Switch Pro / Joy-Con (057E:2009/2006/2007) 原生 HID 电量解析；
/// 3. 8BitDo (2DC8) 手柄识别 + Windows XInput 无线 Xbox / 第三方手柄电量查询（自动去重 Flydigi 0x37D7）。
/// </summary>
public sealed class GamepadBatteryProvider : ITunablePeripheralProvider
{
    public const string ProviderName = "Gamepad";
    public string Name => ProviderName;

    private static readonly HashSet<ushort> Ds4Pids = [0x05C4, 0x09CC, 0x0BA0];
    private static readonly HashSet<ushort> DualSensePids = [0x0CE6, 0x0DF2];
    private static readonly HashSet<ushort> NintendoSwitchPids = [0x2009, 0x2006, 0x2007];

    public bool CanHandleDevice(string deviceId)
        => deviceId.StartsWith("ps:", StringComparison.OrdinalIgnoreCase)
        || deviceId.StartsWith("nintendo:", StringComparison.OrdinalIgnoreCase)
        || deviceId.StartsWith("8bitdo:", StringComparison.OrdinalIgnoreCase)
        || deviceId.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<PeripheralDevice> Enumerate()
    {
        var results = new List<PeripheralDevice>();
        bool hasFlydigi = HidSafe.EnumerateDevicesByVendor(0x37D7).Any(d => (d.ProductID >> 12) == 2);

        try { PollPlayStation(results); } catch (Exception ex) { Diag.Log($"DualSense/DS4: {ex.Message}"); }
        try { PollNintendo(results); } catch (Exception ex) { Diag.Log($"SwitchPro: {ex.Message}"); }
        try { Poll8BitDo(results); } catch (Exception ex) { Diag.Log($"8BitDo: {ex.Message}"); }
        if (OperatingSystem.IsWindows())
        {
            try { PollXInput(results, skipGenericIfFlydigiAwake: hasFlydigi); } catch (Exception ex) { Diag.Log($"XInput: {ex.Message}"); }
        }

        return results;
    }

    private static void PollPlayStation(List<PeripheralDevice> results)
    {
        var pads = HidSafe.EnumerateDevicesByVendor(0x054C)
            .Where(d => (Ds4Pids.Contains((ushort)d.ProductID) || DualSensePids.Contains((ushort)d.ProductID))
                        && HidSafe.PrimaryUsage(d) == (0x0001, 0x0005))
            .GroupBy(d => (ushort)d.ProductID);

        foreach (var g in pads)
        {
            ushort pid = g.Key;
            var dev = g.First();
            using var ch = HidChannel.TryOpen(dev);
            if (ch == null) continue;

            bool bt = HidSafe.MaxInputLen(dev) > 64;
            string? dongleFirmware = null;
            Ds5DongleProtocol.DongleStatus? dongleStatus = null;
            if (!bt && DualSensePids.Contains(pid) && HidSafe.MaxFeatureLen(dev) >= Ds5DongleProtocol.ReportLength)
            {
                try
                {
                    if (ch.ReadFeature(0xF8) is { } firmwareReport)
                        dongleFirmware = Ds5DongleProtocol.ParseFirmware(firmwareReport);
                    if (dongleFirmware != null && ch.ReadFeature(0xF9) is { } statusReport)
                        dongleStatus = Ds5DongleProtocol.ParseStatus(statusReport);
                }
                catch { }
            }

            bool isDongle = dongleFirmware != null;
            bool gotBattery = false;
            bool dongleSleeping = dongleStatus is not { ControllerConnected: true };
            if (bt && HidSafe.MaxFeatureLen(dev) >= 16)
                _ = ch.ReadFeature(0x05);

            var dl = Environment.TickCount64 + 350;
            while (Environment.TickCount64 < dl)
            {
                var r = ch.Read(90);
                if (r == null || r.Length < 32) continue;

                int? pct = null;
                bool charging = false;

                if (Ds4Pids.Contains(pid))
                {
                    int at = r[0] == 0x01 ? 30 : r[0] == 0x11 ? 32 : 0;
                    if (at == 0 || r.Length <= at || (r[0] == 0x01 && bt)) continue;
                    int lvl = r[at] & 0x0F;
                    bool cable = (r[at] & 0x10) != 0;
                    if (pid == 0x0BA0 && r[at] == 0) break;
                    pct = cable ? (lvl >= 11 ? 100 : Math.Clamp(lvl * 10, 0, 100)) : Math.Clamp(lvl * 10 + 5, 0, 100);
                    charging = cable && lvl < 11;
                }
                else
                {
                    int at = r[0] == 0x01 ? 53 : r[0] == 0x31 ? 54 : 0;
                    if (at == 0 || r.Length <= at || (r[0] == 0x01 && bt)) continue;
                    int lvl = r[at] & 0x0F;
                    int st = r[at] >> 4;
                    pct = st == 0x02 ? 100 : Math.Clamp(lvl * 10 + 5, 0, 100);
                    charging = st is 0x01 or 0x02;
                }

                string name = Ds4Pids.Contains(pid) ? "DualShock 4"
                    : pid == 0x0DF2 ? "DualSense Edge" : "DualSense";
                gotBattery = true;

                results.Add(new PeripheralDevice
                {
                    Id = $"ps:054C-{pid:X4}",
                    VendorId = 0x054C,
                    ProductId = pid,
                    Name = isDongle ? $"{name} (DS5Dongle)" : name,
                    Kind = DeviceKind.Controller,
                    Provider = ProviderName,
                    Connected = true,
                    IsSleeping = isDongle && dongleSleeping,
                    Transport = isDongle ? "2.4G / DS5Dongle" : bt ? "Bluetooth" : "USB",
                    BatteryPercent = pct,
                    State = charging ? BatteryState.Charging : BatteryState.Normal,
                    Note = isDongle ? $"固件 {dongleFirmware} · BT 信号 {dongleStatus?.Rssi.ToString() ?? "未知"} dBm" : null,
                    LastUpdated = DateTimeOffset.Now,
                });
                break;
            }

            if (!gotBattery && (isDongle || !bt && DualSensePids.Contains(pid)))
            {
                string name = pid == 0x0DF2 ? "DualSense Edge" : "DualSense";
                results.Add(new PeripheralDevice
                {
                    Id = $"ps:054C-{pid:X4}",
                    VendorId = 0x054C,
                    ProductId = pid,
                    Name = isDongle ? $"{name} (DS5Dongle)" : name,
                    Kind = DeviceKind.Controller,
                    Provider = ProviderName,
                    Connected = true,
                    IsSleeping = isDongle,
                    Transport = isDongle ? "2.4G / DS5Dongle" : "USB",
                    BatteryPercent = null,
                    State = BatteryState.Unknown,
                    Note = isDongle
                        ? $"DS5Dongle 在线（{dongleFirmware} · 等待手柄蓝牙连接）"
                        : "USB 已连接（等待手柄上报电量）",
                    LastUpdated = DateTimeOffset.Now,
                });
            }
        }
    }

    public DeviceTuningCapabilities QueryCapabilities(string deviceId)
    {
        var caps = new DeviceTuningCapabilities { DeviceId = deviceId };
        if (!TryGetDs5Device(deviceId, out ushort pid))
        {
            caps.StatusMessage = "仅支持 DualSense / DualSense Edge 的 DS5Dongle 配置。";
            return caps;
        }

        using var ch = OpenDs5Dongle(pid);
        if (ch == null)
        {
            caps.StatusMessage = "未找到 DS5Dongle HID 配置通道。";
            return caps;
        }

        var firmware = Ds5DongleProtocol.ParseFirmware(ch.ReadFeature(0xF8) ?? []);
        var config = Ds5DongleProtocol.ParseConfig(ch.ReadFeature(0xF7) ?? []);
        var status = Ds5DongleProtocol.ParseStatus(ch.ReadFeature(0xF9) ?? []);
        if (firmware == null || config == null)
        {
            caps.StatusMessage = "无法读取 DS5Dongle 配置，请确认接收器已连接。";
            return caps;
        }

        PopulateDs5Capabilities(caps, config);
        caps.StatusMessage = $"已连接 DS5Dongle（{firmware}）" +
                             (status == null ? "" : $" · BT 信号 {status.Rssi} dBm");
        return caps;
    }

    public DeviceTuningResult ApplySettings(string deviceId, DeviceTuningUpdate update)
    {
        if (!TryGetDs5Device(deviceId, out ushort pid))
            return new DeviceTuningResult(false, "仅支持 DualSense / DualSense Edge 的 DS5Dongle 配置。");

        using var ch = OpenDs5Dongle(pid);
        if (ch == null)
            return new DeviceTuningResult(false, "无法打开 DS5Dongle HID 配置通道。");

        if (Ds5DongleProtocol.ParseFirmware(ch.ReadFeature(0xF8) ?? []) == null)
            return new DeviceTuningResult(false, "当前设备不是 DS5Dongle。");

        var rawConfig = ch.ReadFeature(0xF7);
        if (Ds5DongleProtocol.ParseConfig(rawConfig ?? []) == null)
            return new DeviceTuningResult(false, "无法读取 DS5Dongle 当前配置。");

        float? hapticsGain = null;
        int? speakerGain = null;
        int? pollingRateMode = null;
        int? controllerMode = null;
        if (update.FeatureChoice is { } choice)
        {
            switch (choice.Key)
            {
                case "ds5_haptics_gain":
                    hapticsGain = choice.Code / 10.0f;
                    break;
                case "ds5_speaker_gain":
                    speakerGain = Math.Clamp(choice.Code, 0, 7);
                    break;
                case "ds5_polling_mode":
                    pollingRateMode = Math.Clamp(choice.Code, 0, 3);
                    break;
                case "ds5_ctrl_mode":
                    controllerMode = Math.Clamp(choice.Code, 0, 2);
                    break;
                default:
                    return new DeviceTuningResult(false, $"DS5Dongle 不支持该选项：{choice.Key}");
            }
        }

        int? inactiveMinutes = update.SleepSeconds is { } sleepSeconds
            ? Math.Clamp((int)Math.Round(sleepSeconds / 60.0, MidpointRounding.AwayFromZero), 0, 60)
            : null;
        bool? disableLed = update.FeatureToggle is { Key: "ds5_disable_led" } toggle
            ? toggle.Enabled
            : null;
        if (update.FeatureToggle is { Key: not "ds5_disable_led" } unsupportedToggle)
            return new DeviceTuningResult(false, $"DS5Dongle 不支持该开关：{unsupportedToggle.Key}");

        if (!ch.WriteFeature(Ds5DongleProtocol.BuildUpdateConfigReport(
                rawConfig!, hapticsGain, speakerGain, inactiveMinutes, disableLed, pollingRateMode, controllerMode)))
            return new DeviceTuningResult(false, "DS5Dongle 配置写入失败。");

        Thread.Sleep(30);
        if (!ch.WriteFeature(Ds5DongleProtocol.BuildSaveFlashReport()))
            return new DeviceTuningResult(false, "DS5Dongle 配置已更新，但保存到 Flash 失败。");

        Thread.Sleep(50);
        return new DeviceTuningResult(true, "已写入 DS5Dongle 配置并保存到 Flash。", QueryCapabilities(deviceId));
    }

    private static bool TryGetDs5Device(string deviceId, out ushort pid)
    {
        pid = 0;
        return ProviderIdHelper.TryParseVidPid(deviceId, out ushort vid, out pid)
               && vid == 0x054C && DualSensePids.Contains(pid);
    }

    private static HidChannel? OpenDs5Dongle(ushort pid)
    {
        var devices = HidSafe.EnumerateDevices(0x054C, pid)
            .Where(d => HidSafe.MaxFeatureLen(d) >= Ds5DongleProtocol.ReportLength)
            .OrderByDescending(d => HidSafe.PrimaryUsage(d) == (0x0001, 0x0005))
            .ToList();

        foreach (var device in devices)
        {
            var probe = HidChannel.TryOpen(device);
            if (probe == null) continue;
            if (Ds5DongleProtocol.ParseFirmware(probe.ReadFeature(0xF8) ?? []) != null)
                return probe;
            probe.Dispose();
        }
        return null;
    }

    private static void PopulateDs5Capabilities(
        DeviceTuningCapabilities caps,
        Ds5DongleProtocol.DongleConfig config)
    {
        caps.IsOnline = true;
        caps.SupportsSleepTimeout = true;
        caps.MinSleepSeconds = 0;
        caps.MaxSleepSeconds = 3600;
        caps.SupportedSleepSeconds = [300, 600, 900, 1800, 3600, 0];
        caps.CurrentSleepSeconds = config.InactiveMinutes * 60;
        caps.FeatureToggles.Add(new("ds5_disable_led", "关闭 Pico 板载指示灯", config.DisablePicoLed));
        caps.ChoiceGroups.Add(new(
            "ds5_polling_mode", "回报率模式", config.PollingRateMode,
            [new(0, "250 Hz"), new(1, "500 Hz"), new(2, "1000 Hz"), new(3, "实时")]));
        caps.ChoiceGroups.Add(new(
            "ds5_ctrl_mode", "手柄模式", config.ControllerMode,
            [new(0, "DS5"), new(1, "DSE"), new(2, "自动")]));

        var hapticsOptions = new List<LodOption>
        {
            new(10, "1.0x"), new(12, "1.2x"), new(15, "1.5x"), new(18, "1.8x"), new(20, "2.0x"),
        };
        int hapticsCode = (int)MathF.Round(config.HapticsGain * 10);
        if (hapticsOptions.All(option => option.Code != hapticsCode))
            hapticsOptions.Add(new LodOption(hapticsCode, $"{config.HapticsGain:0.0}x"));
        caps.ChoiceGroups.Add(new("ds5_haptics_gain", "震动增益", hapticsCode, hapticsOptions));

        var speakerOptions = new List<LodOption> { new(0, "自动") };
        for (int level = 1; level <= 7; level++) speakerOptions.Add(new LodOption(level, level.ToString()));
        caps.ChoiceGroups.Add(new("ds5_speaker_gain", "扬声器增益", config.SpeakerGain, speakerOptions));
    }

    private static void PollNintendo(List<PeripheralDevice> results)
    {
        var pads = HidSafe.EnumerateDevicesByVendor(0x057E)
            .Where(d => NintendoSwitchPids.Contains((ushort)d.ProductID))
            .GroupBy(d => (ushort)d.ProductID);

        foreach (var g in pads)
        {
            ushort pid = g.Key;
            var dev = g.FirstOrDefault(d => HidSafe.PrimaryUsage(d) == (0x0001, 0x0005)) ?? g.First();
            bool bt = HidSafe.MaxInputLen(dev) > 64 || !dev.DevicePath.Contains("vid_057e", StringComparison.OrdinalIgnoreCase);

            int? pct = null;
            bool charging = false;

            using var ch = HidChannel.TryOpen(dev);
            if (ch != null)
            {
                var dl = Environment.TickCount64 + 350;
                while (Environment.TickCount64 < dl)
                {
                    var r = ch.Read(90);
                    if (r == null) continue;
                    if (ParseSwitchBatteryReport(r) is { } parsed)
                    {
                        pct = parsed.Percent;
                        charging = parsed.Charging;
                        break;
                    }
                }
            }

            string name = DeviceCatalogService.TryLookup(0x057E, pid, out var cat) && cat != null
                ? cat.Model
                : pid switch
                {
                    0x2009 => "Nintendo Switch Pro Controller",
                    0x2006 => "Nintendo Joy-Con (L)",
                    0x2007 => "Nintendo Joy-Con (R)",
                    _ => $"Nintendo Controller {pid:X4}",
                };

            results.Add(new PeripheralDevice
            {
                Id = $"nintendo:057E-{pid:X4}",
                VendorId = 0x057E,
                ProductId = pid,
                Name = name,
                Kind = DeviceKind.Controller,
                Provider = ProviderName,
                Connected = true,
                IsSleeping = pct == null && bt,
                Transport = bt ? "Bluetooth" : "USB",
                BatteryPercent = pct,
                State = charging ? BatteryState.Charging : (pct.HasValue ? BatteryState.Normal : BatteryState.Unknown),
                Note = pct == null ? "已连接 Switch 控制器（按任意键激活输入帧后可读电量）" : null,
                LastUpdated = DateTimeOffset.Now,
            });
        }
    }

    internal static (int Percent, bool Charging)? ParseSwitchBatteryReport(ReadOnlySpan<byte> report)
    {
        if (report.Length < 4 || report[0] is not (0x30 or 0x21 or 0x31))
            return null;

        int nibble = (report[2] >> 4) & 0x0F;
        bool charging = (nibble & 0x01) != 0;
        int level = (nibble >> 1) & 0x07;
        int pct = level switch
        {
            0 => 5,
            1 => 20,
            2 => 45,
            3 => 75,
            _ => 100,
        };
        return (pct, charging);
    }

    private static void Poll8BitDo(List<PeripheralDevice> results)
    {
        var pads = HidSafe.EnumerateDevicesByVendor(0x2DC8)
            .GroupBy(d => (ushort)d.ProductID);

        foreach (var g in pads)
        {
            ushort pid = g.Key;
            string? rawName = g.Select(HidSafe.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            bool catalogHit = DeviceCatalogService.TryLookup(0x2DC8, pid, out var cat);
            string name = catalogHit && cat != null
                ? cat.Model
                : (!string.IsNullOrWhiteSpace(rawName) ? rawName.Trim() : $"8BitDo Controller {pid:X4}");
            string transport = catalogHit && cat != null && !string.IsNullOrWhiteSpace(cat.Transport)
                ? cat.Transport
                : "2.4G";

            results.Add(new PeripheralDevice
            {
                Id = $"8bitdo:2DC8-{pid:X4}",
                VendorId = 0x2DC8,
                ProductId = pid,
                Name = name,
                Kind = DeviceKind.Controller,
                Provider = ProviderName,
                Connected = true,
                IsSleeping = false,
                Transport = transport,
                Note = "已识别 八位堂 8BitDo 控制器（若处于 XInput 模式电量将关联显示）",
                LastUpdated = DateTimeOffset.Now,
            });
        }
    }

    private static void PollXInput(List<PeripheralDevice> results, bool skipGenericIfFlydigiAwake)
    {
        for (uint slot = 0; slot < 4; slot++)
        {
            var info = new XINPUT_BATTERY_INFORMATION();
            uint err = XInputGetBatteryInformation(slot, 0x00, ref info);
            if (err != 0 || info.BatteryType == 0x00) // Disconnected
                continue;

            if (skipGenericIfFlydigiAwake && slot == 0 && info.BatteryType == 0x01)
                continue; // 飞智直连 XInput 已由 FlydigiProvider 精确读取电量与型号

            bool isWired = info.BatteryType == 0x01;
            int? pct = info.BatteryType switch
            {
                0x02 or 0x03 or 0xFF => info.BatteryLevel switch
                {
                    0 => 5,
                    1 => 35,
                    2 => 70,
                    _ => 100,
                },
                _ => null,
            };

            results.Add(new PeripheralDevice
            {
                Id = $"xinput:slot-{slot}",
                Name = isWired ? $"Xbox 手柄 #{slot + 1} (有线)" : $"Xbox 无线手柄 #{slot + 1}",
                Kind = DeviceKind.Controller,
                Provider = ProviderName,
                Connected = true,
                IsSleeping = false,
                Transport = isWired ? "USB / XInput" : "Xbox Wireless / BT",
                BatteryPercent = pct,
                State = isWired ? BatteryState.Charging : BatteryState.Normal,
                Note = isWired ? "有线供电中" : "XInput 4 挡估算电量（满/中/低/空）",
                LastUpdated = DateTimeOffset.Now,
            });
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static extern uint XInputGetBatteryInformation(uint dwUserIndex, byte devType, ref XINPUT_BATTERY_INFORMATION pBatteryInformation);
}
