using System.Diagnostics;
using HidSharp;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>
/// 达摩鲨 Darmoshark 提供器：
/// - AIR28 有线 1915:0814 与 8KPL 2.4G 接收器 1915:0801 均走 dms_v2 (0xFF0A) 64B 协议；
/// - 接收器先本地 0x01 获取 pairedPid 与在线状态，在线才发无线 0x41 读取真实电量；离线不虚构电量；
/// - 支持 DPI / 回报率 / LOD / 性能模式 / 休眠 / 消抖 / 传感器微调 / 7 槽位按键重映射，写入后逐条 SaveData。
/// </summary>
public sealed class DarmosharkProvider : ITunablePeripheralProvider
{
    public const string ProviderName = "Darmoshark";
    public string Name => ProviderName;

    private const int DefaultTimeoutMs = 650;

    public bool CanHandleDevice(string deviceId)
        => deviceId.StartsWith("darmoshark:", StringComparison.OrdinalIgnoreCase);

    // ── 设备发现 ────────────────────────────────────────────────────────────

    public IReadOnlyList<PeripheralDevice> Enumerate()
    {
        var results = new List<PeripheralDevice>();

        if (OperatingSystem.IsMacOS())
        {
            foreach (var g in MacIOKitHid.Enumerate()
                         .Where(IsMacDarmoshark)
                         .GroupBy(d => (d.VendorId, d.ProductId)))
            {
                try
                {
                    var (vid, pid) = g.Key;
                    string? rawName = g.Select(x => x.Product).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                    var probe = ProbeMac(g, pid);
                    results.Add(BuildDevice(vid, pid, rawName, probe.State, probe.Online));
                }
                catch (Exception ex)
                {
                    Diag.Log($"Darmoshark(mac) {g.Key.VendorId:X4}:{g.Key.ProductId:X4}: {ex.Message}");
                }
            }
            return results;
        }

        foreach (var g in HidSafe.EnumerateDevices()
                     .Where(IsHidDarmoshark)
                     .GroupBy(d => ((ushort)d.VendorID, (ushort)d.ProductID)))
        {
            try
            {
                var (vid, pid) = g.Key;
                string? rawName = g.Select(HidSafe.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                var probe = ProbeHid(g, pid);
                results.Add(BuildDevice(vid, pid, rawName, probe.State, probe.Online));
            }
            catch (Exception ex)
            {
                Diag.Log($"Darmoshark {g.Key.Item1:X4}:{g.Key.Item2:X4}: {ex.Message}");
            }
        }
        return results;
    }

    private static ProbeResult ProbeHid(IEnumerable<HidDevice> group, ushort pid)
    {
        using var session = Session.Open(group);
        if (session == null) return new ProbeResult(null, false);

        var local = DarmosharkProtocol.ParseState(session.Exchange(DarmosharkProtocol.BuildStateQuery()));
        if (local == null) return new ProbeResult(null, false);

        if (pid != DarmosharkProtocol.Pid8kplReceiver)
            return new ProbeResult(local, true);

        // 接收器：本地查询只用于识别配对鼠标与在线状态。
        if (!local.Online || local.PairedPid == 0)
            return new ProbeResult(local, false);

        var remote = DarmosharkProtocol.ParseState(session.Exchange(DarmosharkProtocol.BuildStateQuery(wireless: true)));
        return new ProbeResult(remote ?? local, true);
    }

    private static ProbeResult ProbeMac(IEnumerable<MacHidInterfaceInfo> group, ushort pid)
    {
        using var session = Session.OpenMac(group);
        if (session == null) return new ProbeResult(null, false);

        var local = DarmosharkProtocol.ParseState(session.Exchange(DarmosharkProtocol.BuildStateQuery()));
        if (local == null) return new ProbeResult(null, false);

        if (pid != DarmosharkProtocol.Pid8kplReceiver)
            return new ProbeResult(local, true);

        if (!local.Online || local.PairedPid == 0)
            return new ProbeResult(local, false);

        var remote = DarmosharkProtocol.ParseState(session.Exchange(DarmosharkProtocol.BuildStateQuery(wireless: true)));
        return new ProbeResult(remote ?? local, true);
    }

    private static PeripheralDevice BuildDevice(
        ushort vid,
        ushort pid,
        string? rawName,
        DarmosharkProtocol.DarmosharkState? state,
        bool online)
    {
        bool wireless = pid == DarmosharkProtocol.Pid8kplReceiver;
        string name = DarmosharkProtocol.ResolveModelName(vid, pid, state?.PairedPid ?? 0, rawName);
        int? battery = state?.BatteryPercent;
        bool sleeping = wireless ? !online : state == null;

        return new PeripheralDevice
        {
            Id = $"darmoshark:{vid:X4}-{pid:X4}",
            VendorId = vid,
            ProductId = pid,
            Name = name,
            Kind = DeviceKind.Mouse,
            Provider = ProviderName,
            Connected = true,
            IsSleeping = sleeping,
            Transport = wireless ? "2.4G" : "USB",
            BatteryPercent = battery,
            State = state == null ? BatteryState.Unknown : DarmosharkProtocol.ToBatteryState(state.ChargeRaw, battery),
            Note = sleeping
                ? "达摩鲨接收器已连接（鼠标休眠中，晃动唤醒后重新读取）"
                : state == null ? "未读到真实电量，不显示估算值" : null,
            LastUpdated = DateTimeOffset.Now,
        };
    }

    // ── 能力读取 ────────────────────────────────────────────────────────────

    public DeviceTuningCapabilities QueryCapabilities(string deviceId)
    {
        var caps = new DeviceTuningCapabilities { DeviceId = deviceId };
        if (!TryParseVidPid(deviceId, out ushort vid, out ushort pid))
        {
            caps.StatusMessage = "无效的 Darmoshark 设备 ID。";
            return caps;
        }

        var list = HidSafe.EnumerateDevices(vid, pid);
        IReadOnlyList<MacHidInterfaceInfo> macList = OperatingSystem.IsMacOS()
            ? MacIOKitHid.Enumerate(vid, pid)
            : [];
        using var session = OperatingSystem.IsMacOS()
            ? Session.OpenMac(macList.Where(IsMacDarmoshark))
            : Session.Open(list.Where(IsHidDarmoshark));
        if (session == null)
        {
            caps.StatusMessage = "未找到达摩鲨设备控制接口，请确认接收器或数据线已插牢。";
            return caps;
        }

        string? rawName = OperatingSystem.IsMacOS()
            ? macList.Select(x => x.Product).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
            : list.Select(HidSafe.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));

        var local = DarmosharkProtocol.ParseState(session.Exchange(DarmosharkProtocol.BuildStateQuery()));
        if (local == null)
        {
            caps.StatusMessage = "达摩鲨设备未响应状态读取，请唤醒后重试。";
            return caps;
        }

        bool wireless = pid == DarmosharkProtocol.Pid8kplReceiver;
        var state = local;
        if (wireless)
        {
            if (!local.Online)
            {
                caps.StatusMessage = "达摩鲨鼠标当前处于无线休眠状态，请晃动唤醒后重新读取设备参数。";
                return caps;
            }
            state = DarmosharkProtocol.ParseState(session.Exchange(DarmosharkProtocol.BuildStateQuery(wireless: true))) ?? local;
        }

        var sensor = DarmosharkProtocol.ParseSensor(session.Exchange(DarmosharkProtocol.BuildSensorQuery(wireless), 800));
        var system = DarmosharkProtocol.ParseSystem(session.Exchange(DarmosharkProtocol.BuildSystemQuery(wireless), 800));

        caps.IsOnline = true;
        caps.SupportsHostModeSwitch = false;
        caps.OnboardProfileCount = 5;
        caps.OnboardProfileNames = ["配置 1", "配置 2", "配置 3", "配置 4", "配置 5"];
        caps.ActiveOnboardProfile = Math.Clamp((int)state.Profile, 0, 4);

        caps.SupportsDpi = true;
        caps.SupportsDpiStagesWrite = true;
        caps.SupportsIndependentXY = true;
        caps.MinDpi = 50;
        caps.MaxDpi = 40000;
        caps.DpiStep = 1;
        int stageCount = Math.Clamp(sensor?.DpiCount ?? 5, 1, 5);
        caps.DpiStages = sensor == null
            ? new List<(int X, int Y)> { (800, 800), (800, 800), (800, 800), (800, 800), (800, 800) }
            : sensor.DpiStages.Take(stageCount).Select(s => (ClampDpi(s.X), ClampDpi(s.Y))).ToList();
        while (caps.DpiStages.Count < stageCount) caps.DpiStages.Add((800, 800));
        caps.ActiveDpiStage = Math.Clamp(sensor?.DpiStage ?? 0, 0, Math.Max(0, caps.DpiStages.Count - 1));
        caps.CurrentDpiX = caps.DpiStages[caps.ActiveDpiStage].X;
        caps.CurrentDpiY = caps.DpiStages[caps.ActiveDpiStage].Y;

        int maxHz = state.ReportRateMax > 0
            ? (DarmosharkProtocol.RateCodeToHz(state.ReportRateMax) ?? 8000)
            : 8000;
        caps.CurrentPollingRate = system != null && system.PollingRateHz > 0 ? system.PollingRateHz : 1000;
        caps.SupportedPollingRates = DarmosharkProtocol.PollingRates
            .Where(r => r <= maxHz && (r != 250 || caps.CurrentPollingRate == 250))
            .ToList();
        if (caps.SupportedPollingRates.Count == 0)
            caps.SupportedPollingRates = [.. DarmosharkProtocol.PollingRates];

        caps.SupportedLodOptions = [.. DarmosharkProtocol.LodCodes
            .Select(code => new LodOption(code, DarmosharkProtocol.LodLabel(code) ?? $"{code}"))];
        caps.CurrentLod = sensor?.Lod ?? 1;
        caps.SupportsAngleSnapping = true;
        caps.AngleSnapping = sensor?.AngleSnapping ?? false;
        caps.SupportsRippleControl = true;
        caps.RippleControl = sensor?.Ripple ?? false;
        caps.SupportsMotionSync = true;
        caps.MotionSync = sensor?.MotionSync ?? false;
        caps.SupportsAngleTuning = true;
        caps.AngleTuningDeg = Math.Clamp(sensor?.Angle ?? 0, -30, 30);

        caps.SupportedPerformanceModes = [.. DarmosharkProtocol.PerformanceModes
            .Select(m => new PerformanceModeOption(m.Code, m.Label, m.Description))];
        caps.CurrentPerformanceMode = sensor == null ? 0 : DarmosharkProtocol.GetPerformanceMode(sensor);

        caps.SupportsDebounce = true;
        caps.MaxDebounceMs = 20;
        caps.CurrentDebounceMs = Math.Clamp((int)(system?.Debounce ?? 0), 0, 20);
        caps.SupportsSleepTimeout = true;
        caps.MinSleepSeconds = 60;
        caps.MaxSleepSeconds = 3600;
        caps.SupportedSleepSeconds = [60, 120, 300, 600, 1800, 3600];
        caps.CurrentSleepSeconds = Math.Clamp(system?.Sleep ?? 300, 0, 3600);

        var availableActions = DarmosharkProtocol.KeyActionLabels;
        foreach (int keyIdx in DarmosharkProtocol.KeySlots)
        {
            var reply = session.Exchange(DarmosharkProtocol.BuildKeyReadFrame(keyIdx, wireless), 550);
            var action = DarmosharkProtocol.ParseKeyReply(reply);
            string label = action == null ? "未知" : DarmosharkProtocol.FormatKeyAction(action);
            caps.ButtonBindings.Add(new ButtonBindingSlot(
                keyIdx,
                DarmosharkProtocol.GetKeySlotName(keyIdx),
                label,
                availableActions));
        }

        caps.StatusMessage = string.IsNullOrWhiteSpace(rawName)
            ? "已读取达摩鲨 dms_v2 硬件配置（DPI / 回报率 / LOD / 传感器 / 按键映射）。"
            : $"已读取 {DarmosharkProtocol.ResolveModelName(vid, pid, state.PairedPid, rawName)} 硬件配置。";
        return caps;
    }

