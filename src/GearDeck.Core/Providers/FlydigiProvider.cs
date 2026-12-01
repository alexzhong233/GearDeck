using System.Globalization;
using HidSharp;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>
/// 飞智 Flydigi 手柄与充电底座协议驱动：
/// - 新一代 VID 0x37D7 (`0x5A 0xA5`)：覆盖 八爪鱼 5 (PID 0x2501)、八爪鱼 6 / 6 Pro (PID 0x2502)、黑武士 5 Pro (PID 0x2401)；
///   支持电量/充电状态、板载 1–4 号配置切换 (`0xA1/0xA2`) 及 ForceAdapt 双扳机反馈模式切换 (`0x51`)；
/// - 八爪鱼 5 扩展协议：硬件开关 (`0x13`)、休眠 (`0x17`)、摇杆精度/灵敏度 (`0x15/0x16`)、RGB 380B 灯效 Blob (`167/168/169/166`)；
/// - 经典 DInput 协议 (`04B4:2412` / `05 EC` / `05 50 05`)：覆盖 八爪鱼 4 / 黑武士 4 Pro；
/// - 飞智幻影充电底座 CD2 (`37D7:6001`)：心跳、灯效头与 162 灯动画 Blob 分包写入。
/// </summary>
public sealed class FlydigiProvider : ITunablePeripheralProvider
{
    public const string ProviderName = "Flydigi";
    public const ushort FlydigiVid = 0x37D7;
    public const ushort DockCd2Pid = 0x6001;
    public const ushort Apex5Pid = 0x2501;
    public const ushort Apex6Pid = 0x2502;
    public const ushort Vader5Pid = 0x2401;
    public const ushort LegacyDInputVid = 0x04B4;
    public const ushort LegacyDInputPid = 0x2412;

    internal enum GenVariant { Apex6V3, Apex5V2, ClassicDInput }

    internal sealed record FlydigiInfoParsed(
        GenVariant Variant,
        byte DeviceType,
        string ModelName,
        int? BatteryPercent,
        BatteryState ChargeState,
        string Transport);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> LastTriggerModeByDevice =
        new(StringComparer.OrdinalIgnoreCase);

    public string Name => ProviderName;

