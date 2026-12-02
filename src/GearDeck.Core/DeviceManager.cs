using HidSharp;
using GearDeck.Core.Models;
using GearDeck.Core.Providers;
using GearDeck.Core.Services;

namespace GearDeck.Core;

/// <summary>聚合所有品牌提供器并行轮询电量与参数调节，监听 USB/HID 热插拔实时刷新，并将双模有线充电与 2.4G 端自动归一。</summary>
public sealed class DeviceManager : IDisposable
{
    private readonly List<IPeripheralProvider> _providers;
    private readonly Dictionary<string, PeripheralDevice> _lastKnown = new();
    private readonly Dictionary<IPeripheralProvider, List<PeripheralDevice>> _lastRawByProvider = new();
    private readonly Dictionary<string, string> _activeTransportRouting = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _hidLock = new(1, 1);
    private readonly SemaphoreSlim _scanConcurrency = new(4, 4);
    private Timer? _timer;
    private Timer? _hotplugDebounceTimer;
    private bool _hotplugSubscribed;
    private int _pendingHotplugRefresh;
    private bool _disposed;
    private readonly object _gate = new();
    private int _running;

    public event Action<IReadOnlyList<PeripheralDevice>>? DevicesUpdated;
    public event Action? ScanCompleted;

    /// <summary>最近一次扫描完成（ScanCompleted 触发）的 UTC 时间，用于按需防抖刷新。</summary>
    public DateTimeOffset LastScanCompletedUtc { get; private set; } = DateTimeOffset.MinValue;

    public DeviceManager(IEnumerable<IPeripheralProvider> providers)
    {
        _providers = providers.ToList();
    }

