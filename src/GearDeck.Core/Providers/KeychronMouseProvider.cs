using System.Diagnostics;
using HidSharp;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>
/// Keychron 8K 鼠标 / TurboLink 8K 底座提供器（VID 0x3434，usage page 0xFFC1）。
/// - 有线 0xD09D 与底座 0xD05A 共用 64B 0xB3/0xB5 私有协议；
/// - 底座先读 0xB5 cmd=3 配对表，只有鼠标在线（state=1）时才展示真实电量；
/// - 支持 V6 XY DPI、分离式回报率、LOD / 传感器开关、角度、消抖、休眠、板载配置、
///   MagOptic 光磁微动 / RT 读改写，以及底座灯效与充电指示灯；
/// - 任何读不到的电量都返回 null，绝不生成估算值。
/// </summary>
public sealed class KeychronMouseProvider : ITunablePeripheralProvider
{
    public const string ProviderName = "Keychron";
    public string Name => ProviderName;

    private const int DefaultTimeoutMs = 600;
    private const int WriteTimeoutMs = 750;
    private const string IdPrefix = "keychron-mouse:";

    public bool CanHandleDevice(string deviceId)
        => deviceId.StartsWith(IdPrefix, StringComparison.OrdinalIgnoreCase);

    // ── 设备发现 ────────────────────────────────────────────────────────────

    public IReadOnlyList<PeripheralDevice> Enumerate()
    {
        var results = new List<PeripheralDevice>();

        if (OperatingSystem.IsMacOS())
        {
            foreach (var g in MacIOKitHid.Enumerate()
                         .Where(IsMacKeychron)
                         .GroupBy(d => (d.VendorId, d.ProductId)))
            {
                try
                {
                    var (vid, pid) = g.Key;
                    var interfaces = g.ToList();
                    string? rawName = interfaces
                        .Select(x => x.Product)
                        .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                    results.Add(BuildDevice(vid, pid, rawName, ProbeMac(interfaces, pid)));
                }
                catch (Exception ex)
                {
                    Diag.Log($"Keychron(mac) {g.Key.VendorId:X4}:{g.Key.ProductId:X4}: {ex.Message}");
                }
            }
            return results;
        }

        foreach (var g in HidSafe.EnumerateDevices()
                     .Where(IsHidKeychron)
                     .GroupBy(d => ((ushort)d.VendorID, (ushort)d.ProductID)))
        {
            try
            {
                var (vid, pid) = g.Key;
                string? rawName = g.Select(HidSafe.ProductName)
                    .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                results.Add(BuildDevice(vid, pid, rawName, ProbeHid(g, pid)));
            }
            catch (Exception ex)
            {
                Diag.Log($"Keychron {g.Key.Item1:X4}:{g.Key.Item2:X4}: {ex.Message}");
            }
        }
        return results;
    }

    private static Probe ProbeHid(IEnumerable<HidDevice> group, ushort pid)
    {
        using var session = Session.Open(group);
        if (session == null) return new Probe(null, null, []);

        var info = Keychron8kProtocol.ParseInfo(
            session.Exchange(Keychron8kProtocol.BuildInfoQuery()));
        var baseState = Keychron8kProtocol.ParseBase(
            session.Exchange(Keychron8kProtocol.BuildBaseQuery()));

        var paired = pid == Keychron8kProtocol.PidTurboLinkDock
            ? Keychron8kProtocol.ParsePairedList(
                session.Exchange(Keychron8kProtocol.BuildPairedListQuery()))
            : Array.Empty<Keychron8kProtocol.KeychronPairedDevice>();
        return new Probe(baseState, info, paired);
    }

    private static Probe ProbeMac(IEnumerable<MacHidInterfaceInfo> group, ushort pid)
    {
        using var session = Session.OpenMac(group);
        if (session == null) return new Probe(null, null, []);

        var info = Keychron8kProtocol.ParseInfo(
            session.Exchange(Keychron8kProtocol.BuildInfoQuery()));
        var baseState = Keychron8kProtocol.ParseBase(
            session.Exchange(Keychron8kProtocol.BuildBaseQuery()));

        var paired = pid == Keychron8kProtocol.PidTurboLinkDock
            ? Keychron8kProtocol.ParsePairedList(
                session.Exchange(Keychron8kProtocol.BuildPairedListQuery()))
            : Array.Empty<Keychron8kProtocol.KeychronPairedDevice>();
        return new Probe(baseState, info, paired);
    }