    public bool CanHandleDevice(string deviceId)
        => deviceId.StartsWith("flydigi:", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<PeripheralDevice> Enumerate()
    {
        var results = new List<PeripheralDevice>();
        var all = HidSafe.EnumerateDevices();

        var flydigiGroups = all
            .Where(d => d.VendorID == FlydigiVid || (d.VendorID == LegacyDInputVid && d.ProductID == LegacyDInputPid))
            .GroupBy(d => ((ushort)d.VendorID, (ushort)d.ProductID));

        foreach (var g in flydigiGroups)
        {
            var (vid, pid) = g.Key;
            if (vid == FlydigiVid && pid == DockCd2Pid)
            {
                try
                {
                    var (dock, header) = ProbeDock(g);
                    results.Add(new PeripheralDevice
                    {
                        Id = $"flydigi:{FlydigiVid:X4}-{DockCd2Pid:X4}",
                        VendorId = FlydigiVid,
                        ProductId = DockCd2Pid,
                        Name = dock?.ModelName ?? "飞智充电底座 CD2",
                        Kind = DeviceKind.Controller,
                        Provider = ProviderName,
                        Connected = true,
                        IsSleeping = dock == null,
                        Transport = "USB",
                        BatteryPercent = null,
                        State = BatteryState.Unknown,
                        Note = dock == null
                            ? "底座已连接（将接收器/手柄开机连线后可读取八爪鱼 5 / 6 Pro 电量与配置）"
                            : BuildDockNote(dock, header),
                        LastUpdated = DateTimeOffset.Now,
                    });
                }
                catch (Exception ex)
                {
                    Diag.Log($"Flydigi {FlydigiVid:X4}:{DockCd2Pid:X4}: {ex.Message}");
                }
                continue;
            }

            if (vid == FlydigiVid && (pid >> 12) != 2)
                continue;

            try
            {
                var (info, firmware) = ProbeGroupInfo(g, vid, pid);
                string cleanName = info?.ModelName ?? GuessModelByPid(vid, pid);
                bool sleeping = info == null;

                results.Add(new PeripheralDevice
                {
                    Id = $"flydigi:{vid:X4}-{pid:X4}",
                    VendorId = vid,
                    ProductId = pid,
                    Name = cleanName,
                    Kind = DeviceKind.Controller,
                    Provider = ProviderName,
                    Connected = true,
                    IsSleeping = sleeping,
                    Transport = info?.Transport ?? "2.4G / USB",
                    BatteryPercent = info?.BatteryPercent,
                    State = info?.ChargeState ?? BatteryState.Unknown,
                    Note = sleeping
                        ? "接收器已连接（手柄关机或休眠中，唤醒手柄即可读取电量与切换板载配置）"
                        : (firmware == null ? null : $"固件 v{firmware}"),
                    LastUpdated = DateTimeOffset.Now,
                });
            }
            catch (Exception ex)
            {
                Diag.Log($"Flydigi {vid:X4}:{pid:X4}: {ex.Message}");
            }
        }

        return results;
    }

    public DeviceTuningCapabilities QueryCapabilities(string deviceId)
    {
        var caps = new DeviceTuningCapabilities { DeviceId = deviceId };
        if (!TryParseVidPid(deviceId, out ushort vid, out ushort pid))
        {
            caps.StatusMessage = "无效的飞智设备 ID。";
            return caps;
        }

        if (vid == FlydigiVid && pid == DockCd2Pid)
            return QueryDockCapabilities(caps);

        var devs = HidSafe.EnumerateDevices(vid, pid);
        var ch = OpenVendorInterface(devs, vid, pid);
        if (ch == null)
        {
            caps.IsOnline = false;
            caps.StatusMessage = "未找到飞智 0xFFA0 HID 控制接口（手柄关机时部分接收器不会开放配置通道）。";
            return caps;
        }

        using (ch)
        {
            var info = QueryInfo(ch, vid, pid);
            if (info == null)
            {
                caps.IsOnline = false;
                caps.StatusMessage = "手柄当前处于休眠/关机状态，请按手柄按键唤醒后再点击「读取当前硬件参数」。";
                return caps;
            }

            caps.IsOnline = true;
            caps.OnboardProfileCount = 4;
            caps.OnboardProfileNames = ["板载配置 1", "板载配置 2", "板载配置 3", "板载配置 4"];
            if (info.Variant is GenVariant.Apex6V3 or GenVariant.Apex5V2)
            {
                int? slot = QueryProfileSlot(ch, info.Variant);
                if (slot != null) caps.ActiveOnboardProfile = slot.Value;
            }

            if (info.Variant == GenVariant.Apex5V2 || info.DeviceType is 84 or 86 or 87 or 92 or 93 or 102 or 103 or 104)
            {
                caps.SupportedPerformanceModes =
                [
                    new(0, "常规线性扳机", "关闭力反馈阻尼，保留顺滑原生线性手感"),
                    new(1, "赛车恒定阻尼", "模拟油门/刹车踏板连续阻尼感"),
                    new(2, "狙击清脆段落", "模拟开火前临界阻力与击发瞬间突破感"),
                    new(3, "机枪后坐震动", "按压触发脉冲式震动反馈"),
                    new(4, "微动快速锁死", "短行程瞬间触发微动式急停（适合 FPS 急停开镜）"),
                ];
                if (LastTriggerModeByDevice.TryGetValue(deviceId, out int cachedMode))
                    caps.CurrentPerformanceMode = Math.Clamp(cachedMode, 0, 4);
            }

            if (info.Variant == GenVariant.Apex5V2)
                PopulateApex5ExtendedCapabilities(caps, ch, devs);

            caps.StatusMessage = $"已连接「{info.ModelName}」（{info.Transport}）· 支持 1~4 号板载配置实时切换" +
                                 (caps.SupportedPerformanceModes.Count > 0 ? "与力反馈扳机模式" : "");
            return caps;
        }
    }

    public DeviceTuningResult ApplySettings(string deviceId, DeviceTuningUpdate update)
    {
        if (!TryParseVidPid(deviceId, out ushort vid, out ushort pid))
            return new DeviceTuningResult(false, "无效的飞智设备 ID。");

        if (vid == FlydigiVid && pid == DockCd2Pid)
            return ApplyDockSettings(deviceId, update);

        var devs = HidSafe.EnumerateDevices(vid, pid);
        var ch = OpenVendorInterface(devs, vid, pid);
        if (ch == null)
            return new DeviceTuningResult(false, "无法打开飞智 HID 控制通道。");

        using (ch)
        {
            var info = QueryInfo(ch, vid, pid);
            if (info == null)
                return new DeviceTuningResult(false, "手柄未在线或处于休眠状态。");

            var errors = new List<string>();
            bool isApex5 = info.Variant == GenVariant.Apex5V2;
            byte repId = ResolveOutputReportId(ch, devs);

            if (update.ActiveOnboardProfile is { } targetSlot)
            {
                int clamped = Math.Clamp(targetSlot, 0, 3);
                bool ok = WriteProfileSlot(ch, info.Variant, (byte)clamped);
                if (!ok) errors.Add("切换手柄板载配置失败");
            }

            if (update.PerformanceMode is { } triggerMode && isApex5)
            {
                var (leftPkt, rightPkt) = BuildApex5TriggerPresetPair(repId, triggerMode, ch.OutputLength);
                while (ch.Read(3) != null) { }
                bool okL = ch.WriteOutput(leftPkt);
                Thread.Sleep(15);
                bool okR = ch.WriteOutput(rightPkt);
                _ = ch.Read(100);
                if (!okL || !okR)
                    errors.Add("力反馈扳机模式写入失败");
                else
                    LastTriggerModeByDevice[deviceId] = Math.Clamp(triggerMode, 0, 4);
            }

            if (isApex5)
            {
                if (update.SleepSeconds is { } sleepSeconds)
                {
                    int minutes = (int)Math.Round(Math.Clamp(sleepSeconds, 0, 3600) / 60.0, MidpointRounding.AwayFromZero);
                    if (!WriteAndAwaitAck(ch, FlydigiExtendedProtocol.BuildApex5SleepCommand(repId, minutes)))
                        errors.Add("休眠时间写入失败");
                }

                if (update.FeatureToggle is { } featureToggle)
                {
                    if (featureToggle.Key == "pad_grip_sync")
                        ApplyApex5GripSync(ch, repId, featureToggle.Enabled, errors);
                    else if (TryResolveApex5ToggleSubId(featureToggle.Key, out byte subId))
                    {
                        if (!WriteAndAwaitAck(ch, FlydigiExtendedProtocol.BuildApex5FeatureToggleCommand(repId, subId, featureToggle.Enabled)))
                            errors.Add($"{featureToggle.Key} 开关写入失败");
                    }
                    else
                        errors.Add($"八爪鱼 5 不支持该开关：{featureToggle.Key}");
                }

                if (update.FeatureChoice is { } featureChoice)
                {
                    bool ok = featureChoice.Key switch
                    {
                        "pad_stick_precision" => WriteAndAwaitAck(ch,
                            FlydigiExtendedProtocol.BuildApex5StickPrecisionCommand(repId, (byte)Math.Clamp(featureChoice.Code, 0, 255))),
                        "pad_stick_sensitivity" => WriteAndAwaitAck(ch,
                            FlydigiExtendedProtocol.BuildApex5StickSensitivityCommand(repId, (byte)Math.Clamp(featureChoice.Code, 0, 255))),
                        _ => false,
                    };
                    if (!ok) errors.Add($"八爪鱼 5 不支持该选项：{featureChoice.Key}");
                }

                if (update.Lighting is { } lighting)
                    ApplyApex5Lighting(ch, repId, lighting.Mode, lighting.Brightness, errors);
            }

            Thread.Sleep(50);
            var refreshed = QueryCapabilities(deviceId);
            return errors.Count == 0
                ? new DeviceTuningResult(true, "已写入飞智手柄配置。", refreshed)
                : new DeviceTuningResult(false, string.Join("；", errors), refreshed);
        }
    }

    // ── 能力枚举 ────────────────────────────────────────────────────────────────

    private static DeviceTuningCapabilities QueryDockCapabilities(DeviceTuningCapabilities caps)
    {
        var devs = HidSafe.EnumerateDevices(FlydigiVid, DockCd2Pid);
        using var ch = OpenDockInterface(devs);
        if (ch == null)
        {
            caps.IsOnline = false;
            caps.StatusMessage = "未找到飞智底座 0xFFA0 HID 控制接口，请重新插拔底座后再试。";
            return caps;
        }

        var (dock, header) = QueryDockState(ch);
        caps.IsOnline = true;
        caps.SupportsLighting = true;
        caps.MaxLightingBrightness = 100;
        caps.CurrentLightingMode = header?.Mode ?? 0;
        caps.CurrentLightingBrightness = header?.Brightness ?? 100;

        var modes = new List<LodOption>
        {
            new(0, "关闭"),
            new(1, "常亮"),
            new(5, "呼吸"),
            new(6, "炫彩渐变"),
            new(8, "彩虹流光"),
            new(9, "脉冲波纹"),
            new(4, "斜向流光"),
            new(7, "波浪渐变"),
        };
        if (caps.CurrentLightingMode is 2 or 3)
            modes.Insert(0, new LodOption(caps.CurrentLightingMode, caps.CurrentLightingMode == 2 ? "默认预设" : "自定义动画"));
        caps.SupportedLightingModes = modes;

        caps.FeatureToggles =
        [
            new("dock_led_sync", "灯光联动", dock?.LedSync ?? false, "底座灯效与手柄灯效保持同步"),
            new("dock_sleep_charging", "充电熄灯省电", dock?.SleepWhenCharging ?? false, "手柄充满后自动关闭底座灯效"),
            new("dock_close_sys", "随系统熄灯", dock?.CloseWithSystem ?? false, "关机或锁屏时同步关闭底座灯光"),
            new("dock_power_anim", "充电灯效展示", dock?.ShowAnimationWhenCharging ?? false, "充电过程中播放呼吸/流动动画"),
        ];

        caps.StatusMessage = dock == null
            ? "底座已连接，但未读取到心跳数据（可调节灯效，开关状态可能不准确）。"
            : $"已连接「{dock.ModelName}」· 支持底座灯效与充电行为调节";
        return caps;
    }

    private static void PopulateApex5ExtendedCapabilities(DeviceTuningCapabilities caps, HidChannel ch, IEnumerable<HidDevice> devs)
    {
        byte repId = ResolveOutputReportId(ch, devs);
        var settings = QueryApex5Settings(ch, repId);
        if (settings != null)
        {
            caps.SupportsSleepTimeout = true;
            caps.MinSleepSeconds = 0;
            caps.MaxSleepSeconds = 3600;
            caps.CurrentSleepSeconds = Math.Clamp(settings.SleepMinutes * 60, 0, 3600);
            caps.SupportedSleepSeconds = [300, 600, 900, 1800, 3600, 0];

            if (settings.SupportsAlwaysOnDisplay)
                caps.FeatureToggles.Add(new("pad_always_on", "屏幕常亮", settings.AlwaysOnDisplayEnabled, "手柄屏幕保持常亮显示"));
            if (settings.SupportsStatusBar)
                caps.FeatureToggles.Add(new("pad_status_bar", "状态栏常亮", settings.StatusBarEnabled, "状态栏图标常亮不熄灭"));
            if (settings.SupportsQuickSwitch)
                caps.FeatureToggles.Add(new("pad_quick_switch", "快捷切配置", settings.QuickSwitchEnabled, "手柄快捷键直接切换板载配置"));
            if (settings.SupportsStickDebounce)
                caps.FeatureToggles.Add(new("pad_stick_debounce", "摇杆防抖", settings.StickDebounceEnabled, "过滤摇杆中心微小抖动"));
            if (settings.SupportsAutoCal)
                caps.FeatureToggles.Add(new("pad_auto_cal", "摇杆自动校准", settings.AutoCalEnabled, "开机自动校准摇杆中心点"));
            if (settings.SupportsStickRebound)
                caps.FeatureToggles.Add(new("pad_stick_rebound", "摇杆回弹抑制", settings.StickReboundEnabled, "抑制摇杆松手后的回弹过冲"));

            var precisionOptions = new List<LodOption>
            {
                new(1, "8-bit"),
                new(2, "10-bit"),
                new(3, "12-bit"),
                new(6, "14-bit"),
                new(7, "16-bit"),
            };
            if (precisionOptions.All(o => o.Code != settings.StickPrecision))
                precisionOptions.Add(new LodOption(settings.StickPrecision, $"{settings.StickPrecision}-bit"));
            caps.ChoiceGroups.Add(new(
                "pad_stick_precision", "摇杆采样精度", settings.StickPrecision, precisionOptions,
                "采样位数越高摇杆量化越细腻，但会略微增加功耗"));

            caps.ChoiceGroups.Add(new(
                "pad_stick_sensitivity", "摇杆中心灵敏度", settings.StickSensitivity,
                [
                    new(14, "极快"),
                    new(15, "快"),
                    new(16, "偏快"),
                    new(17, "中"),
                    new(18, "偏慢"),
                    new(19, "慢"),
                    new(20, "极慢"),
                ],
                "调整摇杆中心死区附近的响应速度"));
        }

        var blob = ReadApex5Blob(ch, repId);
        caps.SupportsLighting = true;
        var lightingModes = new List<LodOption>
        {
            new(0, "关闭"),
            new(4, "单色常亮"),
            new(3, "呼吸"),
            new(1, "流光"),
            new(2, "旋转"),
            new(6, "彩虹"),
            new(7, "波浪"),
            new(8, "闪烁"),
        };
        int currentMode = blob?[8] ?? 0;
        if (lightingModes.All(o => o.Code != currentMode))
            lightingModes.Add(new LodOption(currentMode, $"当前模式 {currentMode}"));
        caps.SupportedLightingModes = lightingModes;
        caps.CurrentLightingMode = currentMode;
        caps.CurrentLightingBrightness = blob?[6] ?? 100;

        caps.FeatureToggles.Add(new(
            "pad_grip_sync", "震动灯光联动", blob != null && blob[9] == 1,
            "手柄震动反馈时同步触发灯光效果"));
    }

    // ── 底座写入 ────────────────────────────────────────────────────────────────

    private static DeviceTuningResult ApplyDockSettings(string deviceId, DeviceTuningUpdate update)
    {
        var devs = HidSafe.EnumerateDevices(FlydigiVid, DockCd2Pid);
        using var ch = OpenDockInterface(devs);
        if (ch == null)
            return new DeviceTuningResult(false, "无法打开飞智底座 HID 控制通道。");

        var errors = new List<string>();

        if (update.FeatureToggle is { } toggle)
        {
            byte cmdId = toggle.Key switch
            {
                "dock_sleep_charging" => 17,
                "dock_led_sync" => 18,
                "dock_close_sys" => 19,
                "dock_power_anim" => 25,
                _ => 0,
            };
            if (cmdId == 0)
                errors.Add($"底座不支持该开关：{toggle.Key}");
            else if (!WriteAndAwaitAck(ch, FlydigiExtendedProtocol.BuildDockSwitchCommand(cmdId, toggle.Enabled)))
                errors.Add($"{toggle.Key} 开关写入失败");
        }

        if (update.Lighting is { } lighting)
        {
            int mode = Math.Max(0, lighting.Mode);
            int brightness = Math.Clamp(lighting.Brightness, 0, 100);
            if (brightness <= 0)
            {
                mode = 0;
                brightness = 1;
            }

            if (mode is 2 or 3)
                return new DeviceTuningResult(
                    false,
                    "当前灯效为预设/自定义动画，请在常亮、呼吸、渐变、彩虹、脉冲或流光中重新选择后再调节亮度。",
                    QueryDockCapabilities(new DeviceTuningCapabilities { DeviceId = deviceId }));

            var (_, header) = QueryDockState(ch);
            var blob = FlydigiExtendedProtocol.SerializeDockLedBlob((byte)mode, brightness, header?.Colours);
            bool ok = true;
            foreach (var packet in FlydigiExtendedProtocol.BuildDockLedWritePackets(blob))
            {
                if (WriteAndAwaitAck(ch, packet, 800)) continue;
                ok = false;
                break;
            }
            if (!ok) errors.Add("底座灯效写入失败");
        }

        Thread.Sleep(50);
        var refreshed = QueryDockCapabilities(new DeviceTuningCapabilities { DeviceId = deviceId });
        return errors.Count == 0
            ? new DeviceTuningResult(true, "已写入飞智底座配置。", refreshed)
            : new DeviceTuningResult(false, string.Join("；", errors), refreshed);
    }

    private static string BuildDockNote(FlydigiExtendedProtocol.DockInfoParsed dock, FlydigiExtendedProtocol.DockLedHeader? header)
    {
        string fw = dock.FirmwareVersion == null ? "未知" : dock.FirmwareVersion;
        string mode = DockModeName(header?.Mode ?? 0);
        int brightness = header?.Brightness ?? 0;
        string switches = $"联动{(dock.LedSync ? "开" : "关")}/熄灯{(dock.SleepWhenCharging ? "开" : "关")}" +
                          $"/随系统{(dock.CloseWithSystem ? "开" : "关")}/充电动画{(dock.ShowAnimationWhenCharging ? "开" : "关")}";
        return $"固件 v{fw} · {mode} {brightness}% · {switches}";
    }

    private static string DockModeName(int mode) => mode switch
    {
        1 => "常亮",
        2 => "默认预设",
        3 => "自定义动画",
        4 => "斜向流光",
        5 => "呼吸",
        6 => "炫彩渐变",
        7 => "波浪渐变",
        8 => "彩虹流光",
        9 => "脉冲波纹",
        _ => "关闭",
    };

    // ── 八爪鱼 5 扩展写入 ───────────────────────────────────────────────────────

    private static bool TryResolveApex5ToggleSubId(string key, out byte subId)
    {
        subId = key switch
        {
            "pad_always_on" => 9,
            "pad_status_bar" => 8,
            "pad_quick_switch" => 1,
            "pad_stick_debounce" => 5,
            "pad_auto_cal" => 6,
            "pad_stick_rebound" => 7,
            _ => 0,
        };
        return subId != 0;
    }

    private static void ApplyApex5GripSync(HidChannel ch, byte repId, bool enabled, List<string> errors)
    {
        var blob = ReadApex5Blob(ch, repId);
        if (blob == null)
        {
            errors.Add("读取震动灯光联动状态失败");
            return;
        }

        var oldBlob = (byte[])blob.Clone();
        blob[2] = 0; // ClickFeedback 保持 0 防止锁帧
        blob[9] = (byte)(enabled ? 1 : 0);

        var status = QueryApex5Versions(ch, repId);
        int slot = status?.ActiveSlot ?? 0;
        ushort tag = status?.SlotVersions[slot] ?? 0;

        if (!WriteApex5Blob(ch, repId, 0, oldBlob, blob))
        {
            errors.Add("震动灯光联动写入失败");
            return;
        }
        if (!WriteAndAwaitAck(ch, FlydigiExtendedProtocol.BuildApex5SaveConfigCommand(repId, tag), 3000))
            errors.Add("保存震动灯光联动失败");
    }

    private static void ApplyApex5Lighting(HidChannel ch, byte repId, int mode, int brightness, List<string> errors)
    {
        var blob = ReadApex5Blob(ch, repId);
        if (blob == null)
        {
            errors.Add("读取手柄灯效数据失败");
            return;
        }

        var oldBlob = (byte[])blob.Clone();
        var status = QueryApex5Versions(ch, repId);
        int slot = status?.ActiveSlot ?? 0;
        ushort tag = status?.SlotVersions[slot] ?? 0;

        FlydigiExtendedProtocol.ApplyApex5LedEffect(blob, (byte)Math.Max(0, mode), brightness);
        if (!WriteApex5Blob(ch, repId, 0, oldBlob, blob))
        {
            errors.Add("手柄灯效写入失败");
            return;
        }

        if (!WriteAndAwaitAck(ch, FlydigiExtendedProtocol.BuildApex5SaveConfigCommand(repId, tag), 3000))
            errors.Add("保存手柄灯效失败");
    }

    // ── 底座 / 八爪鱼 5 查询 ────────────────────────────────────────────────────

    private static (FlydigiExtendedProtocol.DockInfoParsed? Info, FlydigiExtendedProtocol.DockLedHeader? Header) QueryDockState(HidChannel ch)
    {
        for (int i = 0; i < 4; i++)
            if (ch.Read(5) == null) break;

        FlydigiExtendedProtocol.DockInfoParsed? info = null;
        if (ch.WriteOutput(FlydigiExtendedProtocol.BuildDockCommand(1, [])))
        {
            var deadline = Environment.TickCount64 + 400;
            while (Environment.TickCount64 < deadline)
            {
                var reply = ch.Read(70);
                if (reply == null) continue;
                if (FlydigiExtendedProtocol.ParseDockHeartbeat(reply) is { } dock)
                {
                    info = dock;
                    break;
                }
            }
        }

        FlydigiExtendedProtocol.DockLedHeader? header = null;
        if (ch.WriteOutput(FlydigiExtendedProtocol.BuildDockCommand(20, [])))
        {
            var deadline = Environment.TickCount64 + 400;
            while (Environment.TickCount64 < deadline)
            {
                var reply = ch.Read(70);
                if (reply == null) continue;
                if (FlydigiExtendedProtocol.ParseDockLedHeader(reply) is { } led)
                {
                    header = led;
                    break;
                }
            }
        }

        return (info, header);
    }

    private static (FlydigiExtendedProtocol.DockInfoParsed? Info, FlydigiExtendedProtocol.DockLedHeader? Header) ProbeDock(IEnumerable<HidDevice> group)
    {
        using var ch = OpenDockInterface(group);
        return ch == null
            ? (null, null)
            : QueryDockState(ch);
    }

    private static FlydigiExtendedProtocol.Apex5HardwareSettings? QueryApex5Settings(HidChannel ch, byte repId)
    {
        for (int i = 0; i < 4; i++)
            if (ch.Read(5) == null) break;

        var command = BuildApex5Command(repId, 3, []);
        if (ch.OutputLength > command.Length) Array.Resize(ref command, ch.OutputLength);
        if (!ch.WriteOutput(command)) return null;

        var deadline = Environment.TickCount64 + 400;
        while (Environment.TickCount64 < deadline)
        {
            var reply = ch.Read(70);
            if (reply == null) continue;
            if (FlydigiExtendedProtocol.ParseApex5HardwareSettings(reply) is { } settings)
                return settings;
        }
        return null;
    }

    private static byte[]? ReadApex5Blob(HidChannel ch, byte repId)
    {
        for (int i = 0; i < 4; i++)
            if (ch.Read(5) == null) break;

        var command = BuildApex5Command(repId, 167, [0, (byte)FlydigiExtendedProtocol.Apex5BlobPacketBytes]);
        if (ch.OutputLength > command.Length) Array.Resize(ref command, ch.OutputLength);
        if (!ch.WriteOutput(command)) return null;

        var blob = new byte[FlydigiExtendedProtocol.Apex5BlobLength];
        var received = new bool[FlydigiExtendedProtocol.Apex5BlobLength / FlydigiExtendedProtocol.Apex5BlobPacketBytes];
        int count = 0;
        var deadline = Environment.TickCount64 + 1200;

        while (Environment.TickCount64 < deadline && count < received.Length)
        {
            var reply = ch.Read(80);
            if (reply == null) continue;
            if (!FlydigiExtendedProtocol.TryParseBlobPacket(reply, 167, out int total, out int index, out _, out var payload))
                continue;
            if (total <= 0 || index < 0 || index >= received.Length || received[index])
                continue;

            int offset = index * FlydigiExtendedProtocol.Apex5BlobPacketBytes;
            int length = Math.Min(payload.Length, blob.Length - offset);
            if (length <= 0) continue;
            payload.AsSpan(0, length).CopyTo(blob.AsSpan(offset));
            received[index] = true;
            count++;
        }

        return count == received.Length ? blob : null;
    }

    private static (int ActiveSlot, ushort[] SlotVersions)? QueryApex5Versions(HidChannel ch, byte repId)
    {
        for (int i = 0; i < 4; i++)
            if (ch.Read(5) == null) break;

        var command = BuildApex5Command(repId, 161, []);
        if (ch.OutputLength > command.Length) Array.Resize(ref command, ch.OutputLength);
        if (!ch.WriteOutput(command)) return null;

        var deadline = Environment.TickCount64 + 400;
        while (Environment.TickCount64 < deadline)
        {
            var reply = ch.Read(70);
            if (reply == null) continue;
            if (FlydigiExtendedProtocol.ParseProfileStatusWithVersions(reply) is { } status)
                return status;
        }
        return null;
    }

    private static bool WriteApex5Blob(HidChannel ch, byte repId, byte configId, byte[]? oldBlob, byte[] newBlob)
    {
        foreach (var packet in FlydigiExtendedProtocol.BuildApex5LedWriteRuns(repId, configId, oldBlob, newBlob))
        {
            if (!WriteAndAwaitAck(ch, packet, 500))
                return false;
        }
        return true;
    }

    private static bool WriteAndAwaitAck(HidChannel ch, byte[] packet, int timeoutMs = 400)
    {
        for (int i = 0; i < 3; i++)
            if (ch.Read(4) == null) break;

        if (ch.OutputLength > packet.Length) Array.Resize(ref packet, ch.OutputLength);
        if (!ch.WriteOutput(packet)) return false;
        byte cmd = packet[3];

        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            var reply = ch.Read(60);
            if (reply == null) continue;
            var frame = FlydigiExtendedProtocol.SliceFrame(reply);
            if (frame.Length >= 3 && frame[2] == cmd)
                return true;
        }
        return false;
    }

