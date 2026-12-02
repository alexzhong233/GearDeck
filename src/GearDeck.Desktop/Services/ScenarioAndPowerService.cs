using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAvalonia.UI.Controls;
using GearDeck.Core;
using GearDeck.Core.Models;
using GearDeck.Desktop.Services;

namespace GearDeck.Desktop.Services;

/// <summary>
/// 全局一键场景切换与低电量自动节能保护协调器：
/// 1) 将「FPS 电竞 / 日常办公 / 省电夜航」同步下发至鼠标回报率、键盘灯效与磁轴 RT 方案；
/// 2) 当无线设备电量低于阈值且未充电时自动临时降频/暗灯保护，充电恢复后自动还原。
/// </summary>
public sealed class ScenarioAndPowerService
{
    private readonly ConcurrentDictionary<string, int> _preSavePollingByDevice = new(StringComparer.OrdinalIgnoreCase);
    private int _powerSaveBusy;

    public event Action? ScenarioChanged;

    public async Task ApplyScenarioAsync(string scenarioId)
    {
        var settings = App.Settings.Current;
        var scenario = settings.Scenarios.FirstOrDefault(s => string.Equals(s.Id, scenarioId, StringComparison.OrdinalIgnoreCase));
        if (scenario == null)
            return;

        settings.ActiveScenarioId = scenario.Id;
        App.Settings.Save();
        ScenarioChanged?.Invoke();

        var devices = App.LastDevices.ToList();
        int appliedCount = 0;

        foreach (var dev in devices.Where(d => d.Connected && !d.IsSleeping))
        {
            if (dev.Kind == DeviceKind.Mouse && scenario.PreferredMousePollingHz is { } targetHz)
            {
                var caps = await App.Devices.QueryCapabilitiesAsync(dev.Id);
                if (caps.IsOnline && caps.SupportedPollingRates.Count > 0)
                {
                    int closest = caps.SupportedPollingRates.OrderBy(r => Math.Abs(r - targetHz)).First();
                    var res = await App.Devices.ApplySettingsAsync(dev.Id, new DeviceTuningUpdate { PollingRateHz = closest });
                    if (res.Success) appliedCount++;
                }
            }
            else if (dev.Kind == DeviceKind.Keyboard)
            {
                if (scenario.ReduceLighting)
                {
                    var caps = await App.Devices.QueryCapabilitiesAsync(dev.Id);
                    if (caps.IsOnline && caps.SupportsLighting)
                    {
                        int dimLevel = Math.Clamp((int)Math.Round(caps.MaxLightingBrightness * 0.25), 1, caps.MaxLightingBrightness);
                        await App.Devices.ApplySettingsAsync(dev.Id, new DeviceTuningUpdate
                        {
                            Lighting = (caps.CurrentLightingMode, dimLevel),
                        });
                    }
                }

                if (!string.IsNullOrWhiteSpace(scenario.PreferredMagneticPresetKind))
                {
                    var layout = settings.PreferredKeyboardLayoutByDevice.TryGetValue(dev.Id, out string? lid)
                        ? KeyboardLayoutCatalog.GetById(lid)
                        : KeyboardLayoutCatalog.ResolveDefaultLayout(dev);
                    var preset = MagneticRtCompiler.BuildPresetProfile(scenario.PreferredMagneticPresetKind, dev.Id, layout);

                    var magCaps = await App.Devices.QueryKeyboardStudioCapabilitiesAsync(dev.Id, dev);
                    if (magCaps.Magnetic?.SupportsMagneticSwitches == true)
                    {
                        var res = await App.Devices.ApplyMagneticRtProfileAsync(dev.Id, preset, layout);
                        if (res.Success) appliedCount++;
                    }
                }
            }
        }

        MainWindow.ShowToast(
            appliedCount > 0
                ? $"已切换至「{scenario.Name}」（已同步 {appliedCount} 台设备）"
                : $"已切换至「{scenario.Name}」",
            InfoBarSeverity.Success);
    }