    private static PeripheralDevice BuildDevice(ushort vid, ushort pid, string? rawName, Probe probe)
    {
        bool dock = pid == Keychron8kProtocol.PidTurboLinkDock;
        bool mouseOnline = dock ? probe.Paired.Any(p => p.Online) : true;
        bool sleeping = dock && !mouseOnline;

        int? battery = !sleeping && probe.Base is { } b
            ? Keychron8kProtocol.NormalizeBattery(b.BatteryRaw)
            : null;
        bool charging = !sleeping && (probe.Base?.Charging ?? false);

        string? note = null;
        if (dock)
        {
            note = probe.Paired.Count == 0
                ? "Keychron TurboLink 底座已连接（尚未读取到配对鼠标）"
                : sleeping
                    ? "Keychron TurboLink 底座已连接（鼠标休眠中，晃动唤醒后重读电量）"
                    : battery == null ? "鼠标在线，但未读到真实电量，不显示估算值" : null;
        }
        else if (battery == null)
        {
            note = "未读到真实电量，不显示估算值";
        }

        ushort? pairedPid = probe.Paired.FirstOrDefault()?.Pid;

        return new PeripheralDevice
        {
            Id = $"{IdPrefix}{vid:X4}-{pid:X4}",
            VendorId = vid,
            ProductId = pid,
            Name = Keychron8kProtocol.ResolveModelName(pid, rawName, pairedPid),
            Kind = DeviceKind.Mouse,
            Provider = ProviderName,
            Connected = true,
            IsSleeping = sleeping,
            Transport = dock ? "2.4G" : "USB",
            BatteryPercent = battery,
            State = Keychron8kProtocol.ToBatteryState(battery, charging),
            Note = note,
            LastUpdated = DateTimeOffset.Now,
        };
    }

    // ── 能力读取 ────────────────────────────────────────────────────────────

    public DeviceTuningCapabilities QueryCapabilities(string deviceId)
    {
        var caps = new DeviceTuningCapabilities { DeviceId = deviceId };
        if (!TryParseVidPid(deviceId, out ushort vid, out ushort pid))
        {
            caps.StatusMessage = "无效的 Keychron 设备 ID。";
            return caps;
        }

        bool dock = pid == Keychron8kProtocol.PidTurboLinkDock;
        using var session = OpenSession(vid, pid, out string? rawName);
        if (session == null)
        {
            caps.StatusMessage = "未找到 Keychron 控制接口，请确认数据线或 8K 底座已插牢。";
            return caps;
        }

        var info = Keychron8kProtocol.ParseInfo(
            session.Exchange(Keychron8kProtocol.BuildInfoQuery()));
        var baseState = Keychron8kProtocol.ParseBase(
            session.Exchange(Keychron8kProtocol.BuildBaseQuery()));
        var paired = dock
            ? Keychron8kProtocol.ParsePairedList(
                session.Exchange(Keychron8kProtocol.BuildPairedListQuery()))
            : Array.Empty<Keychron8kProtocol.KeychronPairedDevice>();

        if (baseState == null && !dock)
        {
            caps.StatusMessage = "Keychron 鼠标未响应状态读取，请重新插拔后重试。";
            return caps;
        }
        if (baseState == null && paired.Count == 0)
        {
            caps.StatusMessage = "底座未读取到配对鼠标，请将鼠标开机并靠近底座后重试。";
            return caps;
        }

        bool mouseOnline = baseState != null || paired.Any(p => p.Online);
        caps.IsOnline = mouseOnline;
        ushort? pairedPid = paired.FirstOrDefault()?.Pid;

        if (baseState != null)
            FillMouseCapabilities(caps, session, baseState);

        FillDockCapabilities(caps, session, vid, dock);

        caps.StatusMessage = baseState != null
            ? $"已读取 {Keychron8kProtocol.ResolveModelName(pid, rawName, pairedPid)} 硬件配置"
              + (info == null ? "。" : $"（协议版本 {info.Version & 0xFF}.{info.Version >> 8}）。")
            : "底座已连接，鼠标当前休眠；已读取底座灯效，唤醒鼠标后可读取 DPI / 微动参数。";
        return caps;
    }