    private static HidChannel? OpenDockInterface(IEnumerable<HidDevice> devs)
    {
        var sorted = devs
            .Where(d => HidSafe.MaxOutputLen(d) >= 32)
            .OrderByDescending(d => HidSafe.PrimaryUsage(d).UsagePage == 0xFFA0 ? 2 : 0)
            .ThenByDescending(d => HidSafe.MaxOutputLen(d))
            .ToList();

        foreach (var d in sorted)
        {
            var ch = HidChannel.TryOpen(d);
            if (ch != null) return ch;
        }
        return null;
    }

    private static HidChannel? OpenVendorInterface(IEnumerable<HidDevice> devs, ushort vid, ushort pid)
    {
        var sorted = devs
            .Where(d => HidSafe.MaxOutputLen(d) >= 12)
            .OrderByDescending(d => HidSafe.PrimaryUsage(d).UsagePage == 0xFFA0 ? 2 : 0)
            .ThenByDescending(d => HidSafe.MaxOutputLen(d) is 32 or 33 or 63 or 64 ? 1 : 0)
            .ToList();

        foreach (var d in sorted)
        {
            var ch = HidChannel.TryOpen(d);
            if (ch != null) return ch;
        }
        return null;
    }

    private static (FlydigiInfoParsed? Info, string? Firmware) ProbeGroupInfo(IEnumerable<HidDevice> group, ushort vid, ushort pid)
    {
        using var ch = OpenVendorInterface(group, vid, pid);
        if (ch == null) return (null, null);

        var info = QueryInfo(ch, vid, pid, out string? firmware);
        return info == null ? (null, null) : (info, firmware);
    }

