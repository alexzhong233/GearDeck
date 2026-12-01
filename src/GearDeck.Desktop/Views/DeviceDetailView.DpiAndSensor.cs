using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using GearDeck.Core;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using GearDeck.Desktop.Controls;
using GearDeck.Desktop.Services;

namespace GearDeck.Desktop.Views;

public partial class DeviceDetailView : UserControl

{
    private static void SafeSetSlider(Slider s, double min, double max, double step, double val)
    {
        if (min > max) (min, max) = (max, min);
        double clamped = Math.Clamp(val, min, max);
        double safeStep = Math.Max(0.05, step);
        if (s.Maximum < max) s.Maximum = max;
        if (Math.Abs(s.Minimum - min) > 0.0001) s.Minimum = min;
        if (Math.Abs(s.Maximum - max) > 0.0001) s.Maximum = max;
        if (Math.Abs(s.SmallChange - safeStep) > 0.0001) s.SmallChange = safeStep;
        if (double.IsNaN(s.Value) || Math.Abs(s.Value - clamped) > 0.0001) s.Value = clamped;
    }

    private static void SafeSetNumberBox(NumberBox b, double min, double max, double step, double val)
    {
        if (min > max) (min, max) = (max, min);
        double clamped = Math.Clamp(val, min, max);
        if (Math.Abs(b.Maximum - max) > 0.0001) b.Maximum = max;
        if (Math.Abs(b.Minimum - min) > 0.0001) b.Minimum = min;
        if (double.IsNaN(b.Value) || Math.Abs(b.Value - clamped) > 0.0001) b.Value = clamped;
        _ = step;
    }

    private static void ConfigureDpiRange(Slider slider, NumberBox box, int min, int max, int step, int value)
    {
        SafeSetSlider(slider, min, max, step, value);
        SafeSetNumberBox(box, min, max, step, value);
    }

    private void UpdateDpiSummaryText()
    {
        int x = DpiXBox.Value is { } bx && double.IsFinite(bx) ? (int)Math.Round(bx) : (int)Math.Round(DpiXSlider.Value);
        int y = SyncXySwitch.IsChecked == true
            ? x
            : (DpiYBox.Value is { } by && double.IsFinite(by) ? (int)Math.Round(by) : (int)Math.Round(DpiYSlider.Value));
        DpiSummaryText.Text = x == y ? $"当前生效：{x} DPI" : $"当前生效：X {x} / Y {y} DPI";
    }

    private void BuildDpiPresets(int min, int max)
    {
        DpiPresetsPanel.Children.Clear();
        int curX = DpiXBox.Value is { } bx && double.IsFinite(bx) ? (int)Math.Round(bx) : 0;
        int curY = SyncXySwitch.IsChecked == true ? curX
            : (DpiYBox.Value is { } by && double.IsFinite(by) ? (int)Math.Round(by) : curX);
        foreach (int preset in CommonDpiPresets)
        {
            if (preset < min || preset > max) continue;
            var btn = new Button { Content = preset.ToString(), Classes = { "pill" } };
            if (curX == preset && curY == preset) SetActiveButton(btn, true);
            btn.Click += (_, _) => _ = ApplyDpiPresetAsync(preset);
            DpiPresetsPanel.Children.Add(btn);
        }
    }

    private void BuildDpiStages()
    {
        if (_caps == null || _caps.DpiStages.Count == 0)
        {
            DpiStagesSection.IsVisible = false;
            return;
        }
        DpiStagesSection.IsVisible = true;
        DpiStagesPanel.Children.Clear();

        for (int i = 0; i < _caps.DpiStages.Count; i++)
        {
            int stageIndex = i;
            var (sx, sy) = _caps.DpiStages[i];
            string text = sx == sy ? $"档位 {i + 1} · {sx}" : $"档位 {i + 1} · {sx}/{sy}";
            var btn = new Button { Content = text, Classes = { "pill" } };
            if (i == _caps.ActiveDpiStage) SetActiveButton(btn, true);
            btn.Click += (_, _) => _ = ActivateDpiStageAsync(stageIndex);
            DpiStagesPanel.Children.Add(btn);
        }

        int maxStages = _caps.DeviceId.StartsWith("razer:", StringComparison.OrdinalIgnoreCase)
            ? 5
            : (_caps.DeviceId.StartsWith("am:", StringComparison.OrdinalIgnoreCase) ? 8 : 6);
        AddStageBtn.IsEnabled = _caps.SupportsDpiStagesWrite && _caps.DpiStages.Count < maxStages;
        RemoveStageBtn.IsEnabled = _caps.SupportsDpiStagesWrite && _caps.DpiStages.Count > 1;
    }