    private static void FillMouseCapabilities(
        DeviceTuningCapabilities caps,
        Session session,
        Keychron8kProtocol.KeychronBase baseState)
    {
        caps.SupportsHostModeSwitch = false;
        int profileCount = Math.Clamp(baseState.ProfileCount, 1, 5); // 配置槽 0..4
        caps.OnboardProfileCount = profileCount;
        caps.OnboardProfileNames = Enumerable.Range(1, profileCount).Select(i => $"配置 {i}").ToList();
        caps.ActiveOnboardProfile = Math.Clamp(baseState.Profile, 0, profileCount - 1);

        // ── DPI ─────────────────────────────────────────────────────────────
        var dpi = Keychron8kProtocol.ParseDpi(
            session.Exchange(Keychron8kProtocol.BuildDpiQuery()));
        int maxDpi = baseState.MaxDpi > 0 ? baseState.MaxDpi : 32000;
        caps.SupportsDpi = true;
        caps.SupportsIndependentXY = true;
        caps.SupportsDpiStagesWrite = dpi != null;
        caps.MinDpi = 50;
        caps.MaxDpi = Math.Max(50, maxDpi);
        caps.DpiStep = baseState.DpiStep > 0 ? baseState.DpiStep : 50;

        if (dpi != null)
            caps.DpiStages = dpi.Stages
                .Select(s => (ClampDpi(s.X, maxDpi), ClampDpi(s.Y, maxDpi)))
                .ToList();

        int stageCount = caps.DpiStages.Count;
        int active = stageCount > 0 ? Math.Clamp(baseState.DpiStage, 0, stageCount - 1) : 0;
        caps.ActiveDpiStage = active;
        if (stageCount > 0)
        {
            caps.CurrentDpiX = caps.DpiStages[active].X;
            caps.CurrentDpiY = caps.DpiStages[active].Y;
        }

        // ── 分离式回报率 ─────────────────────────────────────────────────────
        var polling = Keychron8kProtocol.ParsePolling(
            session.Exchange(Keychron8kProtocol.BuildPollingQuery()));
        if (polling != null)
        {
            bool dock = IsDockId(caps.DeviceId);
            var rates = Keychron8kProtocol.DecodePollingTable(
                dock ? polling.WirelessTable : polling.WiredTable,
                dock ? polling.WirelessCount : polling.WiredCount);
            if (rates.Count == 0)
            {
                rates = Keychron8kProtocol.DecodePollingTable(
                    dock ? polling.WiredTable : polling.WirelessTable,
                    dock ? polling.WiredCount : polling.WirelessCount);
            }
            caps.SupportedPollingRates = [.. rates.OrderBy(hz => hz)];

            int idx = dock ? polling.WirelessIndex : polling.WiredIndex;
            caps.CurrentPollingRate = Keychron8kProtocol.PollingCodeToHz(idx)
                ?? caps.SupportedPollingRates.FirstOrDefault();
        }

        // ── 传感器 / LOD / 角度 / 消抖 / 休眠 ────────────────────────────────
        caps.SupportsAngleSnapping = true;
        caps.AngleSnapping = baseState.SysLine;
        caps.SupportsRippleControl = true;
        caps.RippleControl = baseState.SysWave;
        caps.SupportsMotionSync = true;
        caps.MotionSync = baseState.SysMotion;
        caps.SupportsAngleTuning = true;
        caps.AngleTuningDeg = baseState.Angle;

        if (baseState.LodCount > 0)
        {
            int lodCount = Math.Clamp(baseState.LodCount, 1, 15);
            caps.SupportedLodOptions = Enumerable.Range(1, lodCount)
                .Select(i => new LodOption(i, lodCount == 11 ? Keychron8kProtocol.LodLevelLabel(i) : $"LOD {i}"))
                .ToList();
            caps.CurrentLod = Math.Clamp(baseState.LodLevel, 1, lodCount);
        }
        else
        {
            caps.SupportedLodOptions = Enumerable.Range(0, 4)
                .Select(i => new LodOption(i, $"LOD {i + 1}"))
                .ToList();
            caps.CurrentLod = Math.Clamp(baseState.SysLod, 0, 3);
        }

        caps.SupportedPerformanceModes =
        [
            new PerformanceModeOption(0, "标准模式", "常规追踪与续航"),
            new PerformanceModeOption(1, "20000 FPS 竞技模式", "开启高帧率传感器采样"),
        ];
        caps.CurrentPerformanceMode = baseState.Fps20k ? 1 : 0;

        caps.SupportsDebounce = true;
        caps.MaxDebounceMs = 20;
        caps.CurrentDebounceMs = Math.Clamp(baseState.DebounceMs, 0, 20);

        caps.SupportsSleepTimeout = true;
        caps.MinSleepSeconds = 60;
        caps.MaxSleepSeconds = 14400;
        caps.SupportedSleepSeconds = [60, 120, 300, 600, 1800, 3600, 7200, 14400];
        caps.CurrentSleepSeconds = baseState.SleepMinutes == 255
            ? caps.MaxSleepSeconds
            : Math.Clamp(baseState.SleepMinutes * 60, 60, caps.MaxSleepSeconds);

        // ── MagOptic 光磁微动 + RT ───────────────────────────────────────────
        var analog = Keychron8kProtocol.ParseAnalog(
            session.Exchange(Keychron8kProtocol.BuildAnalogQuery()));
        if (analog is { Count: > 0 })
        {
            var left = analog.Find(0);
            var right = analog.Find(2);

            caps.SupportsAnalogSwitchTuning = true;
            caps.AnalogSwitchTechName = "Keychron MagOptic 光磁微动 & RT";
            caps.AnalogMaxActuation = 12;
            caps.AnalogMaxRapidTrigger = 11;
            caps.AnalogMaxHaptics = 0;
            caps.SupportsAnalogHapticsSwitch = false;
            caps.LeftAnalogButton = left?.ToButtonConfig(0) ?? right?.ToButtonConfig(0);
            caps.RightAnalogButton = right?.ToButtonConfig(1) ?? left?.ToButtonConfig(1);

            if (left != null && left.TriggerMode is 1 or 2)
            {
                caps.ChoiceGroups.Add(new DeviceChoiceGroup(
                    "keychron_switch_mode", "全局微动模式", left.TriggerMode,
                    [.. Keychron8kProtocol.SwitchModes.Select(m => new LodOption(m.Code, m.Label))],
                    "同时设置左右键的光学 / 磁轴微动模式"));
            }
            if (left != null && left.TriggerMode is 1 or 2)
            {
                caps.ChoiceGroups.Add(new DeviceChoiceGroup(
                    "keychron_left_switch_mode", "左键微动模式", left.TriggerMode,
                    [.. Keychron8kProtocol.SwitchModes.Select(m => new LodOption(m.Code, m.Label))]));
            }
            if (right != null && right.TriggerMode is 1 or 2)
            {
                caps.ChoiceGroups.Add(new DeviceChoiceGroup(
                    "keychron_right_switch_mode", "右键微动模式", right.TriggerMode,
                    [.. Keychron8kProtocol.SwitchModes.Select(m => new LodOption(m.Code, m.Label))]));
            }
        }
    }