    // ── 参数写入 ────────────────────────────────────────────────────────────

    public DeviceTuningResult ApplySettings(string deviceId, DeviceTuningUpdate update)
    {
        if (!TryParseVidPid(deviceId, out ushort vid, out ushort pid))
            return new DeviceTuningResult(false, "无效的 Darmoshark 设备 ID。");

        var list = HidSafe.EnumerateDevices(vid, pid);
        IReadOnlyList<MacHidInterfaceInfo> macList = OperatingSystem.IsMacOS()
            ? MacIOKitHid.Enumerate(vid, pid)
            : [];
        using var session = OperatingSystem.IsMacOS()
            ? Session.OpenMac(macList.Where(IsMacDarmoshark))
            : Session.Open(list.Where(IsHidDarmoshark));
        if (session == null)
            return new DeviceTuningResult(false, "未找到达摩鲨设备控制接口。");

        var local = DarmosharkProtocol.ParseState(session.Exchange(DarmosharkProtocol.BuildStateQuery()));
        if (local == null)
            return new DeviceTuningResult(false, "达摩鲨设备未响应，请唤醒后重试。");

        bool wireless = pid == DarmosharkProtocol.Pid8kplReceiver;
        if (wireless && !local.Online)
            return new DeviceTuningResult(false, "达摩鲨鼠标处于无线休眠状态，无法写入硬件参数。");

        var rawSensor = session.Exchange(DarmosharkProtocol.BuildSensorQuery(wireless), 800);
        var rawSystem = session.Exchange(DarmosharkProtocol.BuildSystemQuery(wireless), 800);
        if (rawSensor == null || rawSystem == null)
            return new DeviceTuningResult(false, "读取达摩鲨当前配置失败，为避免覆盖未知字节已取消写入。");

        var sensorUpdate = new DarmosharkProtocol.DarmosharkSensorUpdate();
        if (update.DpiStages is { Count: > 0 } stages)
        {
            sensorUpdate.DpiStages = stages.Select(s => (ClampDpi(s.X), ClampDpi(s.Y))).ToList();
            sensorUpdate.DpiCount = Math.Clamp(stages.Count, 1, 5);
        }
        else if (update.Dpi is { } dpi)
        {
            var current = DarmosharkProtocol.ParseSensor(rawSensor);
            int idx = Math.Clamp(update.ActiveDpiStage ?? current?.DpiStage ?? 0, 0, 4);
            var existingStages = current?.DpiStages.ToList()
                ?? new List<(int X, int Y)> { (800, 800), (800, 800), (800, 800), (800, 800), (800, 800) };
            while (existingStages.Count < 5) existingStages.Add((800, 800));
            existingStages[idx] = (ClampDpi(dpi.X), ClampDpi(dpi.Y));
            sensorUpdate.DpiStages = existingStages;
        }
        if (update.ActiveDpiStage is { } activeStage)
            sensorUpdate.DpiStage = Math.Clamp(activeStage, 0, 4);
        if (update.LodCode is { } lod)
            sensorUpdate.Lod = (byte)Math.Clamp(lod, byte.MinValue, byte.MaxValue);
        if (update.AngleSnapping is { } snap)
            sensorUpdate.AngleSnapping = snap;
        if (update.RippleControl is { } ripple)
            sensorUpdate.Ripple = ripple;
        if (update.MotionSync is { } motionSync)
            sensorUpdate.MotionSync = motionSync;
        if (update.AngleTuningDeg is { } angle)
            sensorUpdate.Angle = Math.Clamp(angle, -30, 30);
        if (update.PerformanceMode is { } perf)
        {
            sensorUpdate.FullSpeed = perf >= 1;
            sensorUpdate.MaxSpeed = perf >= 2;
        }
        if (HasSensorChanges(sensorUpdate))
        {
            var frame = DarmosharkProtocol.BuildSensorWriteFrame(rawSensor, sensorUpdate, wireless);
            if (!WriteAndSave(session, frame, wireless))
                return new DeviceTuningResult(false, "达摩鲨传感器配置写入失败。");
        }

        var systemUpdate = new DarmosharkProtocol.DarmosharkSystemUpdate();
        if (update.PollingRateHz is { } hz && DarmosharkProtocol.HzToRateCode(hz) is { } rateCode)
            systemUpdate.RateCode = rateCode;
        if (update.DebounceMs is { } debounce)
            systemUpdate.Debounce = (byte)Math.Clamp(debounce, byte.MinValue, byte.MaxValue);
        if (update.SleepSeconds is { } sleep)
            systemUpdate.Sleep = Math.Clamp(sleep, 0, 0xFFFF);
        if (HasSystemChanges(systemUpdate))
        {
            var frame = DarmosharkProtocol.BuildSystemWriteFrame(rawSystem, systemUpdate, wireless);
            if (!WriteAndSave(session, frame, wireless))
                return new DeviceTuningResult(false, "达摩鲨系统配置写入失败。");
        }

        if (update.ActiveOnboardProfile is { } slot)
        {
            var frame = DarmosharkProtocol.BuildSlotSwitchFrame(Math.Clamp(slot, 0, 4), wireless);
            if (!WriteAndSave(session, frame, wireless))
                return new DeviceTuningResult(false, "达摩鲨配置槽位切换失败。");
        }

        if (update.ButtonBinding is { } binding)
        {
            if (!DarmosharkProtocol.TryEncodeKeyAction(binding.Action, out var action))
                return new DeviceTuningResult(false, $"不支持的达摩鲨按键动作：{binding.Action}");
            var frame = DarmosharkProtocol.BuildKeyWriteFrame(binding.SlotIndex, action, wireless);
            if (!WriteAndSave(session, frame, wireless))
                return new DeviceTuningResult(false, "达摩鲨按键映射写入失败。");
        }

        return new DeviceTuningResult(true, "达摩鲨硬件参数已写入并保存。", QueryCapabilities(deviceId));
    }