    private static FlydigiInfoParsed? QueryInfo(HidChannel ch, ushort vid, ushort pid)
        => QueryInfo(ch, vid, pid, out _);

    private static FlydigiInfoParsed? QueryInfo(HidChannel ch, ushort vid, ushort pid, out string? firmware)
    {
        firmware = null;
        for (int i = 0; i < 6; i++)
            if (ch.Read(5) == null) break;

        if (vid == LegacyDInputVid && pid == LegacyDInputPid)
        {
            var req = new byte[Math.Max(ch.OutputLength, 12)];
            req[0] = 0x05;
            req[1] = 0xEC;
            if (!ch.WriteOutput(req)) return null;
            var deadline = Environment.TickCount64 + 350;
            while (Environment.TickCount64 < deadline)
            {
                var r = ch.Read(70);
                if (r is { Length: >= 16 } && r[15] == 236)
                    return ParseClassicInfoReply(r);
            }
            return null;
        }

        // Try 33B Apex6 V3 / 32B Apex5 V2
        if (pid == Apex6Pid || ch.OutputLength >= 33)
        {
            byte[] req6 = BuildApex6Command(0x01, []);
            if (ch.WriteOutput(req6))
            {
                var d = Environment.TickCount64 + 350;
                while (Environment.TickCount64 < d)
                {
                    var r = ch.Read(70);
                    if (r != null && ParseApex6InfoReply(r) is { } a6)
                    {
                        firmware = FlydigiExtendedProtocol.ParseApex5FirmwareVersion(r);
                        return a6;
                    }
                }
            }
        }

        foreach (byte outRepId in ch.OutputLength >= 33 ? new byte[] { 0x00, 0x03 } : new byte[] { 0x03, 0x00 })
        {
            byte[] req5 = BuildApex5Command(outRepId, 0x01, []);
            if (ch.OutputLength > req5.Length) Array.Resize(ref req5, ch.OutputLength);
            if (!ch.WriteOutput(req5)) continue;
            var d = Environment.TickCount64 + 320;
            while (Environment.TickCount64 < d)
            {
                var r = ch.Read(70);
                if (r == null) continue;
                if (ParseApex6InfoReply(r) is { } a6)
                {
                    firmware = FlydigiExtendedProtocol.ParseApex5FirmwareVersion(r);
                    return a6;
                }
                if (ParseApex5InfoReply(r) is { } a5)
                {
                    firmware = FlydigiExtendedProtocol.ParseApex5FirmwareVersion(r);
                    return a5;
                }
            }
        }
        return null;
    }

