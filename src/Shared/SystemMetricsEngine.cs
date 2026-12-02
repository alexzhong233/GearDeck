using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

#if GEARDECK_DESKTOP
namespace GearDeck.Desktop.Services;
#else
namespace GearDeck.Metrics;
#endif

/// <summary>
/// 跨平台系统指标共享引擎：支持按 <see cref="MetricScope"/> 惰性初始化 NVML 与 PDH 计数器，
/// 避免未启用 GPU/磁盘指标时加载 nvml.dll 或多余 PDH 句柄。
/// </summary>
public static partial class SystemMetricsEngine
{
    public static IReadOnlyList<MetricDefinition> AllMetrics { get; } =
    [
#if GEARDECK_DESKTOP
        new("CPU", "CPU 占用", "CPU 使用率", "\uE9F5", true),
        new("CPU_FREQ", "CPU 频率", "CPU 实时频率", "\uE945", false),
        new("CPU_TEMP", "CPU 温度", "CPU 核心温度", "\uE9CA", false),
        new("RAM", "内存占用", "内存使用率", "\uE7F1", true),
#else
        new("CPU", "CPU 占用", "CPU 使用率", "\uE950", true),
        new("CPU_FREQ", "CPU 频率", "CPU 实时频率", "\uE945", false),
        new("CPU_TEMP", "CPU 温度", "CPU 核心温度", "\uE9CA", false),
        new("RAM", "内存占用", "内存使用率", "\uE964", true),
#endif
        new("MEM_USED", "已用内存", "已用物理内存", "\uE7F8", true),
        new("GPU", "GPU 占用", "GPU 核心占用", "\uE7F4", true),
        new("GPU_TEMP", "GPU 温度", "GPU 核心温度", "\uE9CA", false),
        new("VRAM", "显存占用", "GPU 显存占用", "\uE74E", true),
        new("NET_DOWN", "下行网速", "网络下载速率", "\uE896", false),
        new("NET_UP", "上行网速", "网络上传速率", "\uE898", false),
        new("DISK", "磁盘活动", "磁盘读写占用", "\uEDA2", true),
        new("DISK_SPACE", "系统盘", "系统盘空间占用", "\uE8B7", true),
        new("UPTIME", "开机时长", "系统运行时长", "\uE916", false),
    ];

    public static IReadOnlyList<string> DefaultFlyoutMetricIds { get; } =
    [
        "CPU", "CPU_FREQ", "CPU_TEMP", "RAM", "GPU", "GPU_TEMP", "VRAM", "NET_DOWN", "NET_UP", "DISK", "DISK_SPACE", "UPTIME"
    ];

    public static bool HwInfoBridgeEnabled
    {
        get => HwInfoSharedMemoryReader.Enabled;
        set => HwInfoSharedMemoryReader.Enabled = value;
    }

    private const double Gb = 1073741824.0;

    private static readonly object Gate = new();
    private static SystemMetricsSnapshot _lastSnapshot = new();
    private static long _lastSampleMs;
    private static MetricScope _lastSampleScope;

    private static ulong _lastIdle, _lastKernel, _lastUser;
    private static ulong _lastMacCpuUser, _lastMacCpuSys, _lastMacCpuIdle, _lastMacCpuNice;
    private static bool _hasMacCpuBaseline;
    private static long _macTotalMemBytes;
    private static int _macPageSize;
    private static long _lastMacGpuSampleMs;
    private static double? _cachedMacGpuPct;
    private static double? _cachedMacVramUsedGb;
    private static long _lastMacGpuTempSampleMs;
    private static int? _cachedMacCpuTempC;
    private static int? _cachedMacGpuTempC;
    private static long _lastMacCpuFreqSampleMs;
    private static double? _cachedMacCpuFreqGhz;
    private static bool _macDvfsProbed;
    private static double[] _macPCoreFreqsGhz = [];
    private static double[] _macECoreFreqsGhz = [];
    private static bool _macIoReportInitAttempted;
    private static IntPtr _macIoReportSub;
    private static IntPtr _macIoReportSubCh;
    private static IntPtr _prevMacIoReportSample;
    private static IntPtr _cfStrIoReportChannels;
    private static ulong _lastNetRx, _lastNetTx;
    private static long _lastNetTick;
    private static double _baseCpuGhz;