    private static bool HasSensorChanges(DarmosharkProtocol.DarmosharkSensorUpdate u)
        => u.AngleSnapping.HasValue || u.Ripple.HasValue || u.MotionSync.HasValue
        || u.FullSpeed.HasValue || u.MaxSpeed.HasValue || u.Lod.HasValue
        || u.Angle.HasValue || u.DpiStage.HasValue || u.DpiCount.HasValue || u.DpiStages != null;

    private static bool HasSystemChanges(DarmosharkProtocol.DarmosharkSystemUpdate u)
        => u.Sleep.HasValue || u.BleSleep.HasValue || u.RateCode.HasValue || u.Debounce.HasValue;

    private static bool WriteAndSave(Session session, byte[] frame, bool wireless)
    {
        if (session.Exchange(frame, 800) == null) return false;
        Thread.Sleep(20);
        session.Exchange(DarmosharkProtocol.BuildSaveDataFrame(wireless), 400);
        return true;
    }

    // ── 传输会话 ────────────────────────────────────────────────────────────

    private readonly record struct ProbeResult(DarmosharkProtocol.DarmosharkState? State, bool Online);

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

        public byte[]? Exchange(byte[] request, int timeoutMs = DefaultTimeoutMs)
        {
            byte reqCmd = (byte)(request[0] & 0x3F);
            byte reqSub = request[3];
            bool Match(byte[]? raw)
            {
                var normalized = DarmosharkProtocol.NormalizeReply(raw);
                if (normalized == null || normalized.Length < 64) return false;
                byte respCmd = (byte)(normalized[0] & 0x3F);
                if (respCmd != reqCmd) return false;
                if (normalized[3] == reqSub) return true;
                return reqCmd == DarmosharkProtocol.CmdState && normalized[3] == 0x03;
            }

            if (_mac != null)
            {
                var reply = _mac.ExchangeOutput(
                    0,
                    DarmosharkProtocol.PrependReportIdZero(request),
                    timeoutMs,
                    Match);
                return DarmosharkProtocol.NormalizeReply(reply);
            }

            if (_ch == null) return null;
            for (int i = 0; i < 3; i++)
                if (_ch.Read(5) == null) break;

            if (_ch.OutputLength >= 64 &&
                _ch.WriteOutput(_ch.OutputLength == 65 ? DarmosharkProtocol.PrependReportIdZero(request) : request))
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    var reply = DarmosharkProtocol.NormalizeReply(_ch.Read(90));
                    if (Match(reply)) return reply;
                }
            }

            if (_ch.FeatureLength >= 64 &&
                _ch.WriteFeature(_ch.FeatureLength == 65 ? DarmosharkProtocol.PrependReportIdZero(request) : request))
            {
                Thread.Sleep(45);
                var reply = DarmosharkProtocol.NormalizeReply(_ch.ReadFeature(0));
                if (Match(reply)) return reply;
            }
            return null;
        }

        public bool Send(byte[] packet)
        {
            if (_mac != null)
                return _mac.WriteOutputReport(0, DarmosharkProtocol.PrependReportIdZero(packet));
            if (_ch == null) return false;
            if (_ch.OutputLength >= 64)
                return _ch.WriteOutput(_ch.OutputLength == 65 ? DarmosharkProtocol.PrependReportIdZero(packet) : packet);
            if (_ch.FeatureLength >= 64)
                return _ch.WriteFeature(_ch.FeatureLength == 65 ? DarmosharkProtocol.PrependReportIdZero(packet) : packet);
            return false;
        }

        public void Dispose()
        {
            _ch?.Dispose();
            _mac?.Dispose();
        }
    }

    // ── 设备识别 / 接口选择 ─────────────────────────────────────────────────

    private static bool IsHidDarmoshark(HidDevice d)
    {
        if (d.VendorID != DarmosharkProtocol.VidNordic) return false;
        if (d.ProductID is DarmosharkProtocol.Pid8kplReceiver or DarmosharkProtocol.PidAir28Wired)
            return true;

        var (page, usage) = HidSafe.PrimaryUsage(d);
        if (page == DarmosharkProtocol.VendorUsagePage && usage == DarmosharkProtocol.VendorUsage &&
            (ContainsBrand(HidSafe.ProductName(d)) || ContainsBrand(HidSafe.Manufacturer(d))))
            return true;

        return ContainsBrand(HidSafe.ProductName(d)) || ContainsBrand(HidSafe.Manufacturer(d));
    }

    private static bool IsMacDarmoshark(MacHidInterfaceInfo d)
    {
        if (d.VendorId != DarmosharkProtocol.VidNordic) return false;
        if (d.ProductId is DarmosharkProtocol.Pid8kplReceiver or DarmosharkProtocol.PidAir28Wired)
            return true;
        if (d.HasUsage(DarmosharkProtocol.VendorUsagePage, DarmosharkProtocol.VendorUsage) &&
            (ContainsBrand(d.Product) || ContainsBrand(d.Manufacturer)))
            return true;
        return ContainsBrand(d.Product) || ContainsBrand(d.Manufacturer);
    }

    private static bool ContainsBrand(string? name)
        => !string.IsNullOrWhiteSpace(name)
        && (name.Contains("MOJI", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Darmoshark", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Air28", StringComparison.OrdinalIgnoreCase)
            || name.Contains("8KPL", StringComparison.OrdinalIgnoreCase));

    private static List<HidDevice> SelectInterfaces(IEnumerable<HidDevice> group)
    {
        var candidates = group
            .Where(d => HidSafe.MaxOutputLen(d) >= 64 || HidSafe.MaxFeatureLen(d) >= 64)
            .ToList();
        var exact = candidates
            .Where(d =>
            {
                var (page, usage) = HidSafe.PrimaryUsage(d);
                return page == DarmosharkProtocol.VendorUsagePage && usage == DarmosharkProtocol.VendorUsage;
            })
            .OrderByDescending(HidSafe.MaxOutputLen)
            .ToList();
        return exact.Count > 0 ? exact : candidates.OrderByDescending(HidSafe.MaxOutputLen).ToList();
    }

    private static List<MacHidInterfaceInfo> SelectMacInterfaces(IEnumerable<MacHidInterfaceInfo> group)
    {
        var candidates = group
            .Where(d => d.MaxOutputReportSize >= 64 || d.MaxFeatureReportSize >= 64)
            .ToList();
        var exact = candidates
            .Where(d => d.HasUsage(DarmosharkProtocol.VendorUsagePage, DarmosharkProtocol.VendorUsage))
            .OrderByDescending(d => d.MaxOutputReportSize)
            .ToList();
        return exact.Count > 0 ? exact : candidates.OrderByDescending(d => d.MaxOutputReportSize).ToList();
    }

    private static int ClampDpi(int value) => value is < 50 or > 40000 ? (value <= 0 ? 800 : Math.Clamp(value, 50, 40000)) : value;

    private static bool TryParseVidPid(string deviceId, out ushort vid, out ushort pid)
        => ProviderIdHelper.TryParseVidPid(deviceId, out vid, out pid, DarmosharkProtocol.VidNordic);
}