    private static void FillDockCapabilities(
        DeviceTuningCapabilities caps,
        Session session,
        ushort vid,
        bool dock)
    {
        Session? dockSession = dock ? null : OpenSession(vid, Keychron8kProtocol.PidTurboLinkDock, out _);
        Session? target = dock ? session : dockSession;
        if (target == null) return;

        try
        {
            int? light = Keychron8kProtocol.ParseDockLight(
                target.Exchange(Keychron8kProtocol.BuildDockLightQuery()));
            if (light is { } mode)
            {
                caps.ChoiceGroups.Add(new DeviceChoiceGroup(
                    "turbolink_dock_light", "底座灯效", mode,
                    [.. Keychron8kProtocol.DockLightModes.Select(m => new LodOption(m.Code, m.Label))],
                    "TurboLink 8K 底座灯光模式"));
            }

            int? led = Keychron8kProtocol.ParseChargeLed(
                target.Exchange(Keychron8kProtocol.BuildChargeLedQuery()));
            if (led is 1 or 2)
            {
                caps.FeatureToggles.Add(new DeviceFeatureToggle(
                    "turbolink_charge_led", "充电指示灯", led == 1,
                    "底座充电指示灯（ON / OFF）"));
            }
        }
        finally
        {
            dockSession?.Dispose();
        }
    }

    // ── 参数写入 ────────────────────────────────────────────────────────────

