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
    private static bool TryReadWinIfCounters64(out ulong rx, out ulong tx)
    {
        rx = 0;
        tx = 0;
        const int MibIfRow2Size = 1352;
        const int OffsetType = 1128;
        const int OffsetFlags = 1152;
        const int OffsetOperStatus = 1156;
        const int OffsetInOctets = 1208;
        const int OffsetOutOctets = 1280;

        if (GetIfTable2(out IntPtr tablePtr) != 0 || tablePtr == IntPtr.Zero)
            return false;

        try
        {
            int count = Marshal.ReadInt32(tablePtr);
            IntPtr basePtr = tablePtr + 8;
            for (int i = 0; i < count && i < 1024; i++)
            {
                IntPtr row = basePtr + i * MibIfRow2Size;
                uint ifType = unchecked((uint)Marshal.ReadInt32(row, OffsetType));
                byte flags = Marshal.ReadByte(row, OffsetFlags);
                int operStatus = Marshal.ReadInt32(row, OffsetOperStatus);
                if (operStatus != 1 /* IfOperStatusUp */ || ifType == 24 /* Loopback */ || ifType == 131 /* Tunnel */)
                    continue;
                if ((flags & 0x01 /* HardwareInterface */) == 0)
                    continue;

                rx += unchecked((ulong)Marshal.ReadInt64(row, OffsetInOctets));
                tx += unchecked((ulong)Marshal.ReadInt64(row, OffsetOutOctets));
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            FreeMibTable(tablePtr);
        }
    }

    private static (ulong Rx, ulong Tx) ReadWinIfCounters32()
    {
        uint size = 0;
        GetIfTable(IntPtr.Zero, ref size, false);
        if (size == 0 || size > 16 * 1024 * 1024) return (0, 0);

        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetIfTable(buf, ref size, false) != 0) return (0, 0);
            int count = Marshal.ReadInt32(buf);
            int stride = Marshal.SizeOf<MIB_IFROW>();
            ulong rx = 0, tx = 0;
            for (int i = 0; i < count && i < 512; i++)
            {
                var row = Marshal.PtrToStructure<MIB_IFROW>(buf + 4 + i * stride);
                if (row.dwType == 24 /* MIB_IF_TYPE_LOOPBACK */) continue;
                rx += row.dwInOctets;
                tx += row.dwOutOctets;
            }
            return (rx, tx);
        }
        catch
        {
            return (0, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void EnsureBaseCpuFreq()
    {
        if (_baseCpuGhz > 0 || !OperatingSystem.IsWindows()) return;
        IntPtr hKey = IntPtr.Zero;
        try
        {
            if (RegOpenKeyExW(HKeyLocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", 0, 0x00020019, out hKey) != 0)
                return;
            uint size = 4;
            byte[] buf = new byte[4];
            if (RegQueryValueExW(hKey, "~MHz", IntPtr.Zero, out uint type, buf, ref size) == 0 && type == 4 && size >= 4)
            {
                int mhz = BitConverter.ToInt32(buf, 0);
                if (mhz > 0)
                    _baseCpuGhz = Math.Round(mhz / 1000.0, 2);
            }
        }
        catch { }
        finally
        {
            if (hKey != IntPtr.Zero)
                RegCloseKey(hKey);
        }
    }

    private static void EnsurePdhCounters(MetricScope scope)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (!_pdhQueryOpened)
            {
                _pdhQueryOpened = true;
                if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) != 0 || _pdhQuery == IntPtr.Zero)
                {
                    _pdhQuery = IntPtr.Zero;
                    return;
                }
            }
            if (_pdhQuery == IntPtr.Zero) return;

            bool addedAny = false;
            if (scope.HasFlag(MetricScope.CpuFreq) && !_pdhAddedFlags.HasFlag(MetricScope.CpuFreq))
            {
                _pdhAddedFlags |= MetricScope.CpuFreq;
                PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _pdhCpuPerf);
                addedAny = true;
            }
            if (scope.HasFlag(MetricScope.DiskActive) && !_pdhAddedFlags.HasFlag(MetricScope.DiskActive))
            {
                _pdhAddedFlags |= MetricScope.DiskActive;
                PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\% Disk Time", IntPtr.Zero, out _pdhDiskTime);
                addedAny = true;
            }
            if (scope.HasFlag(MetricScope.Gpu) && !_pdhAddedFlags.HasFlag(MetricScope.Gpu))
            {
                _pdhAddedFlags |= MetricScope.Gpu;
                PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _pdhGpu3d);
                addedAny = true;
            }
            if (scope.HasFlag(MetricScope.Vram) && !_pdhAddedFlags.HasFlag(MetricScope.Vram))
            {
                _pdhAddedFlags |= MetricScope.Vram;
                PdhAddEnglishCounterW(_pdhQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _pdhGpuVram);
                PdhAddEnglishCounterW(_pdhQuery, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out _pdhGpuSharedVram);
                addedAny = true;
            }

            if (addedAny)
            {
                PdhCollectQueryData(_pdhQuery);
                _pdhPrimed = false;
            }
        }
        catch
        {
            _pdhQuery = IntPtr.Zero;
        }
    }

    private static double? ReadPdhDouble(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        try
        {
            if (PdhGetFormattedCounterValue(counter, 0x00000200, out _, out var val) == 0 && val.CStatus <= 1)
                return val.DoubleValue;
        }
        catch { }
        return null;
    }

    private static readonly Regex LuidRegex = new(@"luid_0x[0-9a-fA-F]+_0x[0-9a-fA-F]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static Dictionary<string, double> SumPdhByLuid(IntPtr counter)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (counter == IntPtr.Zero) return map;
        try
        {
            uint bufSize = 0, itemCount = 0;
            uint st = PdhGetFormattedCounterArrayW(counter, 0x00000200, ref bufSize, ref itemCount, IntPtr.Zero);
            if (st != 0x800007D2 || bufSize == 0 || itemCount == 0 || itemCount > 1024)
                return map;

            IntPtr mem = Marshal.AllocHGlobal((int)bufSize);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, 0x00000200, ref bufSize, ref itemCount, mem) != 0)
                    return map;
                int stride = Marshal.SizeOf<PdhFmtCounterValueItem>();
                for (int i = 0; i < itemCount; i++)
                {
                    var item = Marshal.PtrToStructure<PdhFmtCounterValueItem>(mem + i * stride);
                    if (item.Value.CStatus > 1 || item.Value.DoubleValue < 0)
                        continue;

                    string inst = Marshal.PtrToStringUni(item.Name) ?? "";
                    var m = LuidRegex.Match(inst);
                    string key = m.Success ? m.Value.ToLowerInvariant() : "__default__";
                    map[key] = map.TryGetValue(key, out double cur) ? cur + item.Value.DoubleValue : item.Value.DoubleValue;
                }
                return map;
            }
            finally
            {
                Marshal.FreeHGlobal(mem);
            }
        }
        catch
        {
            return map;
        }
    }

    /// <summary>按 LUID 隔离选择主显卡：默认优先独显；混合本独显空闲而集显高负载时切换为活跃显卡。</summary>
    public static (double? GpuPct, double? VramUsedGb, double? VramTotalGb, string? GpuName) SelectPrimaryGpuByLuid(
        IReadOnlyDictionary<string, double> gpu3dByLuid,
        IReadOnlyDictionary<string, double> dedicatedVramByLuid,
        IReadOnlyDictionary<string, double> sharedVramByLuid,
        IReadOnlyList<GpuAdapterInfo> adapters)
    {
        if (adapters.Count == 0)
        {
            string? fallbackKey = dedicatedVramByLuid
                .OrderByDescending(kv => kv.Value)
                .Select(kv => kv.Key)
                .FirstOrDefault()
                ?? gpu3dByLuid.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();

            if (fallbackKey == null)
                return (null, null, null, null);

            double? fGpu = gpu3dByLuid.TryGetValue(fallbackKey, out double g) ? Math.Clamp(g, 0, 100) : null;
            double? fVram = dedicatedVramByLuid.TryGetValue(fallbackKey, out double dv) && dv > 0 ? dv / Gb : null;
            return (fGpu, fVram, null, null);
        }

        GpuAdapterInfo selected = adapters[0];
        if (adapters.Count > 1)
        {
            double selectedGpu = gpu3dByLuid.TryGetValue(selected.LuidKey, out double g0) ? g0 : 0;
            if (selectedGpu < 1.0)
            {
                var busyAlt = adapters
                    .Skip(1)
                    .Select(a => (Adapter: a, Load: gpu3dByLuid.TryGetValue(a.LuidKey, out double g) ? g : 0))
                    .Where(x => x.Load >= 5.0)
                    .OrderByDescending(x => x.Load)
                    .FirstOrDefault();
                if (busyAlt.Adapter != null)
                    selected = busyAlt.Adapter;
            }
        }

        double? gpuPct = gpu3dByLuid.TryGetValue(selected.LuidKey, out double load)
            ? Math.Clamp(load, 0, 100)
            : (gpu3dByLuid.Count > 0 ? 0.0 : null);

        double? vramUsed = null;
        double? vramTotal = null;
        bool hasDed = dedicatedVramByLuid.TryGetValue(selected.LuidKey, out double dedBytes);
        bool hasShared = sharedVramByLuid.TryGetValue(selected.LuidKey, out double shBytes);

        if (selected.IsDiscrete || selected.DedicatedVramGb >= 0.5)
        {
            if (hasDed) vramUsed = Math.Max(0, dedBytes / Gb);
            if (selected.DedicatedVramGb > 0.05) vramTotal = selected.DedicatedVramGb;
        }
        else
        {
            double dedGb = hasDed ? dedBytes / Gb : 0;
            if (dedGb >= 0.05 && selected.DedicatedVramGb >= 0.1)
            {
                vramUsed = dedGb;
                vramTotal = selected.DedicatedVramGb;
            }
            else if (hasShared)
            {
                vramUsed = Math.Max(0, shBytes / Gb);
                if (selected.SharedMemGb > 0.1) vramTotal = selected.SharedMemGb;
            }
        }

        return (gpuPct, vramUsed, vramTotal, selected.Name);
    }

    private static void EnsureDxgiAdapters()
    {
        if (_dxgiProbed) return;
        _dxgiProbed = true;
        if (!OperatingSystem.IsWindows()) return;

        IntPtr factory = IntPtr.Zero;
        try
        {
            Guid iidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iidFactory1, out factory) != 0 || factory == IntPtr.Zero)
                return;

            var found = new List<GpuAdapterInfo>();
            var enumAdapters1 = GetComMethod<DxgiEnumAdapters1>(factory, 12);

            for (uint i = 0; i < 16; i++)
            {
                if (enumAdapters1(factory, i, out IntPtr adapter) != 0 || adapter == IntPtr.Zero)
                    break;
                try
                {
                    var getDesc1 = GetComMethod<DxgiGetDesc1>(adapter, 10);
                    if (getDesc1(adapter, out var desc) != 0)
                        continue;
                    if ((desc.Flags & 2u /* DXGI_ADAPTER_FLAG_SOFTWARE */) != 0 || desc.VendorId == 0x1414)
                        continue;

                    string name = (desc.Description ?? "").Trim();
                    double dedGb = desc.DedicatedVideoMemory / Gb;
                    double sharedGb = desc.SharedSystemMemory / Gb;
                    bool isDiscrete = ClassifyDiscreteGpu(name, desc.VendorId, dedGb);
                    string luid = $"luid_0x{unchecked((uint)desc.AdapterLuidHighPart):x8}_0x{desc.AdapterLuidLowPart:x8}";
                    found.Add(new GpuAdapterInfo(name, luid, desc.VendorId, dedGb, sharedGb, isDiscrete));
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }

            _dxgiAdapters = found
                .OrderByDescending(a => a.IsDiscrete)
                .ThenByDescending(a => a.DedicatedVramGb)
                .ToList();
        }
        catch
        {
            _dxgiAdapters = [];
        }
        finally
        {
            if (factory != IntPtr.Zero)
                Marshal.Release(factory);
        }
    }

    private static bool ClassifyDiscreteGpu(string name, uint vendorId, double dedicatedVramGb)
    {
        bool looksIntegrated = name.Contains("UHD Graphics", StringComparison.OrdinalIgnoreCase)
            || name.Contains("HD Graphics", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Iris", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Vega", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Integrated", StringComparison.OrdinalIgnoreCase);
        bool looksDiscrete = name.Contains("RTX", StringComparison.OrdinalIgnoreCase)
            || name.Contains("GTX", StringComparison.OrdinalIgnoreCase)
            || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Quadro", StringComparison.OrdinalIgnoreCase)
            || name.Contains("RX ", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Arc A", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Arc B", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon Pro", StringComparison.OrdinalIgnoreCase);

        if (looksDiscrete) return true;
        if (looksIntegrated) return false;
        if (vendorId == 0x10DE) return true;
        return dedicatedVramGb >= 1.5;
    }

    private static TDelegate GetComMethod<TDelegate>(IntPtr comPtr, int slot) where TDelegate : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(comPtr);
        IntPtr fn = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<TDelegate>(fn);
    }

    private static void EnsureNvml()
    {
        if (_nvmlProbed) return;
        _nvmlProbed = true;
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            IntPtr lib = IntPtr.Zero;
            if (!NativeLibrary.TryLoad("nvml.dll", out lib))
            {
                string alt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "NVSMI", "nvml.dll");
                if (File.Exists(alt))
                    NativeLibrary.TryLoad(alt, out lib);
            }
            if (lib == IntPtr.Zero) return;

            if (!NativeLibrary.TryGetExport(lib, "nvmlInit_v2", out IntPtr pInit)) return;
            var init = Marshal.GetDelegateForFunctionPointer<NvmlInit>(pInit);
            if (init() != 0) return;

            if (!NativeLibrary.TryGetExport(lib, "nvmlDeviceGetHandleByIndex_v2", out IntPtr pGet)) return;
            var getDev = Marshal.GetDelegateForFunctionPointer<NvmlGetDevice>(pGet);
            if (getDev(0, out _nvmlDevice) != 0 || _nvmlDevice == IntPtr.Zero) return;

            if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetUtilizationRates", out IntPtr pUtil))
                _nvmlGetUtil = Marshal.GetDelegateForFunctionPointer<NvmlGetUtil>(pUtil);
            if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetTemperature", out IntPtr pTemp))
                _nvmlGetTemp = Marshal.GetDelegateForFunctionPointer<NvmlGetTemp>(pTemp);
            if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetMemoryInfo", out IntPtr pMem))
                _nvmlGetMem = Marshal.GetDelegateForFunctionPointer<NvmlGetMem>(pMem);

            _nvmlOk = _nvmlGetUtil != null || _nvmlGetTemp != null || _nvmlGetMem != null;
        }
        catch
        {
            _nvmlOk = false;
        }
    }

    private static readonly IntPtr HKeyLocalMachine = new(unchecked((int)0x80000002));

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetDevice(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetUtil(IntPtr device, out NvmlUtilization util);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetTemp(IntPtr device, uint sensorType, out uint temp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetMem(IntPtr device, out NvmlMemory memory);

    [StructLayout(LayoutKind.Sequential)] private struct NvmlUtilization { public uint Gpu; public uint Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItem
    {
        public IntPtr Name;
        public PdhFmtCounterValue Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength; public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MIB_IFROW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string wszName;
        public uint dwIndex;
        public uint dwType;
        public uint dwMtu;
        public uint dwSpeed;
        public uint dwPhysAddrLen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] bPhysAddr;
        public uint dwAdminStatus;
        public uint dwOperStatus;
        public uint dwLastChange;
        public uint dwInOctets;
        public uint dwInUcastPkts;
        public uint dwInNUcastPkts;
        public uint dwInDiscards;
        public uint dwInErrors;
        public uint dwInUnknownProtos;
        public uint dwOutOctets;
        public uint dwOutUcastPkts;
        public uint dwOutNUcastPkts;
        public uint dwOutDiscards;
        public uint dwOutErrors;
        public uint dwOutQLen;
        public uint dwDescrLen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public byte[] bDescr;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DxgiEnumAdapters1(IntPtr factory, uint adapter, out IntPtr ppAdapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DxgiGetDesc1(IntPtr adapter, out DxgiAdapterDesc1 desc);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint AdapterLuidLowPart;
        public int AdapterLuidHighPart;
        public uint Flags;
    }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
    [DllImport("iphlpapi.dll")] private static extern int GetIfTable2(out IntPtr table);
    [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(IntPtr table);
    [DllImport("iphlpapi.dll")] private static extern uint GetIfTable(IntPtr pIfTable, ref uint pdwSize, bool bOrder);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int RegOpenKeyExW(IntPtr hKey, string lpSubKey, uint ulOptions, uint samDesired, out IntPtr phkResult);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int RegQueryValueExW(IntPtr hKey, string lpValueName, IntPtr lpReserved, out uint lpType, [Out] byte[]? lpData, ref uint lpcbData);
    [DllImport("advapi32.dll")] private static extern int RegCloseKey(IntPtr hKey);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr itemBuffer);
}