    public void Start(int intervalSeconds = 30)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _timer?.Dispose();
            _timer = new Timer(_ => _ = RefreshAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(Math.Max(5, intervalSeconds)));
            if (!_hotplugSubscribed)
            {
                try
                {
                    DeviceList.Local.Changed += OnHidDeviceListChanged;
                    _hotplugSubscribed = true;
                }
                catch (Exception ex)
                {
                    Diag.Log($"HID 热插拔监听订阅失败: {ex.Message}");
                }
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            _hotplugDebounceTimer?.Dispose();
            _hotplugDebounceTimer = null;
            if (_hotplugSubscribed)
            {
                try { DeviceList.Local.Changed -= OnHidDeviceListChanged; } catch { }
                _hotplugSubscribed = false;
            }
        }
    }

    private void OnHidDeviceListChanged(object? sender, DeviceListChangedEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _hotplugDebounceTimer ??= new Timer(_ => _ = RefreshAsync(isHotplug: true), null, Timeout.Infinite, Timeout.Infinite);
            _hotplugDebounceTimer.Change(750, Timeout.Infinite);
        }
    }

    public string ResolveActiveDeviceId(string deviceId)
    {
        lock (_gate)
        {
            return _activeTransportRouting.TryGetValue(deviceId, out string? activeId) && !string.IsNullOrWhiteSpace(activeId)
                ? activeId
                : deviceId;
        }
    }

    /// <summary>距上次扫描完成超过 minAge 时才触发一次后台刷新，供任务栏分组点击等场景按需调用。</summary>
    public void RequestRefreshIfStale(TimeSpan minAge)
    {
        if (DateTimeOffset.UtcNow - LastScanCompletedUtc >= minAge)
            _ = RefreshAsync();
    }

    public Task RefreshAsync(bool bypassCoexistenceGuard = false, bool isHotplug = false)
    {
        if (!bypassCoexistenceGuard && ExternalConfiguratorGuard.IsBackgroundYieldActive(out string? yieldReason))
        {
            bool hasCached = false;
            lock (_gate)
            {
                if (_lastKnown.Count > 0)
                {
                    Diag.Log($"[Coexistence] 跳过本轮后台 HID 轮询: {yieldReason}");
                    LastScanCompletedUtc = DateTimeOffset.UtcNow;
                    hasCached = true;
                }
            }
            if (hasCached)
            {
                ScanCompleted?.Invoke();
                return Task.CompletedTask;
            }
        }

        if (_disposed || Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            if (isHotplug && !_disposed)
                Interlocked.Exchange(ref _pendingHotplugRefresh, 1);
            return Task.CompletedTask;
        }

        return Task.Run(async () =>
        {
            bool acquired = false;
            try
            {
                try
                {
                    acquired = await _hidLock.WaitAsync(TimeSpan.FromSeconds(8));
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                if (!acquired || _disposed) return;

                if (Diag.VerboseEnabled)
                {
                    foreach (var line in Diag.DumpHidInventory())
                        Diag.Log(line);
                }

                // 单轮扫描复用一次系统 HID 列表快照，避免 20 个 Provider 重复穿透底层设备树；总超时 6 秒
                Task<bool> ScanWithSnapshotAsync()
                {
                    using (GearDeck.Core.Hid.HidSafe.BeginScanSnapshot())
                    {
                        var providerTasks = _providers.Select(async p =>
                        {
                            bool slotTaken = false;
                            try
                            {
                                await _scanConcurrency.WaitAsync().ConfigureAwait(false);
                                slotTaken = true;
                                var items = await Task.Run(() => p.Enumerate()).ConfigureAwait(false);
                                Diag.Verbose($"{p.Name}: {items.Count} 台");
                                return (Provider: p, Succeeded: true, Items: (IReadOnlyList<PeripheralDevice>)items);
                            }
                            catch (ObjectDisposedException)
                            {
                                return (Provider: p, Succeeded: false, Items: (IReadOnlyList<PeripheralDevice>)Array.Empty<PeripheralDevice>());
                            }
                            catch (Exception ex)
                            {
                                Diag.Log($"{p.Name} 扫描异常: {ex.Message}");
                                return (Provider: p, Succeeded: false, Items: (IReadOnlyList<PeripheralDevice>)Array.Empty<PeripheralDevice>());
                            }
                            finally
                            {
                                if (slotTaken)
                                {
                                    try { _scanConcurrency.Release(); } catch (ObjectDisposedException) { }
                                }
                            }
                        }).ToArray();
                        return WaitAllAsync(providerTasks);
                    }
                }

                Task<(IPeripheralProvider Provider, bool Succeeded, IReadOnlyList<PeripheralDevice> Items)>[]? tasks = null;
                async Task<bool> WaitAllAsync(Task<(IPeripheralProvider Provider, bool Succeeded, IReadOnlyList<PeripheralDevice> Items)>[] providerTasks)
                {
                    tasks = providerTasks;
                    var allTasks = Task.WhenAll(providerTasks);
                    return await Task.WhenAny(allTasks, Task.Delay(TimeSpan.FromSeconds(6))) == allTasks;
                }

                bool allDone = await ScanWithSnapshotAsync().ConfigureAwait(false);
                if (!allDone)
                    Diag.Log("部分设备提供器扫描超过 6s 超时，已先汇总已完成项");

                List<PeripheralDevice> list;
                lock (_gate)
                {
                    if (_disposed) return;
                    if (tasks != null)
                    {
                        foreach (var t in tasks)
                        {
                            if (t.IsCompletedSuccessfully && t.Result.Succeeded)
                                _lastRawByProvider[t.Result.Provider] = t.Result.Items.ToList();
                        }
                    }

                    var allRaw = _lastRawByProvider.Values.SelectMany(x => x).ToList();
                    var unified = DeviceUnifier.Unify(allRaw);
                    ApplyWirelessSleepGuard(unified.Devices);
                    ReceiverModelRegistry.ApplyAndLearn(unified.Devices);

                    _lastKnown.Clear();
                    foreach (var s in unified.Devices)
                        _lastKnown[s.Id] = s;

                    _activeTransportRouting.Clear();
                    foreach (var kv in unified.ActiveTransportRouting)
                        _activeTransportRouting[kv.Key] = kv.Value;

                    list = _lastKnown.Values.OrderBy(d => d.Kind).ThenBy(d => d.Name).ToList();
                    LastScanCompletedUtc = DateTimeOffset.UtcNow;
                }

                if (!_disposed)
                {
                    DevicesUpdated?.Invoke(list);
                    ScanCompleted?.Invoke();
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                Diag.Log($"扫描汇总异常: {ex.Message}");
            }
            finally
            {
                if (acquired)
                {
                    try { _hidLock.Release(); } catch (ObjectDisposedException) { }
                }
                Interlocked.Exchange(ref _running, 0);
                if (!_disposed && Interlocked.Exchange(ref _pendingHotplugRefresh, 0) == 1)
                    _ = RefreshAsync(bypassCoexistenceGuard: false, isHotplug: false);
            }
        });
    }

    public async Task<DeviceTuningCapabilities> QueryCapabilitiesAsync(string deviceId)
    {
        if (_disposed)
        {
            return new DeviceTuningCapabilities
            {
                DeviceId = deviceId,
                IsOnline = false,
                StatusMessage = "设备管理器已关闭。",
            };
        }

        string effectiveId = ResolveActiveDeviceId(deviceId);
        var provider = _providers.OfType<ITunablePeripheralProvider>().FirstOrDefault(p => p.CanHandleDevice(effectiveId));
        if (provider == null && !string.Equals(effectiveId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            effectiveId = deviceId;
            provider = _providers.OfType<ITunablePeripheralProvider>().FirstOrDefault(p => p.CanHandleDevice(deviceId));
        }

        if (provider == null)
        {
            return new DeviceTuningCapabilities
            {
                DeviceId = deviceId,
                IsOnline = true,
                StatusMessage = "当前品牌/型号仅支持电量监控，硬件参数协议尚未开放。",
            };
        }

        bool acquired = false;
        try
        {
            await _hidLock.WaitAsync();
            acquired = true;
            if (_disposed)
                return new DeviceTuningCapabilities { DeviceId = deviceId, IsOnline = false, StatusMessage = "设备管理器已关闭。" };
            var caps = await Task.Run(() => provider.QueryCapabilities(effectiveId));
            if (!caps.IsOnline && !string.Equals(effectiveId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                var fallbackProvider = _providers.OfType<ITunablePeripheralProvider>().FirstOrDefault(p => p.CanHandleDevice(deviceId));
                if (fallbackProvider != null)
                {
                    var fallbackCaps = await Task.Run(() => fallbackProvider.QueryCapabilities(deviceId));
                    if (fallbackCaps.IsOnline)
                    {
                        fallbackCaps.DeviceId = deviceId;
                        return fallbackCaps;
                    }
                }
            }
            caps.DeviceId = deviceId;
            return caps;
        }
        catch (ObjectDisposedException)
        {
            return new DeviceTuningCapabilities { DeviceId = deviceId, IsOnline = false, StatusMessage = "设备管理器已关闭。" };
        }
        catch (Exception ex)
        {
            Diag.Log($"QueryCapabilities 异常 {deviceId}: {ex.Message}");
            return new DeviceTuningCapabilities
            {
                DeviceId = deviceId,
                IsOnline = false,
                StatusMessage = $"读取参数异常: {ex.Message}",
            };
        }
        finally
        {
            if (acquired)
            {
                try { _hidLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public async Task<DeviceTuningResult> ApplySettingsAsync(string deviceId, DeviceTuningUpdate update)
    {
        if (_disposed)
            return new DeviceTuningResult(false, "设备管理器已关闭。");

        string effectiveId = ResolveActiveDeviceId(deviceId);
        var provider = _providers.OfType<ITunablePeripheralProvider>().FirstOrDefault(p => p.CanHandleDevice(effectiveId));
        if (provider == null && !string.Equals(effectiveId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            effectiveId = deviceId;
            provider = _providers.OfType<ITunablePeripheralProvider>().FirstOrDefault(p => p.CanHandleDevice(deviceId));
        }

        if (provider == null)
            return new DeviceTuningResult(false, "该设备暂不支持写入硬件参数。");

        bool acquired = false;
        try
        {
            await _hidLock.WaitAsync();
            acquired = true;
            if (_disposed)
                return new DeviceTuningResult(false, "设备管理器已关闭。");
            var res = await Task.Run(() => provider.ApplySettings(effectiveId, update));
            if (!res.Success && !string.Equals(effectiveId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                var fallbackProvider = _providers.OfType<ITunablePeripheralProvider>().FirstOrDefault(p => p.CanHandleDevice(deviceId));
                if (fallbackProvider != null)
                {
                    var fallbackRes = await Task.Run(() => fallbackProvider.ApplySettings(deviceId, update));
                    if (fallbackRes.Success)
                    {
                        if (fallbackRes.Capabilities != null)
                            fallbackRes.Capabilities.DeviceId = deviceId;
                        return fallbackRes;
                    }
                }
            }
            if (res.Capabilities != null)
                res.Capabilities.DeviceId = deviceId;
            return res;
        }
        catch (ObjectDisposedException)
        {
            return new DeviceTuningResult(false, "设备管理器已关闭。");
        }
        catch (Exception ex)
        {
            Diag.Log($"ApplySettings 异常 {deviceId}: {ex.Message}");
            return new DeviceTuningResult(false, $"写入硬件失败: {ex.Message}");
        }
        finally
        {
            if (acquired)
            {
                try { _hidLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public async Task<KeyboardStudioCapabilities> QueryKeyboardStudioCapabilitiesAsync(
        string deviceId,
        PeripheralDevice? knownDevice = null)
    {
        var baseCaps = await QueryCapabilitiesAsync(deviceId);
        bool isLeobog = deviceId.StartsWith("leobog:", StringComparison.OrdinalIgnoreCase);
        var layout = KeyboardLayoutCatalog.ResolveDefaultLayout(knownDevice);

        KeyboardMagneticCapabilities? magCaps = null;
        if (!_disposed)
        {
            string effectiveId = ResolveActiveDeviceId(deviceId);
            var magProvider = _providers.OfType<IKeyboardMagneticProvider>().FirstOrDefault(p => p.CanHandleDevice(effectiveId))
                ?? _providers.OfType<IKeyboardMagneticProvider>().FirstOrDefault(p => p.CanHandleDevice(deviceId));
            if (magProvider != null)
            {
                bool acquired = false;
                try
                {
                    await _hidLock.WaitAsync();
                    acquired = true;
                    if (!_disposed)
                    {
                        string targetId = magProvider.CanHandleDevice(effectiveId) ? effectiveId : deviceId;
                        magCaps = await Task.Run(() => magProvider.QueryMagneticCapabilities(targetId));
                    }
                }
                catch { }
                finally
                {
                    if (acquired)
                    {
                        try { _hidLock.Release(); } catch (ObjectDisposedException) { }
                    }
                }
            }
        }

        if (magCaps == null && KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(knownDevice))
        {
            magCaps = new KeyboardMagneticCapabilities
            {
                SupportsMagneticSwitches = true,
                SupportsPerKeyActuation = true,
                SupportsPerKeyRapidTrigger = true,
                SupportsGroupRt = true,
                SupportsIndependentPressReleaseRt = true,
                SupportsContinuousRt = true,
                SupportsDeadzone = true,
                SupportsSocd = true,
                TechName = "Hall Effect / Rapid Trigger",
                Notes = "已识别为磁轴键盘，可编排全球/成组/单键 RT 与 SOCD 方案并导出分享（暂未开放直写时可作本地预设与跨机备份）。",
            };
        }

        return new KeyboardStudioCapabilities
        {
            DeviceId = deviceId,
            IsOnline = baseCaps.IsOnline || isLeobog,
            IsLeobog = isLeobog,
            RecommendedLayoutId = layout.LayoutId,
            BaseCapabilities = baseCaps,
            Magnetic = magCaps,
        };
    }

    public async Task<DeviceTuningResult> ApplyMagneticRtProfileAsync(
        string deviceId,
        MagneticRtProfile profile,
        KeyboardLayoutDescriptor layout)
    {
        if (_disposed)
            return new DeviceTuningResult(false, "设备管理器已关闭。");

        string effectiveId = ResolveActiveDeviceId(deviceId);
        var magProvider = _providers.OfType<IKeyboardMagneticProvider>().FirstOrDefault(p => p.CanHandleDevice(effectiveId))
            ?? _providers.OfType<IKeyboardMagneticProvider>().FirstOrDefault(p => p.CanHandleDevice(deviceId));
        if (magProvider == null)
            return new DeviceTuningResult(false, "当前键盘为标准机械/客制化轴体或暂未开放磁轴硬件协议，方案已保存为本地预设与训练参考。");

        string targetId = magProvider.CanHandleDevice(effectiveId) ? effectiveId : deviceId;
        bool acquired = false;
        try
        {
            await _hidLock.WaitAsync();
            acquired = true;
            if (_disposed)
                return new DeviceTuningResult(false, "设备管理器已关闭。");
            var res = await Task.Run(() => magProvider.ApplyMagneticProfile(targetId, profile, layout));
            if (res.Capabilities != null)
                res.Capabilities.DeviceId = deviceId;
            return res;
        }
        catch (Exception ex)
        {
            Diag.Log($"ApplyMagneticRtProfile 异常 {deviceId}: {ex.Message}");
            return new DeviceTuningResult(false, $"写入磁轴配置失败: {ex.Message}");
        }
        finally
        {
            if (acquired)
            {
                try { _hidLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public IReadOnlyList<PeripheralDevice> LastSnapshot()
    {
        lock (_gate)
            return _lastKnown.Values.OrderBy(d => d.Kind).ThenBy(d => d.Name).ToList();
    }

    /// <summary>
    /// 通用无线休眠守卫：凡明确标注为无线传输（2.4G / Omni / Wireless / Bluetooth）且非充电中、
    /// 未读取到任何电量（主电量/双耳/充电盒均为空）的已连接接收器设备，统一标记 IsSleeping = true。
    /// </summary>
    public static void ApplyWirelessSleepGuard(IEnumerable<PeripheralDevice> devices)
    {
        foreach (var d in devices)
        {
            if (d.IsSleeping || !d.Connected)
                continue;
            if (string.Equals(d.Provider, SinowealthProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (d.BatteryPercent.HasValue || d.LeftEarPercent.HasValue || d.RightEarPercent.HasValue || d.CaseBatteryPercent.HasValue)
                continue;
            if (d.State is BatteryState.Charging or BatteryState.FullyCharged)
                continue;
            if (IsWirelessOnlyTransport(d.Transport))
                d.IsSleeping = true;
        }
    }

    private static bool IsWirelessOnlyTransport(string? transport)
    {
        if (string.IsNullOrWhiteSpace(transport))
            return false;
        string t = transport.Trim();
        if (t.Contains("2.4G", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("Omni", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t, "BT", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        _hidLock.Dispose();
        _scanConcurrency.Dispose();
    }
}