    public void OnDevicesUpdated(IReadOnlyList<PeripheralDevice> devices)
    {
        UpdateOfflineSnapshotsIfNeeded(devices);

        if (!App.Settings.Current.LowBatteryPowerSaveEnabled)
        {
            _preSavePollingByDevice.Clear();
            return;
        }

        if (Interlocked.CompareExchange(ref _powerSaveBusy, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await EvaluateLowBatteryPowerSaveAsync(devices);
            }
            catch (Exception ex)
            {
                Diag.Log($"低电自动节能异常: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _powerSaveBusy, 0);
            }
        });
    }

    private static void UpdateOfflineSnapshotsIfNeeded(IReadOnlyList<PeripheralDevice> devices)
    {
        var snapshots = App.Settings.Current.LastKnownDevices;
        bool changed = false;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        foreach (var d in devices)
        {
            if (string.IsNullOrWhiteSpace(d.Id)) continue;
            if (!snapshots.TryGetValue(d.Id, out var snap))
            {
                snapshots[d.Id] = new OfflineDeviceSnapshot
                {
                    Id = d.Id,
                    Name = d.Name,
                    Provider = d.Provider,
                    Kind = d.Kind,
                    Transport = d.Transport,
                    LastSeenUtc = now,
                };
                changed = true;
            }
            else if (!string.Equals(snap.Name, d.Name, StringComparison.Ordinal)
                || !string.Equals(snap.Transport, d.Transport, StringComparison.OrdinalIgnoreCase)
                || snap.Kind != d.Kind)
            {
                snap.Name = d.Name;
                snap.Transport = d.Transport;
                snap.Kind = d.Kind;
                snap.LastSeenUtc = now;
                changed = true;
            }
            else
            {
                snap.LastSeenUtc = now;
            }
        }

        if (changed)
            App.Settings.Save();
    }

    private async Task EvaluateLowBatteryPowerSaveAsync(IReadOnlyList<PeripheralDevice> devices)
    {
        var settings = App.Settings.Current;
        int targetHz = Math.Clamp(settings.LowBatteryPowerSavePollingHz, 125, 1000);

        foreach (var d in devices)
        {
            if (!d.Connected || d.IsSleeping || d.Kind != DeviceKind.Mouse)
                continue;

            int threshold = App.Settings.GetEffectiveLowBatteryThreshold(d.Id);
            bool isCharging = d.State is BatteryState.Charging or BatteryState.FullyCharged;

            if (d.BatteryPercent is { } pct && !isCharging && pct <= threshold)
            {
                if (_preSavePollingByDevice.ContainsKey(d.Id))
                    continue;

                var caps = await App.Devices.QueryCapabilitiesAsync(d.Id);
                if (!caps.IsOnline || caps.SupportedPollingRates.Count == 0)
                    continue;

                int prevHz = caps.CurrentPollingRate > 0 ? caps.CurrentPollingRate : 1000;
                int appliedHz = caps.SupportedPollingRates.OrderBy(r => Math.Abs(r - targetHz)).First();
                var update = new DeviceTuningUpdate();
                if (appliedHz < prevHz)
                    update.PollingRateHz = appliedHz;
                if (settings.LowBatteryDimLighting && caps.SupportsLighting)
                    update.Lighting = (caps.CurrentLightingMode, Math.Max(1, caps.MaxLightingBrightness / 5));

                if (update.PollingRateHz.HasValue || update.Lighting.HasValue)
                {
                    var res = await App.Devices.ApplySettingsAsync(d.Id, update);
                    if (res.Success)
                    {
                        _preSavePollingByDevice[d.Id] = prevHz;
                        MainWindow.ShowToast($"{d.Name} 电量 {pct}%，已自动降至 {appliedHz} Hz 节能。", InfoBarSeverity.Informational);
                    }
                }
            }
            else if (_preSavePollingByDevice.TryGetValue(d.Id, out int restoreHz)
                && (isCharging || (d.BatteryPercent is { } rec && rec >= threshold + 5)))
            {
                var res = await App.Devices.ApplySettingsAsync(d.Id, new DeviceTuningUpdate { PollingRateHz = restoreHz });
                if (res.Success)
                {
                    _preSavePollingByDevice.TryRemove(d.Id, out _);
                    MainWindow.ShowToast($"{d.Name} 已恢复供电，自动还原 {restoreHz} Hz 回报率。", InfoBarSeverity.Success);
                }
            }
        }
    }
}