    public DeviceTuningResult ApplySettings(string deviceId, DeviceTuningUpdate update)
    {
        if (!TryParseVidPid(deviceId, out ushort vid, out ushort pid))
            return new DeviceTuningResult(false, "无效的 Keychron 设备 ID。");

        bool dock = pid == Keychron8kProtocol.PidTurboLinkDock;
        using var session = OpenSession(vid, pid, out _);
        if (session == null)
            return new DeviceTuningResult(false, "未找到 Keychron 控制接口。");

        var errors = new List<string>();
        var baseState = Keychron8kProtocol.ParseBase(
            session.Exchange(Keychron8kProtocol.BuildBaseQuery()));

        if (update.ActiveOnboardProfile is { } slot)
        {
            var frame = Keychron8kProtocol.BuildProfileFrame(slot);
            if (!WriteOk(session, frame)) errors.Add("板载配置切换失败");
        }

        if (update.Dpi is not null || update.DpiStages is { Count: > 0 })
            WriteDpi(session, update, baseState, errors);

        if (update.PollingRateHz is { } hz)
            WritePolling(session, hz, dock, errors);

        bool sensorChanged = update.AngleSnapping != null || update.RippleControl != null
            || update.MotionSync != null || update.PerformanceMode != null || update.LodCode != null;
        if (sensorChanged)
            WriteSensor(session, update, baseState, errors);

        if (update.AngleTuningDeg is { } angle)
        {
            var frame = Keychron8kProtocol.BuildAngleFrame(angle);
            if (!WriteOk(session, frame)) errors.Add("角度调整写入失败");
        }

        if (update.DebounceMs is { } debounce)
        {
            var frame = Keychron8kProtocol.BuildDebounceFrame(debounce);
            if (!WriteOk(session, frame)) errors.Add("消抖时间写入失败");
        }

        if (update.SleepSeconds is { } sleep)
        {
            int minutes = sleep <= 0 ? 255 : Math.Clamp((int)Math.Round(sleep / 60.0), 1, 240);
            var frame = Keychron8kProtocol.BuildSleepFrame(minutes);
            if (!WriteOk(session, frame)) errors.Add("休眠时间写入失败");
        }

        if (update.AnalogSwitches is { } analog)
            WriteAnalogSwitches(session, analog, errors);

        if (update.FeatureChoice is { } choice)
            WriteFeatureChoice(session, vid, choice, dock, errors);

        if (update.FeatureToggle is { } toggle)
        {
            if (toggle.Key == "turbolink_charge_led")
            {
                using Session? dockSession = dock ? null : OpenSession(vid, Keychron8kProtocol.PidTurboLinkDock, out _);
                Session? target = dock ? session : dockSession;
                if (target == null)
                {
                    errors.Add("未找到 TurboLink 8K 底座控制接口");
                }
                else
                {
                    var frame = Keychron8kProtocol.BuildChargeLedSetFrame(toggle.Enabled);
                    if (!WriteOk(target, frame)) errors.Add("充电指示灯写入失败");
                }
            }
            else
            {
                errors.Add($"Keychron 不支持该开关：{toggle.Key}");
            }
        }

        var refreshed = QueryCapabilities(deviceId);
        return errors.Count == 0
            ? new DeviceTuningResult(true, "Keychron 硬件参数已写入。", refreshed)
            : new DeviceTuningResult(false, string.Join("；", errors), refreshed);
    }

    private static void WriteDpi(
        Session session,
        DeviceTuningUpdate update,
        Keychron8kProtocol.KeychronBase? baseState,
        List<string> errors)
    {
        var current = Keychron8kProtocol.ParseDpi(
            session.Exchange(Keychron8kProtocol.BuildDpiQuery()));

        int maxDpi = baseState != null && baseState.MaxDpi > 0 ? baseState.MaxDpi : 32000;
        var stages = current?.Stages.ToList() ?? new List<(int X, int Y)>();
        while (stages.Count < Keychron8kProtocol.MaxDpiStages)
            stages.Add(stages.Count > 0 ? stages[^1] : (800, 800));

        int count = update.DpiStages is { Count: > 0 } requested
            ? requested.Count
            : current?.Count ?? 1;
        count = Math.Clamp(count, 1, Keychron8kProtocol.MaxDpiStages);

        if (update.Dpi is { } dpi)
        {
            int index = Math.Clamp(update.ActiveDpiStage ?? 0, 0, count - 1);
            stages[index] = (ClampDpi(dpi.X, maxDpi), ClampDpi(dpi.Y, maxDpi));
        }

        if (update.DpiStages is { Count: > 0 } list)
        {
            for (int i = 0; i < count; i++)
                stages[i] = (ClampDpi(list[i].X, maxDpi), ClampDpi(list[i].Y, maxDpi));
        }

        byte mask = current?.EnableMask ?? (byte)((1 << count) - 1);
        if (update.DpiStages is not null)
            mask = (byte)((1 << count) - 1);

        var frame = Keychron8kProtocol.BuildDpiSetFrame(
            count, stages, mask, current?.Levels ?? Array.Empty<byte>());
        if (!WriteOk(session, frame))
            errors.Add("DPI 写入失败");
    }

