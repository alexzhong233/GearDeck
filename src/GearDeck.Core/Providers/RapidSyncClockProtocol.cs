using HidSharp;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>
/// Teevolution RapidSync 8K LCD 接收器（VID 0x3554, PID 0xF523）屏幕时钟同步协议：
/// 物理端点 UsagePage = 0xFF08, Usage = 0x0002，40 字节 Output Report (Report ID 0x0A)。
/// 帧布局：0x0A, 0x00, 0x10, YearBE(2B), Month, Day, Hour, Minute, Second, Weekday(0=Sun..6=Sat), 28B padding, Checksum(sum mod 256 == 0x55)。
/// </summary>
public static class RapidSyncClockProtocol
{
    public const ushort VendorId = 0x3554;
    public const ushort ProductId = 0xF523;
    public const ushort UsagePage = 0xFF08;
    public const ushort Usage = 0x0002;
    public const byte ReportId = 0x0A;
    public const int ReportSize = 40;
    public const byte CommandCategory = 0x00;
    public const byte TimeSyncOpcode = 0x10;
    public const byte ChecksumTarget = 0x55;

    public const string AutoSyncFeatureKey = "rapidsync_clock_auto";
    public const string ManualSyncChoiceKey = "rapidsync_clock_sync";

    private static readonly object SyncGate = new();
    private static bool _autoSyncEnabled = true;
    private static bool _wasConnected;
    private static DateTimeOffset _lastAutoSyncUtc = DateTimeOffset.MinValue;
    private static DateTime? _lastSyncedLocalTime;

    public static bool AutoSyncEnabled
    {
        get { lock (SyncGate) return _autoSyncEnabled; }
        set { lock (SyncGate) _autoSyncEnabled = value; }
    }

    public static DateTime? LastSyncedLocalTime
    {
        get { lock (SyncGate) return _lastSyncedLocalTime; }
    }

    /// <summary>构建 40 字节 RapidSync 屏幕时间同步 Output 报文。</summary>
    public static byte[] BuildTimeSyncReport(DateTime localTime)
    {
        var report = new byte[ReportSize];
        int year = localTime.Year;
        report[0] = ReportId;
        report[1] = CommandCategory;
        report[2] = TimeSyncOpcode;
        report[3] = (byte)((year >> 8) & 0xFF);
        report[4] = (byte)(year & 0xFF);
        report[5] = (byte)localTime.Month;
        report[6] = (byte)localTime.Day;
        report[7] = (byte)localTime.Hour;
        report[8] = (byte)localTime.Minute;
        report[9] = (byte)localTime.Second;
        report[10] = (byte)localTime.DayOfWeek;

        byte sum = 0;
        for (int i = 0; i < ReportSize - 1; i++)
            sum = unchecked((byte)(sum + report[i]));
        report[ReportSize - 1] = unchecked((byte)(ChecksumTarget - sum));
        return report;
    }

    internal static List<HidDevice> FindClockDevices()
    {
        return HidSafe.EnumerateDevices(VendorId, ProductId)
            .Where(d => HidSafe.MaxOutputLen(d) >= ReportSize
                     && HidReportInspector.GetReportIds(d).OutputIds.Contains(ReportId))
            .OrderBy(d => HidSafe.PrimaryUsage(d) == (UsagePage, Usage) ? 0 : 1)
            .ToList();
    }

    public static bool IsDockPresent() => FindClockDevices().Count > 0;

    public static bool SyncNow(DateTime? localTime = null)
    {
        var devices = FindClockDevices();
        if (devices.Count == 0)
            return false;

        DateTime ts = localTime ?? DateTime.Now;
        byte[] report = BuildTimeSyncReport(ts);
        bool anyWritten = false;
        foreach (var dev in devices)
        {
            using var ch = HidChannel.TryOpen(dev);
            if (ch != null && ch.WriteOutput(report))
                anyWritten = true;
        }

        if (anyWritten)
        {
            lock (SyncGate)
            {
                _lastSyncedLocalTime = ts;
                _lastAutoSyncUtc = DateTimeOffset.UtcNow;
                _wasConnected = true;
            }
        }

        return anyWritten;
    }

    public static bool TryAutoSyncIfDue(DateTimeOffset? utcNow = null)
    {
        DateTimeOffset now = utcNow ?? DateTimeOffset.UtcNow;
        lock (SyncGate)
        {
            bool due = !_wasConnected
                || _lastAutoSyncUtc == DateTimeOffset.MinValue
                || (now - _lastAutoSyncUtc) >= TimeSpan.FromSeconds(60);
            _wasConnected = true;
            if (!_autoSyncEnabled || !due)
                return false;
        }

        return SyncNow();
    }

    public static void MarkDisconnected()
    {
        lock (SyncGate)
            _wasConnected = false;
    }

    public static void AppendClockCapabilities(DeviceTuningCapabilities caps)
    {
        if (!IsDockPresent())
            return;

        bool autoEnabled;
        DateTime? lastSynced;
        lock (SyncGate)
        {
            autoEnabled = _autoSyncEnabled;
            lastSynced = _lastSyncedLocalTime;
        }

        if (caps.FeatureToggles.All(t => !string.Equals(t.Key, AutoSyncFeatureKey, StringComparison.OrdinalIgnoreCase)))
        {
            caps.FeatureToggles.Add(new DeviceFeatureToggle(
                AutoSyncFeatureKey,
                "屏幕时钟自动同步",
                autoEnabled,
                "检测到 RapidSync 8K 接收器时自动同步系统时间（约每分钟节流校准）"));
        }

        if (caps.ChoiceGroups.All(g => !string.Equals(g.Key, ManualSyncChoiceKey, StringComparison.OrdinalIgnoreCase)))
        {
            caps.ChoiceGroups.Add(new DeviceChoiceGroup(
                ManualSyncChoiceKey,
                "RapidSync 8K 屏幕时钟",
                0,
                [new LodOption(1, "立即同步系统时间")],
                lastSynced is { } t ? $"最近同步：{t:HH:mm:ss}" : "点击将当前系统时间推送至 8K 屏幕"));
        }
    }
}