    private void BuildPollingRateGrid(List<int> rates, int currentRate)
    {
        RatePanel.Children.Clear();
        foreach (int hz in rates)
        {
            int rate = hz;
            var btn = new Button { Content = $"{rate} Hz", MinWidth = 98, Classes = { "pill" } };
            if (rate == currentRate) SetActiveButton(btn, true);
            btn.Click += (_, _) => _ = ApplyUpdateAsync(new DeviceTuningUpdate { PollingRateHz = rate });
            RatePanel.Children.Add(btn);
        }
    }

    private void BuildPerformanceModeButtons(DeviceTuningCapabilities caps)
    {
        PerfModePanel.Children.Clear();
        PerfModeDescText.Text = "";
        foreach (var opt in caps.SupportedPerformanceModes)
        {
            int code = opt.Code;
            var btn = new Button { Content = opt.Label, Classes = { "pill" } };
            if (code == caps.CurrentPerformanceMode)
            {
                SetActiveButton(btn, true);
                PerfModeDescText.Text = opt.Description ?? "";
            }
            btn.Click += (_, _) => _ = ApplyUpdateAsync(new DeviceTuningUpdate { PerformanceMode = code });
            PerfModePanel.Children.Add(btn);
        }
    }

    private void OnSyncXyToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding) return;
        bool sync = SyncXySwitch.IsChecked == true;
        DpiYSection.IsVisible = !sync;
        DpiXLabel.Text = sync ? "DPI:" : "X 轴:";
        if (sync)
        {
            _binding = true;
            DpiYSlider.Value = DpiXSlider.Value;
            DpiYBox.Value = DpiXBox.Value;
            _binding = false;
        }
        UpdateDpiSummaryText();
    }

    private void OnDpiXSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_binding || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        _binding = true;
        DpiXBox.Value = e.NewValue;
        if (SyncXySwitch.IsChecked == true)
        {
            DpiYSlider.Value = e.NewValue;
            DpiYBox.Value = e.NewValue;
        }
        _binding = false;
        UpdateDpiSummaryText();
        if (BuildDpiUpdateFromUi() is { } u) ScheduleDebouncedUpdate(u);
    }

    private void OnDpiXBoxChanged()
    {
        double raw = DpiXBox.Value;
        if (_binding || _caps == null || double.IsNaN(raw) || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        int minDpi = Math.Max(10, _caps.MinDpi);
        int maxDpi = Math.Max(minDpi + 50, _caps.MaxDpi);
        double clamped = Math.Clamp(raw, minDpi, maxDpi);
        _binding = true;
        DpiXSlider.Value = clamped;
        if (SyncXySwitch.IsChecked == true)
        {
            DpiYSlider.Value = clamped;
            DpiYBox.Value = clamped;
        }
        _binding = false;
        UpdateDpiSummaryText();
        if (raw >= minDpi && BuildDpiUpdateFromUi() is { } u) ScheduleDebouncedUpdate(u, 320);
    }

    private void OnDpiYSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_binding || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        _binding = true;
        DpiYBox.Value = e.NewValue;
        _binding = false;
        UpdateDpiSummaryText();
        if (BuildDpiUpdateFromUi() is { } u) ScheduleDebouncedUpdate(u);
    }

    private void OnDpiYBoxChanged()
    {
        double raw = DpiYBox.Value;
        if (_binding || _caps == null || double.IsNaN(raw) || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        int minDpi = Math.Max(10, _caps.MinDpi);
        int maxDpi = Math.Max(minDpi + 50, _caps.MaxDpi);
        _binding = true;
        DpiYSlider.Value = Math.Clamp(raw, minDpi, maxDpi);
        _binding = false;
        UpdateDpiSummaryText();
        if (raw >= minDpi && BuildDpiUpdateFromUi() is { } u) ScheduleDebouncedUpdate(u, 320);
    }

    private void OnDpiSliderReleased(object? sender, PointerReleasedEventArgs e) => FlushDebouncedUpdate();

    private void OnAddStage(object? sender, RoutedEventArgs e)
    {
        if (_caps == null || _caps.DpiStages.Count == 0) return;
        int maxStages = _caps.DeviceId.StartsWith("razer:", StringComparison.OrdinalIgnoreCase)
            ? 5
            : (_caps.DeviceId.StartsWith("am:", StringComparison.OrdinalIgnoreCase) ? 8 : 6);
        if (_caps.DpiStages.Count >= maxStages) return;
        var stages = _caps.DpiStages.ToList();
        var last = stages[^1];
        int nextDpi = Math.Clamp(last.X + 400, _caps.MinDpi, _caps.MaxDpi);
        stages.Add((nextDpi, nextDpi));
        _ = ApplyUpdateAsync(new DeviceTuningUpdate
        {
            DpiStages = stages,
            ActiveDpiStage = stages.Count - 1,
            Dpi = (nextDpi, nextDpi),
        });
    }

    private void OnRemoveStage(object? sender, RoutedEventArgs e)
    {
        if (_caps == null || _caps.DpiStages.Count <= 1) return;
        var stages = _caps.DpiStages.ToList();
        stages.RemoveAt(stages.Count - 1);
        int active = Math.Clamp(_caps.ActiveDpiStage, 0, stages.Count - 1);
        _ = ApplyUpdateAsync(new DeviceTuningUpdate
        {
            DpiStages = stages,
            ActiveDpiStage = active,
            Dpi = stages[active],
        });
    }

    private Task ApplyDpiPresetAsync(int dpi)
    {
        _debounceTimer.Stop();
        _debouncedPending = null;
        _binding = true;
        DpiXSlider.Value = dpi;
        DpiXBox.Value = dpi;
        if (SyncXySwitch.IsChecked == true || _caps?.SupportsIndependentXY != true)
        {
            DpiYSlider.Value = dpi;
            DpiYBox.Value = dpi;
        }
        _binding = false;
        return ApplyCurrentDpiFromUiAsync();
    }

    private Task ActivateDpiStageAsync(int stageIndex)
    {
        if (_caps == null || stageIndex < 0 || stageIndex >= _caps.DpiStages.Count)
            return Task.CompletedTask;
        var (x, y) = _caps.DpiStages[stageIndex];
        return ApplyUpdateAsync(new DeviceTuningUpdate
        {
            DpiStages = _caps.DpiStages.ToList(),
            ActiveDpiStage = stageIndex,
            Dpi = (x, y),
        });
    }

    private DeviceTuningUpdate? BuildDpiUpdateFromUi()
    {
        if (_caps == null) return null;
        int minDpi = Math.Max(10, _caps.MinDpi);
        int maxDpi = Math.Max(minDpi + 50, _caps.MaxDpi);
        int step = Math.Max(1, _caps.DpiStep);

        double rawX = DpiXBox.Value is { } bx && double.IsFinite(bx) ? bx : DpiXSlider.Value;
        int x = SnapDpi((int)Math.Round(rawX), minDpi, maxDpi, step);
        int y = (_caps.SupportsIndependentXY && SyncXySwitch.IsChecked != true)
            ? SnapDpi((int)Math.Round(DpiYBox.Value is { } by && double.IsFinite(by) ? by : DpiYSlider.Value),
                minDpi, maxDpi, step)
            : x;

        if (x == _caps.CurrentDpiX && y == _caps.CurrentDpiY)
            return null;

        var update = new DeviceTuningUpdate { Dpi = (x, y) };
        if (_caps is { SupportsDpiStagesWrite: true, DpiStages.Count: > 0 })
        {
            var stages = _caps.DpiStages.ToList();
            int idx = Math.Clamp(_caps.ActiveDpiStage, 0, stages.Count - 1);
            stages[idx] = (x, y);
            update.DpiStages = stages;
            update.ActiveDpiStage = idx;
        }
        return update;
    }

    private static int SnapDpi(int val, int min, int max, int step)
    {
        int clamped = Math.Clamp(val, min, max);
        return Math.Clamp((int)Math.Round(clamped / (double)step) * step, min, max);
    }

    private Task ApplyCurrentDpiFromUiAsync()
    {
        var update = BuildDpiUpdateFromUi();
        return update != null ? ApplyUpdateAsync(update) : Task.CompletedTask;
    }

    // ── 开关 ─────────────────────────────────────────────────────────────────────
    private void OnHostModeToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsHostModeSwitch || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        bool targetHostMode = HostModeSwitch.IsChecked != true;
        if (targetHostMode == _caps.IsHostMode) return;
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { SetHostMode = targetHostMode });
    }



    private void OnMotionSyncToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsMotionSync || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        bool target = MotionSyncSwitch.IsChecked == true;
        if (target == _caps.MotionSync) return;
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { MotionSync = target });
    }

    private void OnAngleSnapToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsAngleSnapping || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        bool target = AngleSnapSwitch.IsChecked == true;
        if (target == _caps.AngleSnapping) return;
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { AngleSnapping = target });
    }

    private void OnRippleToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsRippleControl || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        bool target = RippleSwitch.IsChecked == true;
        if (target == _caps.RippleControl) return;
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { RippleControl = target });
    }

    private void OnLongRangeToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsLongRangeMode || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        bool on = LongRangeSwitch.IsChecked == true;
        if (on == _caps.LongRangeMode) return;
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { LongRangeMode = on });
    }

    // ── 高级：LOD / 防抖 / 角度 / 休眠 / 灯光 ──────────────────────────────────────
    private void BuildLodButtons(List<LodOption> options, int currentLod)
    {
        _lodOptions = options.ToList();
        LodButtonsPanel.Children.Clear();
        foreach (var opt in options)
        {
            int code = opt.Code;
            var btn = new Button { Content = opt.Label, MinWidth = 98, Classes = { "pill" } };
            if (code == currentLod) SetActiveButton(btn, true);
            btn.Click += (_, _) => _ = ApplyUpdateAsync(new DeviceTuningUpdate { LodCode = code });
            LodButtonsPanel.Children.Add(btn);
        }

        int activeIdx = Math.Max(0, _lodOptions.FindIndex(o => o.Code == currentLod));
        LodSlider.IsVisible = _lodOptions.Count > 1;
        _lodUsesDirectMm = false;

        if (_lodOptions.Count > 1)
        {
            var mms = _lodOptions.Select(o => TryParseLodMm(o.Label)).ToList();
            bool uniformTenthMm = mms.All(m => m.HasValue)
                && Enumerable.Range(1, mms.Count - 1)
                    .All(i => Math.Abs((mms[i]!.Value - mms[i - 1]!.Value) - 0.1) < 0.015);
            if (uniformTenthMm)
            {
                _lodUsesDirectMm = true;
                _lodMinMm = mms[0]!.Value;
                SafeSetSlider(LodSlider, _lodMinMm, mms[^1]!.Value, 0.1, mms[activeIdx]!.Value);
            }
            else
            {
                SafeSetSlider(LodSlider, 0, _lodOptions.Count - 1, 1, activeIdx);
            }
        }
        LodSliderValueText.Text = _lodOptions.Count > 0 ? FormatLodLabel(_lodOptions[activeIdx]) : "-";
    }

    private void OnLodSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_binding || _lodOptions.Count == 0 || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        int idx = _lodUsesDirectMm
            ? Math.Clamp((int)Math.Round((e.NewValue - _lodMinMm) / 0.1), 0, _lodOptions.Count - 1)
            : Math.Clamp((int)Math.Round(e.NewValue), 0, _lodOptions.Count - 1);
        var opt = _lodOptions[idx];
        LodSliderValueText.Text = FormatLodLabel(opt);
        if (_caps != null && opt.Code == _caps.CurrentLod) return;
        ScheduleDebouncedUpdate(new DeviceTuningUpdate { LodCode = opt.Code });
    }

    private void OnLodSliderReleased(object? sender, PointerReleasedEventArgs e) => FlushDebouncedUpdate();

    private static string FormatLodLabel(LodOption opt)
    {
        double? mm = TryParseLodMm(opt.Label);
        if (mm.HasValue) return opt.Label;
        return double.TryParse(opt.Label, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double raw)
            ? $"{raw:0.0} mm"
            : opt.Label;
    }

    private static double? TryParseLodMm(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var m = Regex.Match(label, @"(\d+(?:\.\d+)?)\s*mm", RegexOptions.IgnoreCase);
        return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double mm) ? mm : null;
    }

    private void OnAsymSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_binding) return;
        int lift = Math.Clamp((int)Math.Round(AsymLiftSlider.Value * 10), 2, 26);
        int land = Math.Clamp((int)Math.Round(AsymLandSlider.Value * 10), 1, 25);
        if (land >= lift)
        {
            land = lift - 1;
            _binding = true;
            AsymLandSlider.Value = land * 0.1;
            _binding = false;
        }
        AsymLiftText.Text = $"{lift * 0.1:0.0} mm";
        AsymLandText.Text = $"{land * 0.1:0.0} mm";
    }

    private void OnApplyAsymLod(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsAsymmetricLod) return;
        if (sender == AsymLodSwitch && Environment.TickCount64 < _suppressPostBindUntilTick) return;
        int lift = Math.Clamp((int)Math.Round(AsymLiftSlider.Value * 10), 2, 26);
        int land = Math.Clamp((int)Math.Round(AsymLandSlider.Value * 10), 1, lift - 1);
        bool enabled = AsymLodSwitch.IsChecked == true;
        if (sender == AsymLodSwitch && enabled == _caps.AsymmetricLodEnabled && lift == _caps.AsymmetricLiftOff && land == _caps.AsymmetricLanding)
            return;
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { AsymmetricLod = (enabled, lift, land) });
    }

    private void OnDebounceSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        int ms = (int)Math.Round(e.NewValue);
        DebounceValueText.Text = $"{ms} ms";
        if (_binding || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        if (_caps != null && ms == _caps.CurrentDebounceMs) return;
        ScheduleDebouncedUpdate(new DeviceTuningUpdate { DebounceMs = ms });
    }

    private void OnDebounceSliderReleased(object? sender, PointerReleasedEventArgs e) => FlushDebouncedUpdate();

    private void OnAngleSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        int deg = (int)Math.Round(e.NewValue);
        AngleValueText.Text = $"{deg}°";
        if (_binding || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        if (_caps != null && deg == _caps.AngleTuningDeg) return;
        ScheduleDebouncedUpdate(new DeviceTuningUpdate { AngleTuningDeg = deg });
    }

    private void OnAngleSliderReleased(object? sender, PointerReleasedEventArgs e) => FlushDebouncedUpdate();

    private void BuildDiscreteSleepButtons(List<int> secondsList, int currentSeconds)
    {
        DiscreteSleepPanel.Children.Clear();
        foreach (int sec in secondsList)
        {
            int s = sec;
            string label = s == 0 ? "从不休眠" : s < 60 ? $"{s} 秒" : $"{s / 60} 分钟";
            var btn = new Button { Content = label, Classes = { "pill" } };
            if (s <= 0)
            {
                btn.IsEnabled = false;
                ToolTip.SetTip(btn, "禁止写入 0 休眠（永不休眠），已禁用该档位");
            }
            else
            {
                if (s == currentSeconds) SetActiveButton(btn, true);
                btn.Click += (_, _) =>
                {
                    if (IsLeobogWireless())
                    {
                        ShowStatus("LEOBOG Hi98C Pro 无线模式严格只读，无法写入休眠时间。", InfoBarSeverity.Warning);
                        return;
                    }
                    if (s <= 0)
                    {
                        ShowStatus("禁止写入 0 休眠（永不休眠）。", InfoBarSeverity.Warning);
                        return;
                    }
                    _ = ApplyUpdateAsync(new DeviceTuningUpdate { SleepSeconds = SafeSleepSeconds(s) });
                };
            }
            DiscreteSleepPanel.Children.Add(btn);
        }
    }

    private void OnSleepSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
        => SleepValueText.Text = $"{(int)Math.Round(e.NewValue)} 分钟后休眠";

    private void OnApplyPower(object? sender, RoutedEventArgs e)
    {
        if (_caps == null) return;
        if (IsLeobogWireless())
        {
            ShowStatus("LEOBOG Hi98C Pro 无线模式严格只读，无法写入休眠/省电参数。", InfoBarSeverity.Warning);
            return;
        }
        var update = new DeviceTuningUpdate();
        if (_caps.SupportsSleepTimeout && _caps.SupportedSleepSeconds.Count == 0)
            update.SleepSeconds = SafeSleepSeconds((int)Math.Round(SleepSlider.Value) * 60);
        if (_caps.SupportsLowBatteryWarning)
            update.LowBatteryWarningPercent = (int)Math.Round(LowBatSlider.Value);
        _ = ApplyUpdateAsync(update);
    }

}