    private static void WritePolling(Session session, int hz, bool dock, List<string> errors)
    {
        if (Keychron8kProtocol.HzToPollingCode(hz) is not { } code) return;

        var current = Keychron8kProtocol.ParsePolling(
            session.Exchange(Keychron8kProtocol.BuildPollingQuery()));
        int wired = current?.WiredIndex ?? 0;
        int wireless = current?.WirelessIndex ?? 0;
        if (dock) wireless = code;
        else wired = code;

        var frame = Keychron8kProtocol.BuildPollingSetFrame(wired, wireless);
        if (WriteOk(session, frame)) return;

        var fallback = Keychron8kProtocol.BuildPollingSetFrame(wired, wireless, fallback: true);
        if (!WriteOk(session, fallback))
            errors.Add("回报率写入失败");
    }

    private static void WriteSensor(
        Session session,
        DeviceTuningUpdate update,
        Keychron8kProtocol.KeychronBase? baseState,
        List<string> errors)
    {
        if (baseState == null)
        {
            errors.Add("未读到主状态，无法合并传感器字段");
            return;
        }

        int lod = baseState.SysLod;
        int lodLevel = baseState.LodLevel;
        if (update.LodCode is { } code)
        {
            if (baseState.LodCount > 0)
                lodLevel = Math.Clamp(code, 1, Math.Clamp(baseState.LodCount, 1, 15));
            else
                lod = Math.Clamp(code, 0, 3);
        }

        var frame = Keychron8kProtocol.BuildSensorFrame(
            wave: update.RippleControl ?? baseState.SysWave,
            line: update.AngleSnapping ?? baseState.SysLine,
            motion: update.MotionSync ?? baseState.SysMotion,
            // 协议未提供滚动方向回读；发送时保持 1=正向，避免意外翻转。
            scrollInverted: false,
            fps20k: update.PerformanceMode is { } mode ? mode >= 1 : baseState.Fps20k,
            lodLevelSupport: baseState.LodCount > 0,
            lod: lod,
            lodLevel: lodLevel);

        if (!WriteOk(session, frame))
            errors.Add("传感器 / LOD 写入失败");
    }

    private static void WriteAnalogSwitches(
        Session session,
        AnalogSwitchUpdate analog,
        List<string> errors)
    {
        var current = Keychron8kProtocol.ParseAnalog(
            session.Exchange(Keychron8kProtocol.BuildAnalogQuery()));
        if (current == null)
        {
            errors.Add("读取光磁微动配置失败");
            return;
        }

        var entries = current.Switches.Select(s => s.Raw.ToArray()).ToList();
        for (int i = 0; i < current.Switches.Count; i++)
        {
            var sw = current.Switches[i];
            AnalogButtonConfig? cfg = sw.Index switch
            {
                0 => analog.Left,
                2 => analog.IndependentButtons ? analog.Right : analog.Left,
                _ => null,
            };
            if (cfg == null) continue;

            // 仅写入实际变化过的字段，未变字节（deadBand / 保留区等）保持原值。
            int? actuation = cfg.Actuation is >= 1 and <= 12 && cfg.Actuation != sw.ActuationLevel
                ? cfg.Actuation
                : null;
            int? rapidTrigger = cfg.RapidTrigger is >= 1 and <= 11 && cfg.RapidTrigger != sw.RapidTriggerLevel
                ? cfg.RapidTrigger
                : null;
            entries[i] = Keychron8kProtocol.UpdateAnalogEntry(
                sw.Raw,
                actuation,
                rapidTrigger,
                cfg.RapidTriggerEnabled != sw.RapidTriggerEnabled ? cfg.RapidTriggerEnabled : null);
        }

        var frame = Keychron8kProtocol.BuildAnalogSetFrame(entries);
        if (!WriteOk(session, frame))
            errors.Add("光磁微动 / RT 写入失败");
    }

