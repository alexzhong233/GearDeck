using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using GearDeck.Core;
using GearDeck.Core.Models;
using GearDeck.Core.Services;

namespace GearDeck.Desktop.Services;

public sealed record RunningWindowProcess(string ProcessName, string WindowTitle);

/// <summary>
/// 前台游戏 / 进程 / 独占全屏监测与按鼠标独立切换配置文件引擎。
/// Windows 使用 GetForegroundWindow + FullscreenWindowClassifier；macOS 使用 osascript 获取前台应用。
/// </summary>
public sealed class GameProfileAutoService : IDisposable
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint StillActive = 259;
    private const uint MonitorDefaultToNearest = 2;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;

    private static readonly HashSet<string> IgnoredPickerProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "GearDeck.App.exe", "GearDeck.Desktop", "GearDeck.Widget.exe", "TextInputHost.exe",
        "SearchHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "explorer.exe", "ApplicationFrameHost.exe", "Finder", "Dock",
    };

    private static readonly IReadOnlyDictionary<string, string> EmptyTargets = new Dictionary<string, string>();
    private readonly SemaphoreSlim _applyLock = new(1, 1);
    private readonly object _awakeLock = new();
    private readonly ConcurrentDictionary<string, string> _lastAppliedByDevice = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _lastOutcomeByDevice = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (int? OnboardSlot, bool? WasHostMode, MouseHardwarePreset? Preset, bool SwitchedViaOnboardSlot)> _preEntrySnapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _preEntryMagneticByDevice = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _lastAwakeMouseIds = new(StringComparer.OrdinalIgnoreCase);
    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    private Timer? _timer;
    private int _ticking;
    private volatile bool _disposed;
    private int _configuredIntervalMs = 1000;
    private int _currentTimerMs = 1000;
    private WinEventDelegate? _fgHookProc;
    private IntPtr _fgHook;

    private IntPtr _cachedFgHwnd;
    private uint _cachedFgPid;
    private string _cachedFgExe = "";
    private string _cachedFgProc = "";

    private string _lastReportedKey = "";
    private string _lastReportedLabel = "";
    private string _lastReportedFgProc = "";
    private bool _lastReportedFullscreen;

    private string? _pendingRuleKey;
    private long _pendingSinceMs;
    private GameProfileResolution? _pendingResolution;
    private GameProfileResolution? _lastResolution;
    private long _lastRollbackRetryMs;
    private int _rollbackRetryCount;

    private IntPtr _latchedHwnd;
    private uint _latchedPid;
    private string _latchedProcName = "";
    private List<string> _latchedRuleProcs = [];
    private GameProfileResolution? _latchedResolution;

    public string LastForegroundProcess { get; private set; } = "";
    public string LastForegroundExePath { get; private set; } = "";
    public string LastForegroundTitle { get; private set; } = "";
    public bool LastIsFullscreen { get; private set; }
    public string ActiveRuleKey { get; private set; } = "";
    public string ActiveRuleLabel { get; private set; } = "未匹配（保持当前鼠标配置）";
    public ActiveSwitchReason ActiveReason { get; private set; } = ActiveSwitchReason.None;
    public IReadOnlyDictionary<string, string> LastOutcomeByDevice => _lastOutcomeByDevice;

    public event Action? StatusChanged;

    public void Start()
    {
        App.Devices.DevicesUpdated += OnDevicesUpdated;
        _configuredIntervalMs = Math.Clamp(App.Settings?.Current.GameAutoPollIntervalMs ?? 1000, 250, 5000);
        int initialMs = OperatingSystem.IsWindows() ? Math.Max(_configuredIntervalMs, 4000) : _configuredIntervalMs;
        _currentTimerMs = initialMs;
        _timer ??= new Timer(_ => _ = PollAsync(force: false), null, 1200, initialMs);

        if (OperatingSystem.IsWindows() && _fgHook == IntPtr.Zero)
        {
            try
            {
                _fgHookProc = OnForegroundWinEvent;
                _fgHook = SetWinEventHook(0x0003 /* EVENT_SYSTEM_FOREGROUND */, 0x0003, IntPtr.Zero, _fgHookProc, 0, 0, 0x0002 /* WINEVENT_SKIPOWNPROCESS */);
            }
            catch { }
        }
    }

    public void UpdatePollInterval(int intervalMs)
    {
        if (_disposed) return;
        _configuredIntervalMs = Math.Clamp(intervalMs, 250, 5000);
        UpdateAdaptiveTimerCadence();
    }

    private void OnForegroundWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed) return;
        var settings = App.Settings?.Current;
        if (settings == null || !settings.AutoSwitchEnabled) return;
        if (!settings.EnableExclusiveFullscreenFallback && !settings.GameRules.Any(r => r.Enabled) && _latchedResolution == null && _preEntrySnapshots.Count == 0)
            return;

        AdjustTimerCadence(_configuredIntervalMs);
        _ = Task.Run(() => PollAsync(force: false));
    }

    private void UpdateAdaptiveTimerCadence()
    {
        var settings = App.Settings?.Current;
        bool activeWork = _pendingRuleKey != null || _latchedResolution != null || _preEntrySnapshots.Count > 0;
        int targetMs;
        if (settings == null || !settings.AutoSwitchEnabled ||
            (!settings.EnableExclusiveFullscreenFallback && !settings.GameRules.Any(r => r.Enabled) && !activeWork))
        {
            targetMs = 5000;
        }
        else if (activeWork)
        {
            targetMs = _configuredIntervalMs;
        }
        else
        {
            targetMs = OperatingSystem.IsWindows() ? Math.Max(_configuredIntervalMs, 4000) : _configuredIntervalMs;
        }
        AdjustTimerCadence(targetMs);
    }

    private void AdjustTimerCadence(int targetMs)
    {
        if (_disposed || _timer == null || targetMs == _currentTimerMs) return;
        _currentTimerMs = targetMs;
        try { _timer.Change(targetMs, targetMs); } catch { }
    }

    private void NotifyStatusIfChanged()
    {
        if (string.Equals(_lastReportedKey, ActiveRuleKey, StringComparison.Ordinal) &&
            string.Equals(_lastReportedLabel, ActiveRuleLabel, StringComparison.Ordinal) &&
            string.Equals(_lastReportedFgProc, LastForegroundProcess, StringComparison.Ordinal) &&
            _lastReportedFullscreen == LastIsFullscreen)
            return;

        _lastReportedKey = ActiveRuleKey;
        _lastReportedLabel = ActiveRuleLabel;
        _lastReportedFgProc = LastForegroundProcess;
        _lastReportedFullscreen = LastIsFullscreen;
        StatusChanged?.Invoke();
    }

    public void ClearAppliedCache() => _lastAppliedByDevice.Clear();

    public async Task ForceReevaluateAsync()
    {
        _lastAppliedByDevice.Clear();
        _pendingRuleKey = null;
        _latchedResolution = null;
        _latchedHwnd = IntPtr.Zero;
        _latchedPid = 0;
        _rollbackRetryCount = 0;
        await PollAsync(force: true);
    }

    public Task ApplyRuleManuallyAsync(GameAutoRule rule)
    {
        rule.ProcessNames ??= [];
        rule.PerMouseTargets ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        rule.PerKeyboardMagneticTargets ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var res = new GameProfileResolution(
            ActiveSwitchReason.ProcessRule,
            $"rule:{rule.Id}",
            rule.Name,
            rule.PerMouseTargets,
            rule.PerKeyboardMagneticTargets);
        return ApplyResolutionAsync(res, forceAll: true, IntPtr.Zero, 0, rule.ProcessNames.FirstOrDefault() ?? "", rule.ProcessNames);
    }

    private void OnDevicesUpdated(IReadOnlyList<PeripheralDevice> devices)
    {
        if (_disposed) return;
        var currentAwake = devices
            .Where(d => d.Kind is DeviceKind.Mouse or DeviceKind.Controller && d.Connected && !d.IsSleeping)
            .Select(d => d.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<string> newlyWoken;
        lock (_awakeLock)
        {
            newlyWoken = currentAwake.Where(id => !_lastAwakeMouseIds.Contains(id)).ToList();
            _lastAwakeMouseIds.Clear();
            foreach (string id in currentAwake)
                _lastAwakeMouseIds.Add(id);
        }

        if (newlyWoken.Count > 0)
        {
            foreach (string id in newlyWoken)
                _lastAppliedByDevice.TryRemove(id, out _);

            if (App.Settings.Current.AutoSwitchEnabled &&
                _lastResolution is { Reason: not ActiveSwitchReason.None } res)
            {
                _ = Task.Run(() => ApplyResolutionAsync(res, forceAll: false, IntPtr.Zero, 0, "", []));
            }
        }
    }

    private async Task PollAsync(bool force)
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            var settings = App.Settings.Current;
            if (!force && !settings.AutoSwitchEnabled)
            {
                if (ActiveRuleKey != "" || ActiveRuleLabel != "自动切换已暂停" || ActiveReason != ActiveSwitchReason.None || _latchedResolution != null)
                {
                    ActiveRuleKey = "";
                    ActiveRuleLabel = "自动切换已暂停";
                    ActiveReason = ActiveSwitchReason.None;
                    _latchedResolution = null;
                    NotifyStatusIfChanged();
                }
                AdjustTimerCadence(5000);
                return;
            }

            bool hasEnabledRules = settings.GameRules.Any(r => r.Enabled);
            if (!force && !hasEnabledRules && !settings.EnableExclusiveFullscreenFallback && _latchedResolution == null && _preEntrySnapshots.Count == 0)
            {
                AdjustTimerCadence(5000);
                return;
            }

            var (hwnd, pid, procName, exePath, title, isFs, isSelf) = InspectForeground(settings.EnableExclusiveFullscreenFallback);
            if (!isSelf)
            {
                LastForegroundProcess = procName;
                LastForegroundExePath = exePath;
                LastForegroundTitle = title;
                LastIsFullscreen = isFs;
            }

            if (!settings.AutoSwitchEnabled)
            {
                ActiveRuleKey = "";
                ActiveRuleLabel = "自动切换已暂停";
                ActiveReason = ActiveSwitchReason.None;
                _latchedResolution = null;
                NotifyStatusIfChanged();
                AdjustTimerCadence(5000);
                return;
            }

            if (!settings.EnableExclusiveFullscreenFallback &&
                _latchedResolution?.Reason == ActiveSwitchReason.ExclusiveFullscreen)
            {
                _latchedResolution = null;
                _latchedHwnd = IntPtr.Zero;
                _latchedPid = 0;
            }

            bool latchedDiedWhileSelf = isSelf && _latchedResolution != null && !IsLatchedSessionStillAlive();
            bool pendingRollbackRetryWhileSelf = isSelf && _preEntrySnapshots.Count > 0 && ActiveReason == ActiveSwitchReason.DesktopDefault;
            if (latchedDiedWhileSelf)
            {
                LastIsFullscreen = false;
                LastForegroundProcess = "";
                LastForegroundExePath = "";
                LastForegroundTitle = "";
            }
            if (isSelf && !force && !latchedDiedWhileSelf && !pendingRollbackRetryWhileSelf)
                return;

            if (!force && ExternalConfiguratorGuard.IsBackgroundYieldActive(out var yieldReason))
            {
                ActiveRuleLabel = yieldReason ?? "已自动让位给官方驱动";
                NotifyStatusIfChanged();
                return;
            }

            var candidate = GameProfileRuleMatcher.Resolve(
                new GameProfileMatchContext(LastForegroundProcess, LastForegroundTitle, LastIsFullscreen),
                settings.GameRules,
                settings.FullscreenFallbackTargets,
                settings.EnableExclusiveFullscreenFallback,
                settings.EnableExclusiveFullscreenFallback ? settings.DesktopDefaultTargets : EmptyTargets,
                settings.EnableExclusiveFullscreenFallback ? settings.RestoreDesktopTargetsOnExit : true);

            bool latchedAlive = IsLatchedSessionStillAlive();
            var resolution = GameProfileRuleMatcher.ApplyExitRetention(
                candidate,
                _latchedResolution,
                settings.KeepProfileUntilWindowExits,
                latchedAlive);

            bool isHoldingWhileUnfocused = ReferenceEquals(resolution, _latchedResolution)
                && candidate.Reason != resolution.Reason
                && _latchedResolution != null;

            string displayLabel = isHoldingWhileUnfocused && !string.IsNullOrEmpty(_latchedProcName)
                ? $"{resolution.RuleLabel}（{_latchedProcName} 窗口未退出 · 保持中）"
                : resolution.RuleLabel;

            if (resolution.RuleKey != candidate.RuleKey && resolution.RuleKey == _latchedResolution?.RuleKey)
                resolution = resolution with { RuleLabel = displayLabel };

            if (force)
            {
                List<string> rProcs = FindMatchingRuleProcesses(settings.GameRules, LastForegroundProcess);
                await ApplyResolutionAsync(resolution, forceAll: true, hwnd, pid, LastForegroundProcess, rProcs);
                return;
            }

            if (resolution.RuleKey == ActiveRuleKey)
            {
                if (resolution.Reason is ActiveSwitchReason.ProcessRule or ActiveSwitchReason.ExclusiveFullscreen
                    && !isHoldingWhileUnfocused && hwnd != IntPtr.Zero && pid != 0)
                {
                    _latchedHwnd = hwnd;
                    _latchedPid = pid;
                    if (!string.IsNullOrWhiteSpace(LastForegroundProcess))
                        _latchedProcName = LastForegroundProcess;
                }

                if (!string.Equals(ActiveRuleLabel, displayLabel, StringComparison.Ordinal))
                    ActiveRuleLabel = displayLabel;

                _pendingRuleKey = null;

                if (resolution.Reason == ActiveSwitchReason.DesktopDefault
                    && _preEntrySnapshots.Count > 0
                    && _rollbackRetryCount < 6
                    && Environment.TickCount64 - _lastRollbackRetryMs >= 2500)
                {
                    _rollbackRetryCount++;
                    _lastRollbackRetryMs = Environment.TickCount64;
                    await ApplyResolutionAsync(resolution, forceAll: false, hwnd, pid, LastForegroundProcess, []);
                    if (_preEntrySnapshots.Count == 0)
                        _rollbackRetryCount = 0;
                    return;
                }

                NotifyStatusIfChanged();
                return;
            }

            long now = Environment.TickCount64;
            if (!string.Equals(_pendingRuleKey, resolution.RuleKey, StringComparison.Ordinal))
            {
                _pendingRuleKey = resolution.RuleKey;
                _pendingSinceMs = now;
                _pendingResolution = resolution;
                return;
            }

            int requiredDebounceMs = resolution.Reason switch
            {
                ActiveSwitchReason.ProcessRule => 300,
                ActiveSwitchReason.ExclusiveFullscreen => 600,
                ActiveSwitchReason.DesktopDefault when settings.KeepProfileUntilWindowExits => 500,
                _ => 1500,
            };
            if (now - _pendingSinceMs >= requiredDebounceMs && _pendingResolution != null)
            {
                var toApply = _pendingResolution;
                _pendingRuleKey = null;
                List<string> rProcs = toApply.Reason == ActiveSwitchReason.ProcessRule
                    ? FindMatchingRuleProcesses(settings.GameRules, LastForegroundProcess)
                    : [];
                await ApplyResolutionAsync(toApply, forceAll: false, hwnd, pid, LastForegroundProcess, rProcs);
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"GameProfileAutoService 异常: {ex.Message}");
        }
        finally
        {
            UpdateAdaptiveTimerCadence();
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    private async Task ApplyResolutionAsync(
        GameProfileResolution resolution,
        bool forceAll,
        IntPtr hwnd,
        uint pid,
        string procName,
        List<string> ruleProcs)
    {
        await _applyLock.WaitAsync();
        try
        {
            _lastResolution = resolution;
            ActiveRuleKey = resolution.RuleKey;
            ActiveReason = resolution.Reason;
            ActiveRuleLabel = string.IsNullOrWhiteSpace(resolution.RuleLabel)
                ? "未匹配（保持当前鼠标配置）"
                : resolution.RuleLabel;

            if (resolution.Reason is ActiveSwitchReason.ProcessRule or ActiveSwitchReason.ExclusiveFullscreen)
            {
                _latchedResolution = resolution;
                _rollbackRetryCount = 0;
                if (hwnd != IntPtr.Zero) _latchedHwnd = hwnd;
                if (pid != 0) _latchedPid = pid;
                if (!string.IsNullOrWhiteSpace(procName)) _latchedProcName = procName;
                if (ruleProcs.Count > 0) _latchedRuleProcs = [.. ruleProcs];
            }
            else
            {
                _latchedResolution = null;
                _latchedHwnd = IntPtr.Zero;
                _latchedPid = 0;
                _latchedProcName = "";
                _latchedRuleProcs = [];
            }

            var targets = resolution.PerMouseTargets ?? EmptyTargets;
            var magTargets = resolution.PerKeyboardMagneticTargets ?? EmptyTargets;
            bool hasDesktopRollbackWork = resolution.Reason == ActiveSwitchReason.DesktopDefault &&
                                          (_preEntrySnapshots.Count > 0 || _preEntryMagneticByDevice.Count > 0);
            if (resolution.Reason == ActiveSwitchReason.None || (targets.Count == 0 && magTargets.Count == 0 && !hasDesktopRollbackWork))
            {
                StatusChanged?.Invoke();
                return;
            }

            var mouseMap = (App.LastDevices ?? [])
                .Where(d => d != null && !string.IsNullOrWhiteSpace(d.Id) && d.Kind is DeviceKind.Mouse or DeviceKind.Controller && d.Connected)
                .GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var presetMap = (App.Settings.Current.Presets ?? [])
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id))
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var switchedNotifications = new List<(string DeviceName, string TargetLabel)>();

            if (resolution.Reason == ActiveSwitchReason.DesktopDefault)
            {
                if (!App.Settings.Current.EnableExclusiveFullscreenFallback && _preEntrySnapshots.Count == 0)
                {
                    StatusChanged?.Invoke();
                    return;
                }

                var targetDeviceIds = targets.Keys
                    .Union(_preEntrySnapshots.Keys, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (string deviceId in targetDeviceIds)
                {
                    if (!mouseMap.TryGetValue(deviceId, out var dev)) continue;
                    targets.TryGetValue(deviceId, out var rawTarget);
                    var parsed = GameProfileRuleMatcher.ParseTarget(rawTarget);

                    if (parsed.KeepCurrent)
                    {
                        _preEntrySnapshots.TryRemove(deviceId, out _);
                        continue;
                    }

                    if (dev.IsSleeping)
                    {
                        _lastOutcomeByDevice[deviceId] = $"{DateTime.Now:HH:mm:ss} 休眠中已跳过（唤醒后恢复）";
                        continue;
                    }

                    DeviceTuningUpdate? update = null;
                    string desc = "";

                    if (string.IsNullOrWhiteSpace(rawTarget) || parsed.RestorePrevious)
                    {
                        if (!_preEntrySnapshots.TryGetValue(deviceId, out var snap))
                            continue;

                        if (snap.SwitchedViaOnboardSlot && snap.OnboardSlot is { } prevSlot)
                        {
                            update = new DeviceTuningUpdate { ActiveOnboardProfile = prevSlot };
                            desc = $"开启前板载槽位 {prevSlot + 1}";
                        }
                        else if (snap.Preset != null)
                        {
                            update = snap.Preset.ToUpdate();
                            if (snap.WasHostMode == true)
                                update.SetHostMode = true;
                            desc = "开启前配置";
                        }
                        else if (snap.OnboardSlot is { } fallbackSlot)
                        {
                            update = new DeviceTuningUpdate { ActiveOnboardProfile = fallbackSlot };
                            desc = $"开启前板载槽位 {fallbackSlot + 1}";
                        }
                    }
                    else if (parsed.OnboardSlot is { } slot)
                    {
                        update = new DeviceTuningUpdate { ActiveOnboardProfile = slot };
                        desc = $"板载配置 {slot + 1}";
                    }
                    else if (parsed.PresetId is { } pidKey && presetMap.TryGetValue(pidKey, out var preset))
                    {
                        update = preset.ToUpdate();
                        desc = $"预设「{preset.Name}」";
                    }

                    if (update == null)
                    {
                        _preEntrySnapshots.TryRemove(deviceId, out _);
                        continue;
                    }

                    var result = await App.Devices.ApplySettingsAsync(deviceId, update);
                    if (result.Success && (result.Capabilities == null || result.Capabilities.IsOnline))
                    {
                        _preEntrySnapshots.TryRemove(deviceId, out _);
                        _lastAppliedByDevice.TryRemove(deviceId, out _);
                        _lastOutcomeByDevice[deviceId] = $"{DateTime.Now:HH:mm:ss} 已恢复 → {desc}";
                        switchedNotifications.Add((dev.Name, desc));
                    }
                    else
                    {
                        _lastOutcomeByDevice[deviceId] = $"{DateTime.Now:HH:mm:ss} 未响应/休眠，已跳过 ({result.Message})";
                    }

                    Diag.Log($"[GameSwitchRollback] rule={resolution.RuleLabel} dev={deviceId} ok={result.Success} msg={result.Message}");
                }
            }
            else
            {
                foreach (var (deviceId, rawTarget) in targets)
                {
                    if (!mouseMap.TryGetValue(deviceId, out var dev)) continue;
                    var parsed = GameProfileRuleMatcher.ParseTarget(rawTarget);
                    if (parsed.IsEmpty) continue;

                    if (dev.IsSleeping)
                    {
                        _lastOutcomeByDevice[deviceId] = $"{DateTime.Now:HH:mm:ss} 休眠中已跳过（唤醒后自动切换）";
                        continue;
                    }

                    if (!forceAll &&
                        _lastAppliedByDevice.TryGetValue(deviceId, out var prevTarget) &&
                        string.Equals(prevTarget, rawTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    DeviceTuningUpdate? update = null;
                    string desc = rawTarget;
                    if (parsed.OnboardSlot is { } slot)
                    {
                        update = new DeviceTuningUpdate { ActiveOnboardProfile = slot };
                        desc = $"板载配置 {slot + 1}";
                    }
                    else if (parsed.PresetId is { } pidKey && presetMap.TryGetValue(pidKey, out var preset))
                    {
                        update = preset.ToUpdate();
                        desc = $"预设「{preset.Name}」";
                    }

                    if (update == null) continue;

                    if (!_preEntrySnapshots.ContainsKey(deviceId))
                    {
                        try
                        {
                            var curCaps = await App.Devices.QueryCapabilitiesAsync(deviceId);
                            if (!curCaps.IsOnline)
                            {
                                await Task.Delay(150);
                                curCaps = await App.Devices.QueryCapabilitiesAsync(deviceId);
                            }

                            if (curCaps.IsOnline)
                            {
                                int? onboardSlot = curCaps.OnboardProfileCount > 0 ? curCaps.ActiveOnboardProfile : null;
                                bool? wasHostMode = curCaps.SupportsHostModeSwitch ? curCaps.IsHostMode : null;
                                bool inOnboardMode = !curCaps.SupportsHostModeSwitch || !curCaps.IsHostMode;
                                bool switchedViaSlot = parsed.OnboardSlot.HasValue && curCaps.OnboardProfileCount > 0 && inOnboardMode;
                                var snapPreset = MouseHardwarePreset.CaptureFrom("开启前快照", deviceId, dev.Name, curCaps);
                                _preEntrySnapshots[deviceId] = (onboardSlot, wasHostMode, snapPreset, switchedViaSlot);
                            }
                            else if (parsed.OnboardSlot.HasValue &&
                                     App.Settings.Current.DeviceOnboardManifests.TryGetValue(deviceId, out var manifest) &&
                                     manifest.SlotCount > 0)
                            {
                                int fallbackSlot = Math.Clamp(manifest.ActiveSlot, 0, manifest.SlotCount - 1);
                                _preEntrySnapshots[deviceId] = (fallbackSlot, null, null, true);
                            }
                        }
                        catch { }
                    }

                    var result = await App.Devices.ApplySettingsAsync(deviceId, update);
                    if (result.Success && (result.Capabilities == null || result.Capabilities.IsOnline))
                    {
                        _lastAppliedByDevice[deviceId] = rawTarget;
                        _lastOutcomeByDevice[deviceId] = $"{DateTime.Now:HH:mm:ss} 已切换 → {desc}";
                        switchedNotifications.Add((dev.Name, desc));
                    }
                    else
                    {
                        _lastOutcomeByDevice[deviceId] = $"{DateTime.Now:HH:mm:ss} 未响应/休眠，已跳过 ({result.Message})";
                    }

                    Diag.Log($"[GameSwitch] rule={resolution.RuleLabel} dev={deviceId} target={rawTarget} ok={result.Success} msg={result.Message}");
                }
            }

            if (resolution.Reason == ActiveSwitchReason.DesktopDefault && _preEntrySnapshots.Count == 0)
                _rollbackRetryCount = 0;

            await ApplyKeyboardMagneticTargetsAsync(resolution.Reason, magTargets, switchedNotifications);

            if (switchedNotifications.Count > 0)
                NativeNotificationService.NotifyProfileSwitch(resolution.RuleLabel, switchedNotifications);

            StatusChanged?.Invoke();
        }
        finally
        {
            _applyLock.Release();
        }
    }

    private async Task ApplyKeyboardMagneticTargetsAsync(
        ActiveSwitchReason reason,
        IReadOnlyDictionary<string, string> magTargets,
        List<(string DeviceName, string TargetLabel)> switchedNotifications)
    {
        var settings = App.Settings.Current;
        var kbMap = (App.LastDevices ?? [])
            .Where(d => d != null && !string.IsNullOrWhiteSpace(d.Id) && d.Kind == DeviceKind.Keyboard && d.Connected && !d.IsSleeping)
            .GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (reason == ActiveSwitchReason.DesktopDefault)
        {
            foreach (string kbId in _preEntryMagneticByDevice.Keys.ToList())
            {
                if (!_preEntryMagneticByDevice.TryRemove(kbId, out string? prevProfileId))
                    continue;
                if (!kbMap.TryGetValue(kbId, out var kb))
                    continue;
                var prevProfile = settings.MagneticProfiles.FirstOrDefault(p => string.Equals(p.Id, prevProfileId, StringComparison.OrdinalIgnoreCase));
                if (prevProfile == null) continue;

                var layout = settings.PreferredKeyboardLayoutByDevice.TryGetValue(kbId, out string? lid)
                    ? KeyboardLayoutCatalog.GetById(lid)
                    : KeyboardLayoutCatalog.ResolveDefaultLayout(kb);
                var res = await App.Devices.ApplyMagneticRtProfileAsync(kbId, prevProfile, layout);
                if (res.Success)
                {
                    settings.ActiveMagneticProfileByDevice[kbId] = prevProfile.Id;
                    switchedNotifications.Add((kb.Name, $"磁轴恢复「{prevProfile.Name}」"));
                }
            }
            return;
        }

        foreach (var (kbId, profileId) in magTargets)
        {
            if (string.IsNullOrWhiteSpace(profileId) || !kbMap.TryGetValue(kbId, out var kb))
                continue;
            var profile = settings.MagneticProfiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            if (profile == null) continue;

            if (!_preEntryMagneticByDevice.ContainsKey(kbId)
                && settings.ActiveMagneticProfileByDevice.TryGetValue(kbId, out string? existingId)
                && !string.IsNullOrWhiteSpace(existingId))
            {
                _preEntryMagneticByDevice[kbId] = existingId;
            }

            var layout = settings.PreferredKeyboardLayoutByDevice.TryGetValue(kbId, out string? lid)
                ? KeyboardLayoutCatalog.GetById(lid)
                : KeyboardLayoutCatalog.ResolveDefaultLayout(kb);
            var res = await App.Devices.ApplyMagneticRtProfileAsync(kbId, profile, layout);
            if (res.Success)
            {
                settings.ActiveMagneticProfileByDevice[kbId] = profile.Id;
                _lastOutcomeByDevice[kbId] = $"{DateTime.Now:HH:mm:ss} 磁轴切换 → 「{profile.Name}」";
                switchedNotifications.Add((kb.Name, $"磁轴「{profile.Name}」"));
            }
        }
    }

    private bool IsLatchedSessionStillAlive()
    {
        if (_latchedResolution == null) return false;

        if (_latchedResolution.Reason == ActiveSwitchReason.ExclusiveFullscreen)
        {
            bool winAlive = _latchedHwnd != IntPtr.Zero && IsWindow(_latchedHwnd);
            bool procAlive = _latchedPid != 0 && IsProcessAlive(_latchedPid);
            if (!winAlive || !procAlive) return false;

            bool isQunsForLatched = GetForegroundWindow() == _latchedHwnd
                && SHQueryUserNotificationState(out int qns) == 0 && qns == 3;
            var probe = ProbeWindow(_latchedHwnd, _latchedPid, _latchedProcName, isQunsForLatched);
            return FullscreenWindowClassifier.IsExclusiveFullscreenLatchAlive(winAlive, procAlive, probe, App.Settings.Current.OnlyTrueExclusiveFullscreen);
        }

        if (_latchedResolution.Reason == ActiveSwitchReason.ProcessRule)
        {
            if (_latchedPid != 0 && IsProcessAlive(_latchedPid)) return true;
            foreach (string candidate in _latchedRuleProcs)
            {
                string stem = Path.GetFileNameWithoutExtension(candidate.Trim());
                if (string.IsNullOrEmpty(stem)) continue;
                try
                {
                    if (Process.GetProcessesByName(stem).Length > 0) return true;
                }
                catch { }
            }
        }

        return false;
    }

    private static List<string> FindMatchingRuleProcesses(IReadOnlyList<GameAutoRule> rules, string fgProc)
    {
        foreach (var r in rules)
        {
            if (r.Enabled && GameProfileRuleMatcher.ProcessMatches(r, fgProc))
                return r.ProcessNames;
        }
        return [];
    }

    private static bool IsProcessAlive(uint pid)
    {
        if (pid == 0) return false;
        if (!OperatingSystem.IsWindows())
        {
            if (OperatingSystem.IsMacOS())
                return MacWorkspaceHelper.IsProcessAlive((int)pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                return !p.HasExited;
            }
            catch { return false; }
        }

        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            return GetExitCodeProcess(h, out uint exitCode) && exitCode == StillActive;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    public static List<RunningWindowProcess> GetRunningForegroundCandidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<RunningWindowProcess>();

        if (OperatingSystem.IsMacOS())
        {
            foreach (var app in MacWorkspaceHelper.GetRunningApps())
            {
                string proc = app.LocalizedName;
                if (string.IsNullOrWhiteSpace(proc) || IgnoredPickerProcesses.Contains(proc)) continue;
                string label = string.IsNullOrWhiteSpace(app.BundleId) ? proc : $"{proc} ({app.BundleId})";
                if (seen.Add(proc)) list.Add(new RunningWindowProcess(proc, label));
            }
            return list.OrderBy(x => x.ProcessName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        if (!OperatingSystem.IsWindows()) return list;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return true;

            string proc = ResolveProcessName(pid);
            if (string.IsNullOrEmpty(proc) || IgnoredPickerProcesses.Contains(proc)) return true;

            string title = ReadWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            if (seen.Add(proc))
                list.Add(new RunningWindowProcess(proc, title));
            return true;
        }, IntPtr.Zero);

        return list.OrderBy(x => x.ProcessName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private (IntPtr Hwnd, uint Pid, string ProcessName, string ExePath, string Title, bool IsFullscreen, bool IsSelf) InspectForeground(bool checkFullscreen)
    {
        if (OperatingSystem.IsMacOS())
        {
            var front = MacWorkspaceHelper.GetFrontmostApp();
            if (front == null || string.IsNullOrWhiteSpace(front.LocalizedName))
                return (IntPtr.Zero, 0, "", "", "", false, false);
            bool macSelf = front.Pid == Environment.ProcessId || IgnoredPickerProcesses.Contains(front.LocalizedName);
            string label = string.IsNullOrWhiteSpace(front.BundleId) ? front.LocalizedName : $"{front.LocalizedName} ({front.BundleId})";
            return (IntPtr.Zero, (uint)Math.Max(0, front.Pid), front.LocalizedName, "", label, false, macSelf);
        }

        if (!OperatingSystem.IsWindows())
            return (IntPtr.Zero, 0, "", "", "", false, false);

        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return (IntPtr.Zero, 0, "", "", "", false, false);

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
            return (IntPtr.Zero, 0, "", "", "", false, false);

        bool isSelf = pid == (uint)Environment.ProcessId;
        string exePath;
        string procName;
        if (hwnd == _cachedFgHwnd && pid == _cachedFgPid && !string.IsNullOrEmpty(_cachedFgProc))
        {
            exePath = _cachedFgExe;
            procName = _cachedFgProc;
        }
        else
        {
            exePath = ResolveProcessPath(pid);
            procName = !string.IsNullOrWhiteSpace(exePath) ? Path.GetFileName(exePath) : ResolveProcessName(pid);
            _cachedFgHwnd = hwnd;
            _cachedFgPid = pid;
            _cachedFgExe = exePath;
            _cachedFgProc = procName;
        }

        if (!isSelf && string.Equals(procName, "GearDeck.Widget.exe", StringComparison.OrdinalIgnoreCase))
            isSelf = true;

        string title = ReadWindowTitle(hwnd);
        if (isSelf)
            return (hwnd, pid, procName, exePath, title, false, true);

        bool isFullscreen = false;
        if (checkFullscreen)
        {
            bool exclusiveQuns = SHQueryUserNotificationState(out int qns) == 0 && qns == 3;
            var probe = ProbeWindow(hwnd, pid, procName, exclusiveQuns);
            isFullscreen = probe != null && FullscreenWindowClassifier.IsFullscreen(probe, App.Settings.Current.OnlyTrueExclusiveFullscreen);
        }
        return (hwnd, pid, procName, exePath, title, isFullscreen, false);
    }

    private static (string ProcName, string Title) QueryMacFrontmost()
    {
        string app = RunOsascript("tell application \"System Events\" to get name of first application process whose frontmost is true");
        if (string.IsNullOrWhiteSpace(app)) return ("", "");
        string proc = app.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app;
        return (proc.Trim(), app.Trim());
    }

    private static string RunOsascript(params string[] statements)
    {
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/osascript")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string s in statements)
            {
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add(s);
            }
            using var p = Process.Start(psi);
            if (p == null) return "";
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(1500);
            return output.Trim();
        }
        catch
        {
            return "";
        }
    }

    private static WindowFullscreenProbe? ProbeWindow(IntPtr hwnd, uint pid, string procName, bool isQunsD3d)
    {
        if (hwnd == IntPtr.Zero) return null;
        bool visible = IsWindowVisible(hwnd);

        int cloaked = 0;
        bool isCloaked = DwmGetWindowAttribute(hwnd, DwmwaCloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0;

        var clsSb = new StringBuilder(128);
        GetClassNameW(hwnd, clsSb, clsSb.Capacity);
        string cls = clsSb.ToString();

        bool minimized = IsIconic(hwnd);
        bool maximized = IsZoomed(hwnd);
        int style = GetWindowLongW(hwnd, GwlStyle);
        int exStyle = GetWindowLongW(hwnd, GwlExStyle);

        if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out RECT rc, Marshal.SizeOf<RECT>()) != 0
            && !GetWindowRect(hwnd, out rc))
        {
            return null;
        }

        IntPtr mon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (mon == IntPtr.Zero) return null;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(mon, ref mi)) return null;

        if (string.IsNullOrWhiteSpace(procName) && pid != 0)
            procName = ResolveProcessName(pid);

        return new WindowFullscreenProbe(
            procName, cls, visible, isCloaked, minimized, maximized, style, exStyle,
            rc.Left, rc.Top, rc.Right, rc.Bottom,
            mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom,
            isQunsD3d);
    }

    private static string ResolveProcessPath(uint pid)
    {
        IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (hProc != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(512);
                int len = sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref len) && len > 0)
                    return sb.ToString(0, len);
            }
            finally
            {
                CloseHandle(hProc);
            }
        }
        return "";
    }

    private static string ResolveProcessName(uint pid)
    {
        IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (hProc != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(512);
                int len = sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref len) && len > 0)
                    return Path.GetFileName(sb.ToString(0, len));
            }
            finally
            {
                CloseHandle(hProc);
            }
        }
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName + ".exe";
        }
        catch
        {
            return "";
        }
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        int len = GetWindowTextW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len).Trim() : "";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        App.Devices.DevicesUpdated -= OnDevicesUpdated;
        if (_fgHook != IntPtr.Zero)
        {
            try { UnhookWinEvent(_fgHook); } catch { }
            _fgHook = IntPtr.Zero;
        }
        _fgHookProc = null;
        _timer?.Dispose();
        _applyLock.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);
}