    private static int? QueryProfileSlot(HidChannel ch, GenVariant variant)
    {
        for (int i = 0; i < 4; i++)
            if (ch.Read(5) == null) break;

        byte[] req = variant == GenVariant.Apex6V3
            ? BuildApex6Command(0xA1, [])
            : BuildApex5Command((byte)(ch.OutputLength >= 33 ? 0x00 : 0x03), 0xA1, []);
        if (ch.OutputLength > req.Length) Array.Resize(ref req, ch.OutputLength);
        if (!ch.WriteOutput(req)) return null;

        var d = Environment.TickCount64 + 320;
        while (Environment.TickCount64 < d)
        {
            var r = ch.Read(70);
            if (r == null) continue;
            var slot = ParseProfileStatusReply(r);
            if (slot != null) return slot;
        }
        return null;
    }

    private static bool WriteProfileSlot(HidChannel ch, GenVariant variant, byte slot)
    {
        byte[] req = variant switch
        {
            GenVariant.Apex6V3 => BuildApex6Command(0xA2, [slot]),
            GenVariant.Apex5V2 => BuildApex5Command((byte)(ch.OutputLength >= 33 ? 0x00 : 0x03), 0xA2, [slot]),
            _ => BuildClassicProfileSwitch(slot),
        };
        if (ch.OutputLength > req.Length) Array.Resize(ref req, ch.OutputLength);
        return ch.WriteOutput(req);
    }