    private static void WriteFeatureChoice(
        Session session,
        ushort vid,
        (string Key, int Code) choice,
        bool dock,
        List<string> errors)
    {
        if (choice.Key == "turbolink_dock_light")
        {
            if (choice.Code is < 0 or > 3)
            {
                errors.Add("无效的底座灯效模式");
                return;
            }
            using Session? dockSession = dock ? null : OpenSession(vid, Keychron8kProtocol.PidTurboLinkDock, out _);
            Session? target = dock ? session : dockSession;
            if (target == null)
            {
                errors.Add("未找到 TurboLink 8K 底座控制接口");
                return;
            }
            var cur = Keychron8kProtocol.ParseDockLightFull(
                target.Exchange(Keychron8kProtocol.BuildDockLightQuery()));
            var frame = cur != null
                ? Keychron8kProtocol.BuildDockLightSetFrame(choice.Code, cur.Brightness, cur.Speed, cur.R, cur.G, cur.B)
                : Keychron8kProtocol.BuildDockLightSetFrame(choice.Code);
            if (!WriteOk(target, frame)) errors.Add("底座灯效写入失败");
            return;
        }

        int? targetIndex = choice.Key switch
        {
            "keychron_switch_mode" => null,
            "keychron_left_switch_mode" => 0,
            "keychron_right_switch_mode" => 2,
            _ => -1,
        };
        if (targetIndex is null or 0 or 2)
        {
            WriteSwitchMode(session, targetIndex, choice.Code, errors);
            return;
        }

        errors.Add($"Keychron 不支持该选项：{choice.Key}");
    }

    private static void WriteSwitchMode(
        Session session,
        int? index,
        int mode,
        List<string> errors)
    {
        if (mode is not (1 or 2))
        {
            errors.Add("无效的微动模式");
            return;
        }

        int triggerMode = mode;
        var current = Keychron8kProtocol.ParseAnalog(
            session.Exchange(Keychron8kProtocol.BuildAnalogQuery()));
        if (current == null)
        {
            errors.Add("读取微动模式失败");
            return;
        }

        var entries = current.Switches.Select(s => s.Raw.ToArray()).ToList();
        for (int i = 0; i < current.Switches.Count; i++)
        {
            var sw = current.Switches[i];
            if (index.HasValue && sw.Index != index.Value) continue;
            if (sw.TriggerMode == triggerMode) continue;
            entries[i] = Keychron8kProtocol.UpdateAnalogEntry(sw.Raw, triggerMode: triggerMode);
        }

        var frame = Keychron8kProtocol.BuildAnalogSetFrame(entries);
        if (!WriteOk(session, frame)) errors.Add("微动模式写入失败");
    }

    private static bool WriteOk(Session session, byte[] frame)
    {
        var reply = session.Exchange(frame, WriteTimeoutMs);
        if (reply == null) return false;
        if (reply[1] == Keychron8kProtocol.AckCommand)
            return reply[2] == Keychron8kProtocol.AckStatusOk && reply[3] == frame[1];
        return reply[1] == frame[1];
    }

    private static int ClampDpi(int value, int maxDpi)
        => Math.Clamp(value, 50, Math.Max(50, maxDpi));

    private static bool IsDockId(string deviceId)
        => ProviderIdHelper.TryParsePid(deviceId, out ushort pid)
        && pid == Keychron8kProtocol.PidTurboLinkDock;

    private static bool TryParseVidPid(string deviceId, out ushort vid, out ushort pid)
        => ProviderIdHelper.TryParseVidPid(deviceId, out vid, out pid, Keychron8kProtocol.VidKeychron);