    // NVML (NVIDIA GPU 精准指标，仅在需要 GPU/VRAM 时惰性加载)
    private static bool _nvmlProbed;
    private static bool _nvmlOk;
    private static IntPtr _nvmlDevice;
    private static NvmlGetUtil? _nvmlGetUtil;
    private static NvmlGetTemp? _nvmlGetTemp;
    private static NvmlGetMem? _nvmlGetMem;

    // PDH & DXGI (按需添加所需计数器，并按显卡 LUID 隔离集显/独显)
    private static bool _dxgiProbed;
    private static List<GpuAdapterInfo> _dxgiAdapters = [];
    private static bool _pdhQueryOpened;
    private static IntPtr _pdhQuery;
    private static IntPtr _pdhCpuPerf;
    private static IntPtr _pdhDiskTime;
    private static IntPtr _pdhGpu3d;
    private static IntPtr _pdhGpuVram;
    private static IntPtr _pdhGpuSharedVram;
    private static MetricScope _pdhAddedFlags;
    private static bool _pdhPrimed;

    public static MetricScope FromMetricIds(params string?[] ids)
    {
        MetricScope scope = MetricScope.None;
        foreach (string? raw in ids)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            scope |= raw.Trim().ToUpperInvariant() switch
            {
                "NONE" => MetricScope.None,
                "CPU" => MetricScope.Cpu,
                "CPU_FREQ" => MetricScope.CpuFreq,
                "CPU_TEMP" => MetricScope.CpuTemp,
                "RAM" or "MEM" or "MEM_USED" => MetricScope.Memory,
                "GPU" => MetricScope.Gpu,
                "GPU_TEMP" => MetricScope.GpuTemp,
                "VRAM" => MetricScope.Vram,
                "NET_DOWN" or "NET_UP" => MetricScope.Network,
                "DISK" => MetricScope.DiskActive,
                "DISK_SPACE" => MetricScope.DiskSpace,
                "UPTIME" => MetricScope.Uptime,
                _ => MetricScope.Cpu,
            };
        }
        return scope;
    }

    public static SystemMetricsSnapshot LastSnapshot
    {
        get { lock (Gate) return _lastSnapshot; }
    }

    public static SystemMetricsSnapshot Sample(MetricScope scope = MetricScope.All)
    {
        lock (Gate)
        {
            long now = Environment.TickCount64;
            if (_lastSampleMs != 0 && now - _lastSampleMs < 750 && (_lastSampleScope & scope) == scope)
                return _lastSnapshot;
            _lastSampleMs = now;
            _lastSampleScope = scope;

            if (scope == MetricScope.None)
                return _lastSnapshot;

            bool isWindows = OperatingSystem.IsWindows();
            double cpu = scope.HasFlag(MetricScope.Cpu)
                ? (isWindows ? SampleCpu() : SampleMacCpu())
                : _lastSnapshot.CpuPercent;

            var (ramPct, memUsedGb, memTotalGb) = scope.HasFlag(MetricScope.Memory)
                ? (isWindows ? SampleMemory() : SampleMacMemory())
                : (_lastSnapshot.RamPercent, _lastSnapshot.MemUsedGb, _lastSnapshot.MemTotalGb);

            var (netDown, netUp) = scope.HasFlag(MetricScope.Network)
                ? SampleNetwork(now)
                : (_lastSnapshot.NetDownBytesPerSec, _lastSnapshot.NetUpBytesPerSec);

            var (driveLabel, diskUsedPct, diskFreeGb) = scope.HasFlag(MetricScope.DiskSpace)
                ? SampleDiskSpace()
                : (_lastSnapshot.SystemDriveLabel, _lastSnapshot.DiskSpaceUsedPercent, _lastSnapshot.DiskFreeGb);

            bool needCpuFreq = scope.HasFlag(MetricScope.CpuFreq);
            bool needCpuTemp = scope.HasFlag(MetricScope.CpuTemp);
            bool needDiskActive = scope.HasFlag(MetricScope.DiskActive);
            bool needGpuAny = (scope & (MetricScope.Gpu | MetricScope.GpuTemp | MetricScope.Vram)) != 0;
            bool needPdh = isWindows && (needCpuFreq || needDiskActive || scope.HasFlag(MetricScope.Gpu) || scope.HasFlag(MetricScope.Vram));
            bool needHwInfo = isWindows && HwInfoBridgeEnabled &&
                              (needCpuFreq || needCpuTemp || needGpuAny);

            HwInfoSnapshot hwInfo = needHwInfo
                ? HwInfoSharedMemoryReader.TryRead(now)
                : HwInfoSnapshot.Empty;

            double? cpuPerfPct = null;
            double diskActivePct = _lastSnapshot.DiskActivePercent;
            Dictionary<string, double> gpu3dByLuid = [];
            Dictionary<string, double> dedicatedVramByLuid = [];
            Dictionary<string, double> sharedVramByLuid = [];

            if (isWindows)
            {
                if (needCpuFreq)
                    EnsureBaseCpuFreq();
                if (needPdh)
                {
                    EnsurePdhCounters(scope);
                    if (_pdhQuery != IntPtr.Zero && PdhCollectQueryData(_pdhQuery) == 0)
                    {
                        if (_pdhPrimed)
                        {
                            if (needCpuFreq)
                                cpuPerfPct = ReadPdhDouble(_pdhCpuPerf);
                            if (needDiskActive)
                                diskActivePct = Math.Clamp(ReadPdhDouble(_pdhDiskTime) ?? 0, 0, 100);
                            if (scope.HasFlag(MetricScope.Gpu))
                                gpu3dByLuid = SumPdhByLuid(_pdhGpu3d);
                            if (scope.HasFlag(MetricScope.Vram))
                            {
                                dedicatedVramByLuid = SumPdhByLuid(_pdhGpuVram);
                                sharedVramByLuid = SumPdhByLuid(_pdhGpuSharedVram);
                            }
                        }
                        _pdhPrimed = true;
                    }
                }
                if (needGpuAny)
                {
                    EnsureDxgiAdapters();
                    EnsureNvml();
                }
            }

            double? cpuFreqGhz = _lastSnapshot.CpuFreqGhz;
            if (needCpuFreq)
            {
                if (isWindows)
                {
                    if (hwInfo.Connected && hwInfo.CpuFreqGhz is { } hwFreq)
                    {
                        cpuFreqGhz = hwFreq;
                    }
                    else if (_baseCpuGhz > 0)
                    {
                        cpuFreqGhz = cpuPerfPct is { } p && p > 0
                            ? Math.Round(_baseCpuGhz * p / 100.0, 2)
                            : _baseCpuGhz;
                    }
                }
                else if (OperatingSystem.IsMacOS())
                {
                    cpuFreqGhz = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                        ? SampleMacArm64CpuFreqThrottled(now)
                        : SampleMacIntelCpuFreqThrottled(now);
                }
            }

            int? cpuTempC = _lastSnapshot.CpuTempC;
            double? gpuPct = _lastSnapshot.GpuPercent;
            int? gpuTempC = _lastSnapshot.GpuTempC;
            double? vramUsedGb = _lastSnapshot.VramUsedGb;
            double? vramTotalGb = _lastSnapshot.VramTotalGb;
            string? activeGpuName = _lastSnapshot.ActiveGpuName;

            if (OperatingSystem.IsMacOS() && (needCpuTemp || scope.HasFlag(MetricScope.GpuTemp)))
            {
                var (macCpuT, macGpuT) = SampleMacTempsThrottled(now);
                if (needCpuTemp)
                    cpuTempC = macCpuT;
                if (scope.HasFlag(MetricScope.GpuTemp))
                    gpuTempC = macGpuT;
            }
            else if (isWindows && needCpuTemp)
            {
                cpuTempC = hwInfo.Connected ? hwInfo.CpuTempC : null;
            }

            if (needGpuAny)
            {
                gpuPct = null;
                if (!OperatingSystem.IsMacOS())
                    gpuTempC = null;
                vramUsedGb = null;
                vramTotalGb = null;

                if (isWindows)
                {
                    var (dxgiGpuPct, dxgiVramUsed, dxgiVramTotal, dxgiGpuName) =
                        SelectPrimaryGpuByLuid(gpu3dByLuid, dedicatedVramByLuid, sharedVramByLuid, _dxgiAdapters);
                    gpuPct = dxgiGpuPct;
                    vramUsedGb = dxgiVramUsed;
                    vramTotalGb = dxgiVramTotal;
                    if (!string.IsNullOrWhiteSpace(dxgiGpuName))
                        activeGpuName = dxgiGpuName;

                    if (_nvmlOk && _nvmlDevice != IntPtr.Zero)
                    {
                        if (scope.HasFlag(MetricScope.Gpu) && _nvmlGetUtil != null && _nvmlGetUtil(_nvmlDevice, out var util) == 0)
                            gpuPct = util.Gpu;
                        if (scope.HasFlag(MetricScope.GpuTemp) && _nvmlGetTemp != null && _nvmlGetTemp(_nvmlDevice, 0, out uint temp) == 0 && temp < 150)
                            gpuTempC = (int)temp;
                        if (scope.HasFlag(MetricScope.Vram) && _nvmlGetMem != null && _nvmlGetMem(_nvmlDevice, out var mem) == 0 && mem.Total > 0)
                        {
                            vramUsedGb = mem.Used / Gb;
                            vramTotalGb = mem.Total / Gb;
                        }
                    }

                    if (hwInfo.Connected)
                    {
                        if (scope.HasFlag(MetricScope.Gpu) && hwInfo.GpuPercent is { } hwGpuPct)
                            gpuPct = hwGpuPct;
                        if (scope.HasFlag(MetricScope.GpuTemp) && hwInfo.GpuTempC is { } hwGpuTemp)
                            gpuTempC = hwGpuTemp;
                        if (scope.HasFlag(MetricScope.Vram) && hwInfo.VramUsedGb is { } hwVramUsed)
                            vramUsedGb = hwVramUsed;
                        if (scope.HasFlag(MetricScope.Vram) && hwInfo.VramTotalGb is { } hwVramTotal && hwVramTotal > 0)
                            vramTotalGb = hwVramTotal;
                        if (!string.IsNullOrWhiteSpace(hwInfo.GpuName))
                            activeGpuName = hwInfo.GpuName;
                    }
                }
                else if (OperatingSystem.IsMacOS())
                {
                    if (scope.HasFlag(MetricScope.Gpu) || scope.HasFlag(MetricScope.Vram))
                        (gpuPct, vramUsedGb) = SampleMacGpuThrottled(now);
                }

                if (gpuPct is { } gp)
                    gpuPct = Math.Clamp(gp, 0, 100);
            }

            _lastSnapshot = new SystemMetricsSnapshot
            {
                CpuPercent = cpu,
                CpuFreqGhz = cpuFreqGhz,
                CpuTempC = cpuTempC,
                RamPercent = ramPct,
                MemUsedGb = memUsedGb,
                MemTotalGb = memTotalGb,
                GpuPercent = gpuPct,
                GpuTempC = gpuTempC,
                VramUsedGb = vramUsedGb,
                VramTotalGb = vramTotalGb,
                ActiveGpuName = activeGpuName,
                HwInfoConnected = hwInfo.Connected,
                NetDownBytesPerSec = netDown,
                NetUpBytesPerSec = netUp,
                DiskActivePercent = diskActivePct,
                SystemDriveLabel = driveLabel,
                DiskSpaceUsedPercent = diskUsedPct,
                DiskFreeGb = diskFreeGb,
                Uptime = TimeSpan.FromMilliseconds(now),
            };
            return _lastSnapshot;
        }
    }

    public static string FormatTaskbar(string metricId, SystemMetricsSnapshot s)
    {
        return metricId?.ToUpperInvariant() switch
        {
            "NONE" => "",
            "CPU_FREQ" => s.CpuFreqGhz is { } f ? $"{f:F2}GHz" : "--GHz",
            "CPU_TEMP" => s.CpuTempC is { } ct ? $"CPU {ct}°C" : "CPU --°C",
            "RAM" or "MEM" => $"RAM {s.RamPercent:F0}%",
            "MEM_USED" => $"{s.MemUsedGb:F1}G",
            "GPU" => s.GpuPercent is { } g ? $"GPU {g:F0}%" : "GPU --",
            "GPU_TEMP" => s.GpuTempC is { } t ? $"GPU {t}°C" : "GPU --°C",
            "VRAM" => s.VramUsedGb is { } v ? $"VR {v:F1}G" : "VR --",
            "NET_DOWN" => $"↓ {FormatCompactSpeed(s.NetDownBytesPerSec)}",
            "NET_UP" => $"↑ {FormatCompactSpeed(s.NetUpBytesPerSec)}",
            "DISK" => $"DSK {s.DiskActivePercent:F0}%",
            "DISK_SPACE" => $"{s.SystemDriveLabel} {s.DiskSpaceUsedPercent:F0}%",
            "UPTIME" => $"UP {(int)s.Uptime.TotalHours:D2}:{s.Uptime.Minutes:D2}",
            _ => $"CPU {s.CpuPercent:F0}%",
        };
    }

    public static string FormatDetailed(string metricId, SystemMetricsSnapshot s)
    {
        return metricId?.ToUpperInvariant() switch
        {
            "CPU" => $"{s.CpuPercent:F1}%",
            "CPU_FREQ" => s.CpuFreqGhz is { } f ? $"{f:F2} GHz" : "--",
            "CPU_TEMP" => s.CpuTempC is { } ct ? $"{ct} °C" : (OperatingSystem.IsWindows() ? "需开启 HWiNFO" : "未支持"),
            "RAM" or "MEM" => $"{s.RamPercent:F0}% ({s.MemUsedGb:F1} / {s.MemTotalGb:F1} GB)",
            "MEM_USED" => $"{s.MemUsedGb:F1} / {s.MemTotalGb:F1} GB",
            "GPU" => s.GpuPercent is { } g ? $"{g:F0}%" : "无读数",
            "GPU_TEMP" => s.GpuTempC is { } t ? $"{t} °C" : (OperatingSystem.IsWindows() ? "需 NVML/HWiNFO" : "未支持"),
            "VRAM" => s.VramUsedGb is { } vu
                ? (s.VramTotalGb is { } vt && vt > 0 ? $"{vu:F1} / {vt:F1} GB" : $"{vu:F1} GB")
                : "无读数",
            "NET_DOWN" => FormatFullSpeed(s.NetDownBytesPerSec),
            "NET_UP" => FormatFullSpeed(s.NetUpBytesPerSec),
            "DISK" => $"{s.DiskActivePercent:F0}%",
            "DISK_SPACE" => $"{s.DiskSpaceUsedPercent:F0}% (余 {s.DiskFreeGb:F0} GB)",
            "UPTIME" => s.Uptime.TotalDays >= 1
                ? $"{(int)s.Uptime.TotalDays} 天 {s.Uptime.Hours} 小时"
                : $"{(int)s.Uptime.TotalHours:D2} 时 {s.Uptime.Minutes:D2} 分",
            _ => "--",
        };
    }

    public static double? GetPercentage(string metricId, SystemMetricsSnapshot s)
    {
        return metricId?.ToUpperInvariant() switch
        {
            "CPU" => s.CpuPercent,
            "RAM" or "MEM" or "MEM_USED" => s.RamPercent,
            "GPU" => s.GpuPercent,
            "VRAM" => s.VramUsedGb is { } u && s.VramTotalGb is { } t && t > 0 ? Math.Clamp(u * 100.0 / t, 0, 100) : null,
            "DISK" => s.DiskActivePercent,
            "DISK_SPACE" => s.DiskSpaceUsedPercent,
            _ => null,
        };
    }

    internal static string FormatCompactSpeed(double bps)
    {
        if (bps >= 1024 * 1024 * 1024) return $"{bps / (1024 * 1024 * 1024):F1}G";
        if (bps >= 100 * 1024 * 1024) return $"{bps / (1024 * 1024):F0}M";
        if (bps >= 1024 * 1024) return $"{bps / (1024 * 1024):F1}M";
        if (bps >= 1024) return $"{bps / 1024:F0}K";
        return $"{Math.Max(0, bps):F0}B";
    }

    internal static string FormatFullSpeed(double bps)
    {
        if (bps >= 1024 * 1024 * 1024) return $"{bps / (1024 * 1024 * 1024):F2} GB/s";
        if (bps >= 1024 * 1024) return $"{bps / (1024 * 1024):F2} MB/s";
        if (bps >= 1024) return $"{bps / 1024:F1} KB/s";
        return $"{Math.Max(0, bps):F0} B/s";
    }

    private static double SampleCpu()
    {
        double cpu = 0;
        if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
        {
            if (_lastUser > 0 || _lastKernel > 0)
            {
                ulong total = (kernel - _lastKernel) + (user - _lastUser);
                ulong busy = total - (idle - _lastIdle);
                if (total > 0) cpu = 100.0 * busy / total;
            }
            _lastIdle = idle;
            _lastKernel = kernel;
            _lastUser = user;
        }
        return Math.Clamp(cpu, 0, 100);
    }

    private static (double DownBps, double UpBps) SampleNetwork(long nowMs)
    {
        try
        {
            ulong rx = 0, tx = 0;
            if (OperatingSystem.IsWindows())
            {
                if (!TryReadWinIfCounters64(out rx, out tx))
                    (rx, tx) = ReadWinIfCounters32();
            }
            else
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;
                    var st = ni.GetIPv4Statistics();
                    rx += (ulong)Math.Max(0, st.BytesReceived);
                    tx += (ulong)Math.Max(0, st.BytesSent);
                }
            }

            double down = 0, up = 0;
            if (_lastNetTick > 0 && nowMs > _lastNetTick)
            {
                double sec = (nowMs - _lastNetTick) / 1000.0;
                if (rx >= _lastNetRx) down = (rx - _lastNetRx) / sec;
                if (tx >= _lastNetTx) up = (tx - _lastNetTx) / sec;
            }
            _lastNetRx = rx;
            _lastNetTx = tx;
            _lastNetTick = nowMs;
            return (down, up);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static (string DriveLabel, double UsedPct, double FreeGb) SampleDiskSpace()
    {
        try
        {
            string root = OperatingSystem.IsWindows()
                ? (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\")
                : "/";
            var di = new DriveInfo(root);
            double total = di.TotalSize;
            double free = di.AvailableFreeSpace;
            double usedPct = total > 0 ? Math.Clamp((total - free) * 100.0 / total, 0, 100) : 0;
            string label = root == "/" ? "/" : root.TrimEnd('\\', '/');
            return (string.IsNullOrEmpty(label) ? "/" : label, usedPct, free / Gb);
        }
        catch
        {
            return (OperatingSystem.IsWindows() ? "C:" : "/", 0, 0);
        }
    }

    private static string RunCommand(string fileName, IEnumerable<string> arguments)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string arg in arguments)
                psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi);
            if (p == null) return "";
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(1200))
            {
                try { p.Kill(entireProcessTree: true); }
                catch { }
            }
            return output.Trim();
        }
        catch
        {
            return "";
        }
    }

    private static long ParseVmCount(string stat, string key)
    {
        foreach (string line in stat.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith(key, StringComparison.OrdinalIgnoreCase)) continue;
            var m = Regex.Match(trimmed, @"(\d+)");
            if (m.Success && long.TryParse(m.Groups[1].Value, out long v)) return v;
        }
        return 0;
    }

    private static double? ParseDouble(string? text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

}