    private static byte[] BuildClassicProfileSwitch(byte slot)
    {
        var req = new byte[12];
        req[0] = 0x05; req[1] = 0x50; req[2] = 0x05; req[3] = slot;
        return req;
    }

    private static byte ResolveOutputReportId(HidChannel ch, IEnumerable<HidDevice> devs)
    {
        foreach (var d in devs.Where(x => HidSafe.PrimaryUsage(x).UsagePage == 0xFFA0))
        {
            var ids = HidReportInspector.GetReportIds(d);
            if (ids.OutputIds.Contains((byte)0x03)) return 0x03;
            if (ids.OutputIds.Contains((byte)0x06)) return 0x06;
            if (ids.OutputIds.Contains((byte)0x00)) return 0x00;
        }
        return (byte)(ch.OutputLength >= 33 ? 0x00 : 0x03);
    }

    internal static (byte[] LeftPacket, byte[] RightPacket) BuildApex5TriggerPresetPair(byte repId, int preset, int outputLen = 32)
    {
        return (BuildApex5SingleTriggerPacket(repId, 1, preset, outputLen),
                BuildApex5SingleTriggerPacket(repId, 2, preset, outputLen));
    }

    private static byte[] BuildApex5SingleTriggerPacket(byte repId, byte side, int preset, int outputLen)
    {
        // OpenFlydigi PROTOCOL.md §3a:
        // side=3 (Both) 被 Apex 5 固件静默忽略，必须为 Left(1) 和 Right(2) 分别下发！
        // [0]=repId, [1]=0x5A, [2]=0xA5, [3]=81, [4]=10(len), [5]=1(applyFlag), [6]=side, [7]=mode, [8..]=params
        // 注意 Space Station UI 中 Sniper(狙击)=mode 3, Recoil(机枪)=mode 2
        byte[] args = preset switch
        {
            1 => [1, side, 1, 50, 80, 0],            // Race 赛车线性阻尼
            2 => [1, side, 3, 50, 30, 120, 0, 1],    // Sniper 狙击段落突破 (MODE_RECOIL=3)
            3 => [1, side, 2, 45, 25, 140, 22, 1],   // Recoil 机枪后坐震动 (MODE_SNIPER=2)
            4 => [1, side, 4, 55, 255, 1],           // Lock 微动快速锁死 (MODE_LOCK=4)
            _ => [1, side, 0],                       // Normal 常规线性
        };
        var req = new byte[Math.Max(32, outputLen)];
        req[0] = repId;
        req[1] = 0x5A;
        req[2] = 0xA5;
        req[3] = 81;
        req[4] = 10;
        Array.Copy(args, 0, req, 5, args.Length);
        return req;
    }