    private static Session? OpenSession(ushort vid, ushort pid, out string? rawName)
    {
        if (OperatingSystem.IsMacOS())
        {
            var macList = MacIOKitHid.Enumerate(vid, pid);
            rawName = macList.Select(x => x.Product).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            return Session.OpenMac(macList.Where(IsMacKeychron));
        }

        var list = HidSafe.EnumerateDevices(vid, pid);
        rawName = list.Select(HidSafe.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        return Session.Open(list.Where(IsHidKeychron));
    }

    // ── 传输会话 ────────────────────────────────────────────────────────────

    private sealed record Probe(
        Keychron8kProtocol.KeychronBase? Base,
        Keychron8kProtocol.KeychronInfo? Info,
        IReadOnlyList<Keychron8kProtocol.KeychronPairedDevice> Paired);

    private sealed class Session : IDisposable
    {
        private readonly HidChannel? _ch;
        private readonly MacIOKitHid.MacHidConnection? _mac;

        private Session(HidChannel? ch, MacIOKitHid.MacHidConnection? mac)
        {
            _ch = ch;
            _mac = mac;
        }

        public static Session? Open(IEnumerable<HidDevice> group)
        {
            foreach (var iface in SelectInterfaces(group))
            {
                var ch = HidChannel.TryOpen(iface);
                if (ch != null) return new Session(ch, null);
            }
            return null;
        }

        public static Session? OpenMac(IEnumerable<MacHidInterfaceInfo> group)
        {
            foreach (var iface in SelectMacInterfaces(group))
            {
                var conn = MacIOKitHid.MacHidConnection.TryOpen(iface, out _);
                if (conn != null) return new Session(null, conn);
            }
            return null;
        }

        /// <summary>写入固定 64B 请求并按 cmd 过滤回包；ACK 也视为匹配。</summary>
        public byte[]? Exchange(byte[] request, int timeoutMs = DefaultTimeoutMs)
        {
            byte cmd = request[1];

            if (_mac != null)
            {
                return Keychron8kProtocol.NormalizeReply(_mac.ExchangeOutput(
                    request[0], request, timeoutMs, raw =>
                    {
                        var rx = Keychron8kProtocol.NormalizeReply(raw);
                        return rx != null && Keychron8kProtocol.IsReplyFor(rx, cmd);
                    }));
            }

            if (_ch == null) return null;

            for (int i = 0; i < 3; i++)
                if (_ch.Read(5) == null) break;

            if (_ch.OutputLength >= Keychron8kProtocol.FrameLength && _ch.WriteOutput(request))
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    var rx = Keychron8kProtocol.NormalizeReply(_ch.Read(90));
                    if (rx != null && Keychron8kProtocol.IsReplyFor(rx, cmd))
                        return rx;
                }
            }

            if (_ch.FeatureLength >= Keychron8kProtocol.FrameLength && _ch.WriteFeature(request))
            {
                Thread.Sleep(40);
                var rx = Keychron8kProtocol.NormalizeReply(_ch.ReadFeature(0));
                if (rx != null && Keychron8kProtocol.IsReplyFor(rx, cmd))
                    return rx;
            }
            return null;
        }

        public void Dispose()
        {
            _ch?.Dispose();
            _mac?.Dispose();
        }
    }

    // ── 设备识别 / 接口选择 ─────────────────────────────────────────────────

    private static bool IsHidKeychron(HidDevice d)
    {
        if (d.VendorID != Keychron8kProtocol.VidKeychron) return false;
        if (d.ProductID is Keychron8kProtocol.PidWired or Keychron8kProtocol.PidTurboLinkDock)
            return true;

        var (page, _) = HidSafe.PrimaryUsage(d);
        return page == Keychron8kProtocol.VendorUsagePage;
    }

    private static bool IsMacKeychron(MacHidInterfaceInfo d)
    {
        if (d.VendorId != Keychron8kProtocol.VidKeychron) return false;
        if (d.ProductId is Keychron8kProtocol.PidWired or Keychron8kProtocol.PidTurboLinkDock)
            return true;
        return HasVendorPage(d);
    }

    private static bool HasVendorPage(MacHidInterfaceInfo d)
        => d.PrimaryUsagePage == Keychron8kProtocol.VendorUsagePage
        || d.UsagePairs.Any(p => p.UsagePage == Keychron8kProtocol.VendorUsagePage);

    private static List<HidDevice> SelectInterfaces(IEnumerable<HidDevice> group)
    {
        var candidates = group
            .Where(d => HidSafe.MaxOutputLen(d) >= 64 || HidSafe.MaxFeatureLen(d) >= 64)
            .ToList();
        var exact = candidates
            .Where(d => HidSafe.PrimaryUsage(d).UsagePage == Keychron8kProtocol.VendorUsagePage)
            .OrderByDescending(HidSafe.MaxOutputLen)
            .ToList();
        return exact.Count > 0
            ? exact
            : candidates.OrderByDescending(HidSafe.MaxOutputLen).ToList();
    }

    private static List<MacHidInterfaceInfo> SelectMacInterfaces(IEnumerable<MacHidInterfaceInfo> group)
    {
        var candidates = group
            .Where(d => d.MaxOutputReportSize >= 64 || d.MaxFeatureReportSize >= 64)
            .ToList();
        var exact = candidates
            .Where(HasVendorPage)
            .OrderByDescending(d => d.MaxOutputReportSize)
            .ToList();
        return exact.Count > 0
            ? exact
            : candidates.OrderByDescending(d => d.MaxOutputReportSize).ToList();
    }
}
