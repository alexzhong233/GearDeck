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

[Flags]
public enum MetricScope
{
    None = 0,
    Cpu = 1 << 0,
    CpuFreq = 1 << 1,
    Memory = 1 << 2,
    Gpu = 1 << 3,
    GpuTemp = 1 << 4,
    Vram = 1 << 5,
    Network = 1 << 6,
    DiskActive = 1 << 7,
    DiskSpace = 1 << 8,
    Uptime = 1 << 9,
    CpuTemp = 1 << 10,
    All = Cpu | CpuFreq | CpuTemp | Memory | Gpu | GpuTemp | Vram | Network | DiskActive | DiskSpace | Uptime,
}

public sealed record MetricDefinition(string Id, string ShortLabel, string FullName, string Glyph, bool HasPercentageBar);

public sealed record GpuAdapterInfo(string Name, string LuidKey, uint VendorId, double DedicatedVramGb, double SharedMemGb, bool IsDiscrete);

public sealed class SystemMetricsSnapshot
{
    public double CpuPercent { get; init; }
    public double? CpuFreqGhz { get; init; }
    public int? CpuTempC { get; init; }
    public double RamPercent { get; init; }
    public double MemUsedGb { get; init; }
    public double MemTotalGb { get; init; }
    public double? GpuPercent { get; init; }
    public int? GpuTempC { get; init; }
    public double? VramUsedGb { get; init; }
    public double? VramTotalGb { get; init; }
    public string? ActiveGpuName { get; init; }
    public bool HwInfoConnected { get; init; }
    public double NetDownBytesPerSec { get; init; }
    public double NetUpBytesPerSec { get; init; }
    public double DiskActivePercent { get; init; }
    public string SystemDriveLabel { get; init; } = "C:";
    public double DiskSpaceUsedPercent { get; init; }
    public double DiskFreeGb { get; init; }
    public TimeSpan Uptime { get; init; }
}

