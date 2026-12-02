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

    public void ClearActiveScenario(bool showToast = true)
    {
        var settings = App.Settings.Current;
        if (!string.IsNullOrEmpty(settings.ActiveScenarioId))
        {
            settings.ActiveScenarioId = string.Empty;
            App.Settings.Save();
        }
        ScenarioChanged?.Invoke();
        App.RefreshWidget();
        if (showToast)
            MainWindow.ShowToast("已恢复默认（不应用任何手动场景）", InfoBarSeverity.Informational);
    }

    public async Task ApplyScenarioAsync(string scenarioId)
    {
        var settings = App.Settings.Current;
        if (!settings.ScenariosEnabled)
        {
            ClearActiveScenario(showToast: false);
            return;
        }
        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            ClearActiveScenario();
            return;
        }

        var scenario = settings.Scenarios.FirstOrDefault(s => string.Equals(s.Id, scenarioId, StringComparison.OrdinalIgnoreCase));
        if (scenario == null)
            return;

        scenario.PerDeviceTargets ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        scenario.PerKeyboardMagneticTargets ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        settings.ActiveScenarioId = scenario.Id;
        App.Settings.Save();
        ScenarioChanged?.Invoke();
        App.RefreshWidget();

        var devices = App.LastDevices.ToList();
        var awakeDevices = devices.Where(d => d.Connected && !d.IsSleeping).ToList();
        int appliedCount = 0;

        bool hasExplicitDeviceTargets = scenario.PerDeviceTargets.Values.Any(v => !GameProfileRuleMatcher.ParseTarget(v).IsEmpty);
        bool hasExplicitMagTargets = scenario.PerKeyboardMagneticTargets.Values.Any(v => !string.IsNullOrWhiteSpace(v));

        if (App.GameAuto != null && (hasExplicitDeviceTargets || hasExplicitMagTargets))
        {
            await App.GameAuto.ApplyRuleManuallyAsync(new GameAutoRule
            {
                Id = $"scenario:{scenario.Id}",
                Name = scenario.Name,
                PerMouseTargets = new Dictionary<string, string>(scenario.PerDeviceTargets, StringComparer.OrdinalIgnoreCase),
                PerKeyboardMagneticTargets = new Dictionary<string, string>(scenario.PerKeyboardMagneticTargets, StringComparer.OrdinalIgnoreCase),
            });

            foreach (var dev in awakeDevices)
            {
                if (dev.Kind is DeviceKind.Mouse or DeviceKind.Controller
                    && scenario.PerDeviceTargets.TryGetValue(dev.Id, out string? t)
                    && !GameProfileRuleMatcher.ParseTarget(t).IsEmpty)
                {
                    appliedCount++;
                }
                else if (dev.Kind == DeviceKind.Keyboard
                    && scenario.PerKeyboardMagneticTargets.TryGetValue(dev.Id, out string? m)
                    && !string.IsNullOrWhiteSpace(m)
                    && KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(dev))
                {
                    appliedCount++;
                }
            }
        }

        foreach (var dev in awakeDevices)
        {
            if (dev.Kind == DeviceKind.Mouse
                && scenario.PreferredMousePollingHz is > 0
                && (!scenario.PerDeviceTargets.TryGetValue(dev.Id, out string? explicitTarget)
                    || GameProfileRuleMatcher.ParseTarget(explicitTarget).IsEmpty))
            {
                int targetHz = scenario.PreferredMousePollingHz.Value;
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
                        var lightRes = await App.Devices.ApplySettingsAsync(dev.Id, new DeviceTuningUpdate
                        {
                            Lighting = (caps.CurrentLightingMode, dimLevel),
                        });
                        if (lightRes.Success) appliedCount++;
                    }
                }

                bool hasExplicitMag = scenario.PerKeyboardMagneticTargets.TryGetValue(dev.Id, out string? explicitMag)
                    && !string.IsNullOrWhiteSpace(explicitMag);
                if (!hasExplicitMag && !string.IsNullOrWhiteSpace(scenario.PreferredMagneticPresetKind))
                {
                    var magCaps = await App.Devices.QueryKeyboardStudioCapabilitiesAsync(dev.Id, dev);
                    if (KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(dev, magCaps.Magnetic))
                    {
                        var layout = settings.PreferredKeyboardLayoutByDevice.TryGetValue(dev.Id, out string? lid)
                            ? KeyboardLayoutCatalog.GetById(lid)
                            : KeyboardLayoutCatalog.ResolveDefaultLayout(dev);
                        var preset = MagneticRtCompiler.BuildPresetProfile(scenario.PreferredMagneticPresetKind, dev.Id, layout);
                        var res = await App.Devices.ApplyMagneticRtProfileAsync(dev.Id, preset, layout);
                        if (res.Success) appliedCount++;
                    }
                }
            }
        }

        MainWindow.ShowToast(
            appliedCount > 0
                ? $"已应用场景「{scenario.Name}」（已同步 {appliedCount} 台设备）"
                : $"已切换至「{scenario.Name}」（当前无在线可写设备需要变更）",
            InfoBarSeverity.Success);
    }

    public void OnDevicesUpdated(IReadOnlyList<PeripheralDevice> devices)
    {
        bool anyEnabled = devices.Any(d => d.Connected && !d.IsSleeping && App.Settings.GetLowBatteryPolicy(d.Id).AutoPowerSaveEnabled);
        if (!anyEnabled && _preSavePollingByDevice.IsEmpty)
            return;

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

    private async Task EvaluateLowBatteryPowerSaveAsync(IReadOnlyList<PeripheralDevice> devices)
    {
        foreach (var d in devices)
        {
            if (!d.Connected || d.IsSleeping)
                continue;

            var policy = App.Settings.GetLowBatteryPolicy(d.Id);
            if (!policy.AutoPowerSaveEnabled)
            {
                _preSavePollingByDevice.TryRemove(d.Id, out _);
                continue;
            }

            int targetHz = Math.Clamp(policy.PowerSavePollingHz <= 0 ? 1000 : policy.PowerSavePollingHz, 125, 1000);
            int threshold = App.Settings.GetEffectiveLowBatteryThreshold(d.Id);
            bool isCharging = d.State is BatteryState.Charging or BatteryState.FullyCharged;

            if (d.BatteryPercent is { } pct && !isCharging && pct <= threshold)
            {
                if (_preSavePollingByDevice.ContainsKey(d.Id))
                    continue;

                var caps = await App.Devices.QueryCapabilitiesAsync(d.Id);
                if (!caps.IsOnline || (caps.SupportedPollingRates.Count == 0 && !caps.SupportsLighting))
                    continue;

                int prevHz = caps.CurrentPollingRate > 0 ? caps.CurrentPollingRate : 1000;
                int appliedHz = caps.SupportedPollingRates.Count > 0
                    ? caps.SupportedPollingRates.OrderBy(r => Math.Abs(r - targetHz)).First()
                    : prevHz;

                var update = new DeviceTuningUpdate();
                if (caps.SupportedPollingRates.Count > 0 && appliedHz < prevHz)
                    update.PollingRateHz = appliedHz;
                if (policy.DimLightingOnLowBattery && caps.SupportsLighting)
                    update.Lighting = (caps.CurrentLightingMode, Math.Max(1, caps.MaxLightingBrightness / 5));

                if (update.PollingRateHz.HasValue || update.Lighting.HasValue)
                {
                    var res = await App.Devices.ApplySettingsAsync(d.Id, update);
                    if (res.Success)
                    {
                        _preSavePollingByDevice[d.Id] = prevHz;
                        MainWindow.ShowToast($"{d.Name} 电量 {pct}%，已按单设备节能策略降频/暗灯。", InfoBarSeverity.Informational);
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