    // ── Pure Protocol Helpers (Unit-Testable) ────────────────────────────────────
    internal static byte[] BuildApex6Command(byte cmd, ReadOnlySpan<byte> payload)
    {
        var req = new byte[33];
        req[0] = 0x00;
        req[1] = 0x5A;
        req[2] = 0xA5;
        req[3] = cmd;
        int pLen = Math.Min(payload.Length, 27);
        req[4] = (byte)(pLen + 2);
        if (pLen > 0) payload[..pLen].CopyTo(req.AsSpan(5));
        byte sum = 0;
        for (int i = 3; i < 32; i++) sum += req[i];
        req[32] = sum;
        return req;
    }

    internal static byte[] BuildApex5Command(byte reportId, byte cmd, ReadOnlySpan<byte> payload)
    {
        var req = new byte[32];
        req[0] = reportId;
        req[1] = 0x5A;
        req[2] = 0xA5;
        req[3] = cmd;
        int pLen = Math.Min(payload.Length, 25);
        byte total = (byte)(pLen + 2);
        req[4] = total;
        if (pLen > 0) payload[..pLen].CopyTo(req.AsSpan(5));
        byte sum = 0;
        for (int i = 3; i < 3 + total; i++) sum += req[i];
        req[3 + total] = sum;
        return req;
    }

