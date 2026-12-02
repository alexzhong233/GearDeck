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

public static partial class SystemMetricsEngine
{
    private static double SampleMacCpu()
    {
        if (OperatingSystem.IsMacOS() && TrySampleMacHostCpu(out double nativePct))
            return nativePct;

        string load = RunCommand("/usr/sbin/sysctl", ["-n", "vm.loadavg"]);
        return ParseMacLoadAvgPercent(load, Environment.ProcessorCount);
    }

    public static double ParseMacLoadAvgPercent(string loadOutput, int processorCount)
    {
        if (string.IsNullOrWhiteSpace(loadOutput)) return 0;
        string cleaned = loadOutput.Replace("{", " ").Replace("}", " ");
        string[] parts = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || ParseDouble(parts[0]) is not { } oneMin)
            return 0;
        int cores = Math.Max(1, processorCount);
        return Math.Clamp(oneMin / cores * 100.0, 0, 100);
    }

    private static bool TrySampleMacHostCpu(out double percent)
    {
        percent = 0;
        try
        {
            var info = new uint[4];
            int count = 4;
            if (host_statistics(mach_host_self(), 3 /* HOST_CPU_LOAD_INFO */, info, ref count) != 0)
                return false;

            ulong user = info[0], sys = info[1], idle = info[2], nice = info[3];
            if (_hasMacCpuBaseline)
            {
                ulong dUser = user >= _lastMacCpuUser ? user - _lastMacCpuUser : 0;
                ulong dSys = sys >= _lastMacCpuSys ? sys - _lastMacCpuSys : 0;
                ulong dIdle = idle >= _lastMacCpuIdle ? idle - _lastMacCpuIdle : 0;
                ulong dNice = nice >= _lastMacCpuNice ? nice - _lastMacCpuNice : 0;
                ulong total = dUser + dSys + dIdle + dNice;
                if (total > 0)
                    percent = Math.Clamp(100.0 * (dUser + dSys + dNice) / total, 0, 100);
            }
            _lastMacCpuUser = user;
            _lastMacCpuSys = sys;
            _lastMacCpuIdle = idle;
            _lastMacCpuNice = nice;
            _hasMacCpuBaseline = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static (double? GpuPct, double? VramUsedGb) SampleMacGpuThrottled(long nowMs)
    {
        if (_lastMacGpuSampleMs != 0 && nowMs - _lastMacGpuSampleMs < 2000)
            return (_cachedMacGpuPct, _cachedMacVramUsedGb);
        _lastMacGpuSampleMs = nowMs;

        try
        {
            string outText = RunCommand("/usr/sbin/ioreg", ["-r", "-d", "1", "-w", "0", "-c", "IOAccelerator"]);
            if (!string.IsNullOrWhiteSpace(outText))
            {
                var utilMatch = Regex.Match(outText, @"""Device Utilization %""\s*=\s*(\d+)");
                if (utilMatch.Success && double.TryParse(utilMatch.Groups[1].Value, out double u))
                    _cachedMacGpuPct = Math.Clamp(u, 0, 100);

                var memMatch = Regex.Match(outText, @"""In use system memory""\s*=\s*(\d+)");
                if (memMatch.Success && double.TryParse(memMatch.Groups[1].Value, out double bytes) && bytes > 0)
                    _cachedMacVramUsedGb = bytes / Gb;
            }
        }
        catch { }
        return (_cachedMacGpuPct, _cachedMacVramUsedGb);
    }

    private static double? SampleMacIntelCpuFreqThrottled(long nowMs)
    {
        if (_lastMacCpuFreqSampleMs != 0 && nowMs - _lastMacCpuFreqSampleMs < 2000)
            return _cachedMacCpuFreqGhz;
        _lastMacCpuFreqSampleMs = nowMs;

        string hz = RunCommand("/usr/sbin/sysctl", ["-n", "hw.cpufrequency"]);
        if (ParseDouble(hz) is { } frequency && frequency > 0)
            _cachedMacCpuFreqGhz = Math.Round(frequency / 1000000000.0, 2);
        return _cachedMacCpuFreqGhz;
    }

    private static double? SampleMacArm64CpuFreqThrottled(long nowMs)
    {
        if (_lastMacCpuFreqSampleMs != 0 && nowMs - _lastMacCpuFreqSampleMs < 2000)
            return _cachedMacCpuFreqGhz;
        _lastMacCpuFreqSampleMs = nowMs;

        try
        {
            EnsureMacDvfsTables();
            if (_macPCoreFreqsGhz.Length == 0 && _macECoreFreqsGhz.Length == 0)
                return _cachedMacCpuFreqGhz;

            if (!_macIoReportInitAttempted)
            {
                _macIoReportInitAttempted = true;
                IntPtr group = CreateCfStr("CPU Stats");
                IntPtr subGroup = CreateCfStr("CPU Core Performance States");
                _cfStrIoReportChannels = CreateCfStr("IOReportChannels");
                try
                {
                    IntPtr channels = IOReportCopyChannelsInGroup(group, subGroup, 0, 0, 0);
                    if (channels != IntPtr.Zero)
                    {
                        try
                        {
                            _macIoReportSub = IOReportCreateSubscription(IntPtr.Zero, channels, out _macIoReportSubCh, 0, IntPtr.Zero);
                        }
                        finally
                        {
                            CFRelease(channels);
                        }
                    }
                }
                finally
                {
                    if (group != IntPtr.Zero) CFRelease(group);
                    if (subGroup != IntPtr.Zero) CFRelease(subGroup);
                }
            }

            if (_macIoReportSub == IntPtr.Zero || _macIoReportSubCh == IntPtr.Zero || _cfStrIoReportChannels == IntPtr.Zero)
                return _cachedMacCpuFreqGhz;

            if (_prevMacIoReportSample == IntPtr.Zero)
            {
                _prevMacIoReportSample = IOReportCreateSamples(_macIoReportSub, _macIoReportSubCh, IntPtr.Zero);
                if (_prevMacIoReportSample == IntPtr.Zero)
                    return _cachedMacCpuFreqGhz;
                Thread.Sleep(60);
            }

            IntPtr currentSample = IOReportCreateSamples(_macIoReportSub, _macIoReportSubCh, IntPtr.Zero);
            if (currentSample == IntPtr.Zero)
                return _cachedMacCpuFreqGhz;

            IntPtr delta = IntPtr.Zero;
            try
            {
                delta = IOReportCreateSamplesDelta(_prevMacIoReportSample, currentSample, IntPtr.Zero);
                CFRelease(_prevMacIoReportSample);
                _prevMacIoReportSample = currentSample;
                currentSample = IntPtr.Zero;

                if (delta == IntPtr.Zero)
                    return _cachedMacCpuFreqGhz;

                IntPtr arr = CFDictionaryGetValue(delta, _cfStrIoReportChannels);
                if (arr == IntPtr.Zero)
                    return _cachedMacCpuFreqGhz;

                long chCount = CFArrayGetCount(arr);
                double pWeightedSum = 0, pResidencySum = 0;
                double allWeightedSum = 0, allResidencySum = 0;

                for (long i = 0; i < chCount; i++)
                {
                    IntPtr item = CFArrayGetValueAtIndex(arr, i);
                    string cname = ReadCfStr(IOReportChannelGetChannelName(item));
                    bool isP = cname.StartsWith("PCPU", StringComparison.Ordinal);
                    bool isE = cname.StartsWith("ECPU", StringComparison.Ordinal);
                    if (!isP && !isE) continue;

                    double[] table = isP ? _macPCoreFreqsGhz : _macECoreFreqsGhz;
                    if (table.Length == 0) continue;

                    int stateCount = IOReportStateGetCount(item);
                    var activeResidencies = new List<long>(stateCount);
                    for (int s = 0; s < stateCount; s++)
                    {
                        string sname = ReadCfStr(IOReportStateGetNameForIndex(item, s));
                        if (sname is "IDLE" or "DOWN" or "OFF") continue;
                        activeResidencies.Add(Math.Max(0L, IOReportStateGetResidency(item, s)));
                    }

                    if (activeResidencies.Count == 0) continue;
                    int offset = Math.Max(0, table.Length - activeResidencies.Count);
                    double coreWeighted = 0, coreRes = 0;
                    for (int idx = 0; idx < activeResidencies.Count; idx++)
                    {
                        long r = activeResidencies[idx];
                        if (r <= 0) continue;
                        double ghz = table[Math.Min(table.Length - 1, offset + idx)];
                        coreWeighted += ghz * r;
                        coreRes += r;
                    }
                    if (coreRes <= 0) continue;

                    allWeightedSum += coreWeighted;
                    allResidencySum += coreRes;
                    if (isP)
                    {
                        pWeightedSum += coreWeighted;
                        pResidencySum += coreRes;
                    }
                }

                if (pResidencySum > 0)
                    _cachedMacCpuFreqGhz = Math.Round(pWeightedSum / pResidencySum, 2);
                else if (allResidencySum > 0)
                    _cachedMacCpuFreqGhz = Math.Round(allWeightedSum / allResidencySum, 2);
            }
            finally
            {
                if (delta != IntPtr.Zero) CFRelease(delta);
                if (currentSample != IntPtr.Zero) CFRelease(currentSample);
            }
        }
        catch { }

        return _cachedMacCpuFreqGhz;
    }

    private static void EnsureMacDvfsTables()
    {
        if (_macDvfsProbed) return;
        _macDvfsProbed = true;

        string outText = RunCommand("/usr/sbin/ioreg", ["-r", "-d", "1", "-w", "0", "-c", "AppleARMIODevice"]);
        if (string.IsNullOrWhiteSpace(outText)) return;

        _macPCoreFreqsGhz = ParseDvfsFreqsGhz(outText, "voltage-states5-sram");
        _macECoreFreqsGhz = ParseDvfsFreqsGhz(outText, "voltage-states1-sram");
    }

    private static double[] ParseDvfsFreqsGhz(string ioregText, string keyName)
    {
        var match = Regex.Match(ioregText, $@"""{Regex.Escape(keyName)}""\s*=\s*<([0-9a-fA-F]+)>");
        if (!match.Success) return [];

        string hex = match.Groups[1].Value;
        int pairs = hex.Length / 16;
        if (pairs <= 0) return [];

        var freqs = new double[pairs];
        for (int i = 0; i < pairs; i++)
        {
            uint hz = uint.Parse(hex.Substring(i * 8 * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                    | (uint.Parse(hex.Substring(i * 8 * 2 + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) << 8)
                    | (uint.Parse(hex.Substring(i * 8 * 2 + 4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) << 16)
                    | (uint.Parse(hex.Substring(i * 8 * 2 + 6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) << 24);
            freqs[i] = hz / 1_000_000_000.0;
        }
        return freqs;
    }

    private static (int? CpuTempC, int? GpuTempC) SampleMacTempsThrottled(long nowMs)
    {
        if (_lastMacGpuTempSampleMs != 0 && nowMs - _lastMacGpuTempSampleMs < 2000)
            return (_cachedMacCpuTempC, _cachedMacGpuTempC);
        _lastMacGpuTempSampleMs = nowMs;

        IntPtr client = IntPtr.Zero;
        IntPtr kPage = IntPtr.Zero, kUsage = IntPtr.Zero;
        IntPtr vPage = IntPtr.Zero, vUsage = IntPtr.Zero;
        IntPtr matching = IntPtr.Zero, services = IntPtr.Zero, prodKey = IntPtr.Zero;
        try
        {
            client = IOHIDEventSystemClientCreate(IntPtr.Zero);
            if (client == IntPtr.Zero) return (_cachedMacCpuTempC, _cachedMacGpuTempC);

            kPage = CreateCfStr("PrimaryUsagePage");
            kUsage = CreateCfStr("PrimaryUsage");
            int pageVal = 0xFF00;
            int usageVal = 5;
            vPage = CFNumberCreate(IntPtr.Zero, 3 /* kCFNumberSInt32Type */, ref pageVal);
            vUsage = CFNumberCreate(IntPtr.Zero, 3 /* kCFNumberSInt32Type */, ref usageVal);

            IntPtr[] keys = [kPage, kUsage];
            IntPtr[] vals = [vPage, vUsage];
            matching = CFDictionaryCreate(IntPtr.Zero, keys, vals, 2, IntPtr.Zero, IntPtr.Zero);
            IOHIDEventSystemClientSetMatching(client, matching);

            services = IOHIDEventSystemClientCopyServices(client);
            if (services == IntPtr.Zero) return (_cachedMacCpuTempC, _cachedMacGpuTempC);

            prodKey = CreateCfStr("Product");
            long count = CFArrayGetCount(services);
            double cpuSum = 0; int cpuCount = 0;
            double gpuSum = 0; int gpuCount = 0;
            double socSum = 0; int socCount = 0;

            for (long i = 0; i < count; i++)
            {
                IntPtr svc = CFArrayGetValueAtIndex(services, i);
                if (svc == IntPtr.Zero) continue;

                IntPtr propName = IOHIDServiceClientCopyProperty(svc, prodKey);
                string name;
                try { name = ReadCfStr(propName); }
                finally { if (propName != IntPtr.Zero) CFRelease(propName); }

                if (string.IsNullOrEmpty(name)) continue;

                IntPtr ev = IOHIDServiceClientCopyEvent(svc, 15 /* kIOHIDEventTypeTemperature */, 0, 0);
                if (ev == IntPtr.Zero) continue;
                double temp;
                try { temp = IOHIDEventGetFloatValue(ev, 15u << 16); }
                finally { CFRelease(ev); }

                if (double.IsNaN(temp) || temp <= 5.0 || temp >= 130.0) continue;

                string lower = name.ToLowerInvariant();
                if (lower.Contains("gpu", StringComparison.Ordinal) || Regex.IsMatch(lower, @"\btp\d+g\b"))
                {
                    gpuSum += temp;
                    gpuCount++;
                }
                else if (lower.Contains("pacc", StringComparison.Ordinal)
                      || lower.Contains("eacc", StringComparison.Ordinal)
                      || lower.Contains("cpu", StringComparison.Ordinal)
                      || Regex.IsMatch(lower, @"\btp\d+c\b"))
                {
                    cpuSum += temp;
                    cpuCount++;
                }
                else if (lower.Contains("tdie", StringComparison.Ordinal) || lower.Contains("soc", StringComparison.Ordinal))
                {
                    socSum += temp;
                    socCount++;
                }
            }

            if (cpuCount > 0)
                _cachedMacCpuTempC = (int)Math.Round(cpuSum / cpuCount);
            else if (socCount > 0)
                _cachedMacCpuTempC = (int)Math.Round(socSum / socCount);

            if (gpuCount > 0)
                _cachedMacGpuTempC = (int)Math.Round(gpuSum / gpuCount);
            else if (socCount > 0)
                _cachedMacGpuTempC = (int)Math.Round(socSum / socCount);
        }
        catch { }
        finally
        {
            if (prodKey != IntPtr.Zero) CFRelease(prodKey);
            if (services != IntPtr.Zero) CFRelease(services);
            if (matching != IntPtr.Zero) CFRelease(matching);
            if (vPage != IntPtr.Zero) CFRelease(vPage);
            if (vUsage != IntPtr.Zero) CFRelease(vUsage);
            if (kPage != IntPtr.Zero) CFRelease(kPage);
            if (kUsage != IntPtr.Zero) CFRelease(kUsage);
            if (client != IntPtr.Zero) CFRelease(client);
        }
        return (_cachedMacCpuTempC, _cachedMacGpuTempC);
    }

    private static IntPtr CreateCfStr(string s)
        => CFStringCreateWithCString(IntPtr.Zero, s ?? string.Empty, 0x08000100 /* kCFStringEncodingUTF8 */);

    private static string ReadCfStr(IntPtr cfStr)
    {
        if (cfStr == IntPtr.Zero) return "";
        byte[] buf = new byte[256];
        return CFStringGetCString(cfStr, buf, buf.Length, 0x08000100)
            ? System.Text.Encoding.UTF8.GetString(buf, 0, Array.IndexOf(buf, (byte)0) is int idx and >= 0 ? idx : buf.Length)
            : "";
    }

    private static (double RamPct, double UsedGb, double TotalGb) SampleMemory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);
        double totalGb = mem.ullTotalPhys / Gb;
        double usedGb = (mem.ullTotalPhys > mem.ullAvailPhys ? mem.ullTotalPhys - mem.ullAvailPhys : 0) / Gb;
        double pct = mem.ullTotalPhys > 0 ? Math.Clamp(usedGb * 100.0 / totalGb, 0, 100) : 0;
        return (pct, usedGb, totalGb);
    }

    private static (double RamPct, double UsedGb, double TotalGb) SampleMacMemory()
    {
        if (TrySampleMacMemoryNative(out double usedGb, out double totalGb))
        {
            double pct = totalGb > 0 ? Math.Clamp(usedGb * 100.0 / totalGb, 0, 100) : 0;
            return (pct, usedGb, totalGb);
        }
        return SampleMacMemoryViaVmStat();
    }

    private static bool TrySampleMacMemoryNative(out double usedGb, out double totalGb)
    {
        usedGb = 0;
        totalGb = 0;
        try
        {
            if (_macTotalMemBytes <= 0)
            {
                nint len8 = sizeof(long);
                if (sysctlbyname("hw.memsize", out long totalBytes, ref len8, IntPtr.Zero, 0) == 0 && totalBytes > 0)
                    _macTotalMemBytes = totalBytes;
            }
            if (_macPageSize <= 0)
            {
                nint len4 = sizeof(int);
                if (sysctlbyname("hw.pagesize", out int ps, ref len4, IntPtr.Zero, 0) == 0 && ps > 0)
                    _macPageSize = ps;
            }
            if (_macTotalMemBytes <= 0)
                return false;

            int pageSize = _macPageSize > 0 ? _macPageSize : Environment.SystemPageSize;
            uint[] vm = new uint[104]; // sizeof(vm_statistics64) == 416 bytes
            int count = vm.Length;
            const int HOST_VM_INFO64 = 4;
            if (host_statistics64(mach_host_self(), HOST_VM_INFO64, vm, ref count) != 0 || count < 36)
                return false;

            // 与 macOS 活动监视器一致：App(internal - purgeable) + Wired(wire) + Compressed(compressor)
            long wire = vm[3];
            long purgeable = vm[22];
            long compressor = vm[32];
            long internalPages = vm[35];

            long appPages = Math.Max(0L, internalPages - purgeable);
            long usedPages = appPages + wire + compressor;
            if (usedPages <= 0)
            {
                long free = vm[0];
                long inactive = vm[2];
                long totalPages = _macTotalMemBytes / Math.Max(1, pageSize);
                usedPages = Math.Max(0L, totalPages - free - inactive);
            }

            totalGb = _macTotalMemBytes / Gb;
            usedGb = usedPages * (double)pageSize / Gb;
            return totalGb > 0;
        }
        catch
        {
            return false;
        }
    }

    private static (double RamPct, double UsedGb, double TotalGb) SampleMacMemoryViaVmStat()
    {
        try
        {
            string stat = RunCommand("/usr/bin/vm_stat", []);
            if (string.IsNullOrWhiteSpace(stat)) return (0, 0, 0);

            double pageSize = 16384;
            var sizeMatch = Regex.Match(stat, @"page size of (\d+) bytes", RegexOptions.IgnoreCase);
            if (sizeMatch.Success && long.TryParse(sizeMatch.Groups[1].Value, out long ps) && ps > 0)
                pageSize = ps;

            long active = ParseVmCount(stat, "Pages active:");
            long wired = ParseVmCount(stat, "Pages wired down:");
            long compressed = ParseVmCount(stat, "Pages occupied by compressor:");
            long free = ParseVmCount(stat, "Pages free:");
            long inactive = ParseVmCount(stat, "Pages inactive:");
            long speculative = ParseVmCount(stat, "Pages speculative:");

            double totalBytes = ParseDouble(RunCommand("/usr/sbin/sysctl", ["-n", "hw.memsize"])) ?? 0;
            double totalPages = totalBytes > 0 ? totalBytes / pageSize : 0;
            double usedPages = active + wired + compressed;
            if (usedPages <= 0)
                usedPages = Math.Max(0, totalPages - free - inactive - speculative);

            double totalGb = totalBytes / Gb;
            double usedGb = usedPages * pageSize / Gb;
            double pct = totalGb > 0 ? Math.Clamp(usedGb * 100.0 / totalGb, 0, 100) : 0;
            return (pct, usedGb, totalGb);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern uint mach_host_self();
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int host_statistics(uint hostPriv, int flavor, [Out] uint[] hostInfoOut, ref int hostInfoOutCnt);
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int host_statistics64(uint hostPriv, int flavor, [Out] uint[] hostInfoOut, ref int hostInfoOutCnt);
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int sysctlbyname([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out long oldp, ref nint oldlenp, IntPtr newp, nint newlen);
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int sysctlbyname([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out int oldp, ref nint oldlenp, IntPtr newp, nint newlen);

    private const string CfLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string IoKitLib = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string IoReportLib = "/usr/lib/libIOReport.dylib";

    [DllImport(CfLib)] private static extern IntPtr CFStringCreateWithCString(IntPtr alloc, [MarshalAs(UnmanagedType.LPUTF8Str)] string cStr, uint encoding);
    [DllImport(CfLib)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFStringGetCString(IntPtr theString, [Out] byte[] buffer, long bufferSize, uint encoding);
    [DllImport(CfLib)] private static extern IntPtr CFNumberCreate(IntPtr allocator, int theType, ref int valuePtr);
    [DllImport(CfLib)] private static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, long numValues, IntPtr keyCallBacks, IntPtr valueCallBacks);
    [DllImport(CfLib)] private static extern IntPtr CFDictionaryGetValue(IntPtr theDict, IntPtr key);
    [DllImport(CfLib)] private static extern long CFArrayGetCount(IntPtr theArray);
    [DllImport(CfLib)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr theArray, long idx);
    [DllImport(CfLib)] private static extern void CFRelease(IntPtr cf);

    [DllImport(IoKitLib)] private static extern IntPtr IOHIDEventSystemClientCreate(IntPtr allocator);
    [DllImport(IoKitLib)] private static extern int IOHIDEventSystemClientSetMatching(IntPtr client, IntPtr match);
    [DllImport(IoKitLib)] private static extern IntPtr IOHIDEventSystemClientCopyServices(IntPtr client);
    [DllImport(IoKitLib)] private static extern IntPtr IOHIDServiceClientCopyProperty(IntPtr service, IntPtr property);
    [DllImport(IoKitLib)] private static extern IntPtr IOHIDServiceClientCopyEvent(IntPtr service, long type, int options, long timeout);
    [DllImport(IoKitLib)] private static extern double IOHIDEventGetFloatValue(IntPtr @event, uint field);

    [DllImport(IoReportLib)] private static extern IntPtr IOReportCopyChannelsInGroup(IntPtr group, IntPtr subGroup, ulong a, ulong b, ulong c);
    [DllImport(IoReportLib)] private static extern IntPtr IOReportCreateSubscription(IntPtr allocator, IntPtr desiredChannels, out IntPtr subbedChannels, ulong channelId, IntPtr options);
    [DllImport(IoReportLib)] private static extern IntPtr IOReportCreateSamples(IntPtr sub, IntPtr subbedChannels, IntPtr options);
    [DllImport(IoReportLib)] private static extern IntPtr IOReportCreateSamplesDelta(IntPtr a, IntPtr b, IntPtr options);
    [DllImport(IoReportLib)] private static extern IntPtr IOReportChannelGetChannelName(IntPtr channel);
    [DllImport(IoReportLib)] private static extern int IOReportStateGetCount(IntPtr channel);
    [DllImport(IoReportLib)] private static extern IntPtr IOReportStateGetNameForIndex(IntPtr channel, int index);
    [DllImport(IoReportLib)] private static extern long IOReportStateGetResidency(IntPtr channel, int index);
}