    internal static FlydigiInfoParsed? ParseApex6InfoReply(ReadOnlySpan<byte> report)
    {
        var frame = Slice5AA5Frame(report);
        if (frame.Length < 32 || frame[2] != 0x01) return null;
        byte expected = 0;
        for (int i = 2; i < 31; i++) expected += frame[i];
        if (frame[31] != expected) return null;

        byte devType = frame[5];
        if (devType is not (0x95 or 0x96 or 0x98)) return null;

        byte conn = frame[6];
        byte rawBat = frame[11];
        byte lvl = (byte)(rawBat & 0x0F);
        byte chg = (byte)((rawBat >> 4) & 0x0F);

        int? pct = chg == 2 ? 100
            : (lvl is > 0 and <= 10 ? Math.Max(10, lvl * 10) : (chg == 1 ? 50 : null));
        BatteryState st = chg switch
        {
            1 => BatteryState.Charging,
            2 => BatteryState.FullyCharged,
            _ => BatteryState.Normal,
        };
        return new FlydigiInfoParsed(
            GenVariant.Apex6V3, devType, ResolveDeviceTypeName(devType),
            pct, st, conn == 0 ? "USB" : "2.4G");
    }

    internal static FlydigiInfoParsed? ParseApex5InfoReply(ReadOnlySpan<byte> report)
    {
        var frame = Slice5AA5Frame(report);
        if (frame.Length < 13 || frame[2] != 0x01) return null;

        byte devType = frame[5];
        byte conn = frame[6];
        byte rawBat = frame[11];
        byte chg = (byte)((rawBat >> 4) & 0x0F);
        byte bars = (byte)(rawBat & 0x0F);

        int? pct = chg == 2 ? 100
            : (bars is >= 1 and <= 5 ? bars * 20 : (bars == 6 ? 100 : (chg == 1 ? 80 : null)));
        BatteryState st = chg switch
        {
            1 => BatteryState.Charging,
            2 => BatteryState.FullyCharged,
            _ => BatteryState.Normal,
        };
        return new FlydigiInfoParsed(
            GenVariant.Apex5V2, devType, ResolveDeviceTypeName(devType),
            pct, st, conn == 0 ? "USB" : "2.4G");
    }

    internal static FlydigiInfoParsed? ParseClassicInfoReply(ReadOnlySpan<byte> report)
    {
        if (report.Length < 16 || report[15] != 236) return null;
        byte devType = report[3];
        int? pct = report[11] <= 100 ? report[11] : null;
        bool wired = report[13] == 1;
        return new FlydigiInfoParsed(
            GenVariant.ClassicDInput, devType, ResolveDeviceTypeName(devType),
            pct, BatteryState.Normal, wired ? "USB" : "2.4G");
    }

    internal static int? ParseProfileStatusReply(ReadOnlySpan<byte> report)
    {
        var frame = Slice5AA5Frame(report);
        if (frame.Length < 7 || frame[2] is not (0xA1 or 0xA2)) return null;
        byte raw = frame[5];
        return raw < 8 ? raw % 4 : null;
    }

    private static ReadOnlySpan<byte> Slice5AA5Frame(ReadOnlySpan<byte> report)
    {
        if (report.Length >= 15 && report[0] is 0x00 or 0x04 && report[1] == 0x5A && report[2] == 0xA5)
            return report[1..];
        if (report.Length >= 14 && report[0] == 0x5A && report[1] == 0xA5)
            return report;
        return [];
    }

    internal static string ResolveDeviceTypeName(byte deviceType) => deviceType switch
    {
        0x95 => "飞智八爪鱼 6",
        0x96 => "飞智八爪鱼 6 Pro",
        0x98 => "飞智八爪鱼 6 Pro 影之刃零版",
        128 or 129 or 133 or 134 or 135 or 136 => deviceType == 129 ? "飞智八爪鱼 5 EVA 联名版" : "飞智八爪鱼 5",
        130 or 144 or 145 => "飞智黑武士 5 Pro",
        84 or 86 or 87 or 92 or 93 or 102 or 103 or 104 => deviceType == 86 ? "飞智八爪鱼 4 EVA" : "飞智八爪鱼 4",
        85 or 91 or 105 or 132 or 146 or 147 or 148 => "飞智黑武士 4 Pro",
        80 or 81 => "飞智黑武士 3 Pro",
        24 or 26 or 29 => "飞智八爪鱼 3",
        _ => $"飞智手柄 (ID {deviceType})",
    };

    private static string GuessModelByPid(ushort vid, ushort pid)
    {
        if (vid == LegacyDInputVid) return "飞智八爪鱼 4 / 黑武士 4 (DInput)";
        return pid switch
        {
            Apex6Pid => "飞智八爪鱼 6 Pro",
            Apex5Pid => "飞智八爪鱼 5",
            Vader5Pid => "飞智黑武士 5 Pro",
            DockCd2Pid => "飞智充电底座 CD2",
            _ => $"飞智手柄 {vid:X4}:{pid:X4}",
        };
    }

    private static bool TryParseVidPid(string deviceId, out ushort vid, out ushort pid)
        => ProviderIdHelper.TryParseVidPid(deviceId, out vid, out pid);
}
