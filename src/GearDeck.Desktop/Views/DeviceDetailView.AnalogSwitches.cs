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
    // ── HITS / RT 微动调校 ───────────────────────────────────────────────────────
    private void BindAnalogSwitches(DeviceTuningCapabilities caps)
    {
        if (!caps.SupportsAnalogSwitchTuning)
        {
            AnalogSwitchCard.IsVisible = false;
            UpdateAnalogPressTimerState();
            return;
        }
        AnalogSwitchCard.IsVisible = true;
        AnalogTechTitle.Text = caps.AnalogSwitchTechName;
        _leftAnalog = caps.LeftAnalogButton ?? new AnalogButtonConfig(0, 4, true, 3, true, Math.Min(4, caps.AnalogMaxHaptics));
        _rightAnalog = caps.RightAnalogButton ?? new AnalogButtonConfig(1, _leftAnalog.Actuation,
            _leftAnalog.RapidTriggerEnabled, _leftAnalog.RapidTrigger, _leftAnalog.HapticsEnabled, _leftAnalog.Haptics);
        if (!_analogModeInitialized)
        {
            _analogIndependent = (_leftAnalog with { ButtonIndex = 0 }) != (_rightAnalog with { ButtonIndex = 0 });
            _analogModeInitialized = true;
        }
        RenderAnalogSwitchControls();
        UpdateAnalogPressTimerState();
    }

    private void RenderAnalogSwitchControls()
    {
        var caps = _caps;
        if (caps == null || !caps.SupportsAnalogSwitchTuning) return;
        bool wasBinding = _binding;
        _binding = true;
        try
        {
            bool isKeyboard = caps.AnalogMaxActuation > 20 || caps.DeviceId.Contains(":kb", StringComparison.OrdinalIgnoreCase);
            AnalogLinkBothBtn.IsVisible = !isKeyboard;
            AnalogIndepBtn.IsVisible = !isKeyboard;
            AnalogVisualBarsPanel.IsVisible = !isKeyboard;
            AnalogPressTestPad.IsVisible = !isKeyboard;
            AnalogHapSection.IsVisible = !isKeyboard && caps.AnalogMaxHaptics > 0;
            AnalogSideSelectorPanel.IsVisible = !isKeyboard && _analogIndependent;

            if (isKeyboard)
            {
                AnalogModeDescText.Text = "全键磁轴触发行程与全局 Rapid Trigger 灵敏度（单位 0.1 mm，修改时完整保留已选 RT 按键列表）";
                ApplyAnalogBtn.Content = "应用磁轴行程与 RT 参数";
            }
            else
            {
                SetActiveButton(AnalogLinkBothBtn, !_analogIndependent);
                SetActiveButton(AnalogIndepBtn, _analogIndependent);
                AnalogModeDescText.Text = _analogIndependent
                    ? "独立调节：分别定制左主按键与右主按键的触发点、RT 与反馈强度"
                    : "两个主按键：将相同数值实时同步应用到左右两个按键";
                SetActiveButton(AnalogSelectLeftBtn, !_analogEditingRight);
                SetActiveButton(AnalogSelectRightBtn, _analogEditingRight);
                ApplyAnalogBtn.Content = _analogIndependent
                    ? (_analogEditingRight ? "应用右主按键参数" : "应用左主按键参数")
                    : "应用到两个按键";
            }

            var active = (!isKeyboard && _analogIndependent && _analogEditingRight) ? _rightAnalog : _leftAnalog;
            if (!isKeyboard) BuildAnalogVisualBars(caps.AnalogMaxActuation);

            int maxAct = Math.Clamp(caps.AnalogMaxActuation, 5, 40);
            AnalogActuationPanel.Children.Clear();
            IEnumerable<int> actChoices = isKeyboard
                ? new[] { 1, 2, 4, 6, 8, 10, 12, 15, 20, 25, 30, 35 }.Where(x => x <= maxAct)
                : Enumerable.Range(1, maxAct);
            foreach (int v in actChoices)
            {
                var pill = new Button { Content = isKeyboard ? $"{v / 10.0:0.0}mm" : v.ToString(), Classes = { "pill" } };
                if (active.Actuation == v) SetActiveButton(pill, true);
                pill.Click += (_, _) => SetAnalogActuation(v);
                AnalogActuationPanel.Children.Add(pill);
            }
            SafeSetSlider(AnalogActSlider, 1, maxAct, 1, active.Actuation);
            AnalogActValueText.Text = isKeyboard
                ? $"全键触发行程：{active.Actuation / 10.0:0.0} mm（范围 0.1 — {maxAct / 10.0:0.0} mm）"
                : $"当前触发点 {active.Actuation}/{maxAct}（1 次短按 — {maxAct} 次长按）";

            int maxRt = Math.Clamp(caps.AnalogMaxRapidTrigger, 3, 25);
            AnalogRtDescText.Text = isKeyboard
                ? $"全局 Rapid Trigger 灵敏度（0.1 — {maxRt / 10.0:0.0} mm）"
                : $"1 快 — {maxRt} 慢（动态抬起重置行程）";
            AnalogHapDescText.Text = caps.SupportsAnalogHapticsSwitch
                ? $"0 关闭 — {Math.Max(1, caps.AnalogMaxHaptics)}% 无极振动反馈"
                : $"0 关闭 — {Math.Clamp(caps.AnalogMaxHaptics, 1, 10)} 最大触觉反馈";
            SetActiveButton(AnalogRtOffBtn, !active.RapidTriggerEnabled);
            SetActiveButton(AnalogRtOnBtn, active.RapidTriggerEnabled);
            AnalogRtPanel.Children.Clear();
            IEnumerable<int> rtChoices = isKeyboard
                ? new[] { 1, 2, 3, 4, 5, 8, 10, 15, 20, 25 }.Where(x => x <= maxRt)
                : Enumerable.Range(1, maxRt);
            foreach (int v in rtChoices)
            {
                var pill = new Button { Content = isKeyboard ? $"{v / 10.0:0.0}mm" : v.ToString(), Classes = { "pill" }, IsEnabled = active.RapidTriggerEnabled };
                if (active.RapidTriggerEnabled && active.RapidTrigger == v) SetActiveButton(pill, true);
                pill.Click += (_, _) => SetAnalogRtSensitivity(v);
                AnalogRtPanel.Children.Add(pill);
            }

            if (caps.SupportsAnalogHapticsSwitch)
            {
                AnalogHapDiscretePanel.IsVisible = false;
                AnalogHapSliderPanel.IsVisible = true;
                SetActiveButton(AnalogHapOffBtn, !active.HapticsEnabled);
                SetActiveButton(AnalogHapOnBtn, active.HapticsEnabled);
                int maxHap = Math.Max(1, caps.AnalogMaxHaptics);
                SafeSetSlider(AnalogHapSlider, 0, maxHap, maxHap >= 50 ? 5 : 1, active.Haptics);
                AnalogHapSlider.IsEnabled = active.HapticsEnabled;
                AnalogHapValueText.Text = active.HapticsEnabled ? $"{active.Haptics}%" : "关闭";
            }
            else
            {
                AnalogHapDiscretePanel.IsVisible = true;
                AnalogHapSliderPanel.IsVisible = false;
                AnalogHapDiscretePanel.Children.Clear();
                int maxHap = Math.Clamp(caps.AnalogMaxHaptics, 1, 10);
                for (int h = 0; h <= maxHap; h++)
                {
                    int v = h;
                    var pill = new Button { Content = v == 0 ? "0 关" : v.ToString(), Classes = { "pill" } };
                    if (active.Haptics == v) SetActiveButton(pill, true);
                    pill.Click += (_, _) => SetAnalogDiscreteHaptics(v);
                    AnalogHapDiscretePanel.Children.Add(pill);
                }
            }
        }
        finally
        {
            _binding = wasBinding;
        }
    }

    private void BuildAnalogVisualBars(int maxActuation)
    {
        AnalogVisualBarsPanel.Children.Clear();
        int total = Math.Clamp(maxActuation, 5, 20);
        _leftBarSegments = BuildSingleAnalogBar("Left", _leftAnalog, total, out _leftBarSummary);
        _rightBarSegments = BuildSingleAnalogBar("Right", _rightAnalog, total, out _rightBarSummary);
        RenderLiveAnalogBars();
    }

    private Border[] BuildSingleAnalogBar(string label, AnalogButtonConfig cfg, int totalSteps, out TextBlock summaryBlock)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(46)));
        row.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(180, 150, 150, 150)),
        });

        var segGrid = new Grid
        {
            Margin = new Thickness(10, 0, 12, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var segments = new Border[totalSteps];
        for (int i = 0; i < totalSteps; i++)
        {
            segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var box = new Border
            {
                Height = 8,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(2, 0),
            };
            Grid.SetColumn(box, i);
            segGrid.Children.Add(box);
            segments[i] = box;
        }
        Grid.SetColumn(segGrid, 1);
        row.Children.Add(segGrid);

        summaryBlock = new TextBlock
        {
            Text = FormatConfigSummary(cfg),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 116,
            Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(180, 150, 150, 150)),
        };
        Grid.SetColumn(summaryBlock, 2);
        row.Children.Add(summaryBlock);
        AnalogVisualBarsPanel.Children.Add(row);
        return segments;
    }

    private static string FormatConfigSummary(AnalogButtonConfig cfg)
        => cfg.RapidTriggerEnabled ? $"触发 {cfg.Actuation} · RT {cfg.RapidTrigger}" : $"触发 {cfg.Actuation} · RT 关";

    private void UpdateAnalogPressTimerState()
    {
        bool shouldRun = IsLoaded && _activeTab == "buttons" && AnalogSwitchCard.IsVisible && !((_caps?.AnalogMaxActuation ?? 0) > 20 || _deviceId.Contains(":kb", StringComparison.OrdinalIgnoreCase));
        if (!shouldRun)
        {
            _analogPressTimer?.Stop();
            return;
        }
        if (_analogPressTimer == null)
        {
            _analogPressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            _analogPressTimer.Tick += (_, _) => UpdateAnalogLiveSample();
        }
        if (!_analogPressTimer.IsEnabled)
            _analogPressTimer.Start();
    }

    private void OnAnalogPressDown(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(AnalogPressTestPad);
        if (point.Properties.IsLeftButtonPressed) _macLeftPointerPressed = true;
        if (point.Properties.IsRightButtonPressed) _macRightPointerPressed = true;
        UpdateAnalogLiveSample();
    }

    private void OnAnalogPressSample(object? sender, PointerReleasedEventArgs e)
    {
        var props = e.GetCurrentPoint(AnalogPressTestPad).Properties;
        _macLeftPointerPressed = props.IsLeftButtonPressed;
        _macRightPointerPressed = props.IsRightButtonPressed;
        UpdateAnalogLiveSample();
    }

    private void UpdateAnalogLiveSample()
    {
        try
        {
            if (!AnalogSwitchCard.IsVisible || _leftBarSegments.Length == 0)
                return;
            bool swapped = OperatingSystem.IsWindows() && GetSystemMetrics(23) != 0;
            int vkLeft = swapped ? 0x02 : 0x01;
            int vkRight = swapped ? 0x01 : 0x02;
            bool leftPressed = OperatingSystem.IsWindows()
                ? (GetAsyncKeyState(vkLeft) & 0x8000) != 0
                : _macLeftPointerPressed;
            bool rightPressed = OperatingSystem.IsWindows()
                ? (GetAsyncKeyState(vkRight) & 0x8000) != 0
                : _macRightPointerPressed;

            StepAnalogSide(leftPressed, _leftAnalog, _leftBarSegments.Length,
                ref _leftTravel, ref _leftRtExtreme, ref _leftTriggered);
            StepAnalogSide(rightPressed, _rightAnalog, _rightBarSegments.Length,
                ref _rightTravel, ref _rightRtExtreme, ref _rightTriggered);
            RenderLiveAnalogBars();
        }
        catch (Exception ex)
        {
            Diag.Log($"UpdateAnalogLiveSample 异常: {ex.Message}");
        }
    }

    private static void StepAnalogSide(bool pressed, AnalogButtonConfig cfg, int totalSteps,
        ref double travel, ref double extreme, ref bool triggered)
    {
        double actThreshold = Math.Clamp(cfg.Actuation, 1, totalSteps);
        if (pressed)
        {
            double stepUp = Math.Max(0.45, totalSteps * 0.22);
            travel = Math.Min(totalSteps, travel + stepUp);
        }
        else
        {
            double stepDown = Math.Max(0.50, totalSteps * 0.24);
            travel = Math.Max(0.0, travel - stepDown);
        }
        if (!cfg.RapidTriggerEnabled)
        {
            triggered = travel >= actThreshold - 0.15;
            extreme = travel;
            return;
        }
        double rtDelta = Math.Clamp(0.25 + (Math.Max(1, cfg.RapidTrigger) - 1) * 0.35, 0.25, totalSteps * 0.65);
        if (travel <= 0.15)
        {
            triggered = false;
            extreme = 0.0;
            return;
        }
        if (triggered)
        {
            extreme = Math.Max(extreme, travel);
            if (extreme - travel >= rtDelta)
            {
                triggered = false;
                extreme = travel;
            }
        }
        else
        {
            if (extreme == 0.0)
            {
                if (travel >= actThreshold - 0.15)
                {
                    triggered = true;
                    extreme = travel;
                }
            }
            else
            {
                extreme = Math.Min(extreme, travel);
                if (travel - extreme >= rtDelta && travel >= 0.8)
                {
                    triggered = true;
                    extreme = travel;
                }
            }
        }
    }

    private void RenderLiveAnalogBars()
    {
        RenderSingleLiveBar(_leftBarSegments, _leftBarSummary, _leftAnalog, _leftTravel, _leftTriggered);
        RenderSingleLiveBar(_rightBarSegments, _rightBarSummary, _rightAnalog, _rightTravel, _rightTriggered);
        AnalogLiveStateText.Text = _leftTravel <= 0.05 && _rightTravel <= 0.05
            ? "待按压测试"
            : $"L {(int)Math.Round(_leftTravel * 100.0 / Math.Max(1, _leftBarSegments.Length))}% {(_leftTriggered ? "⚡触发" : "○")}  |  R {(int)Math.Round(_rightTravel * 100.0 / Math.Max(1, _rightBarSegments.Length))}% {(_rightTriggered ? "⚡触发" : "○")}";
    }

    private static void RenderSingleLiveBar(Border[] segments, TextBlock? summary, AnalogButtonConfig cfg,
        double travel, bool triggered)
    {
        if (segments.Length == 0) return;
        int totalSteps = segments.Length;
        int actIdx = Math.Clamp(cfg.Actuation, 1, totalSteps) - 1;
        int filledCount = travel > 0.05 ? Math.Clamp((int)Math.Ceiling(travel - 0.05), 1, totalSteps) : 0;

        var accentBrush = new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
        var idleBrush = new SolidColorBrush(Color.FromArgb(44, 128, 128, 128));
        var traceBrush = new SolidColorBrush(Color.FromArgb(72, 16, 185, 129));
        var pressingBrush = new SolidColorBrush(Color.FromArgb(200, 56, 189, 248));
        var activeTriggeredBrush = new SolidColorBrush(Color.FromArgb(240, 16, 185, 129));
        var actTriggeredMarkerBrush = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));

        for (int i = 0; i < totalSteps; i++)
        {
            bool isAct = i == actIdx;
            bool isFilled = i < filledCount;
            segments[i].Height = isAct ? (triggered ? 15 : 13) : (isFilled ? 10 : 8);
            if (isFilled)
                segments[i].Background = triggered ? (isAct ? actTriggeredMarkerBrush : activeTriggeredBrush) : pressingBrush;
            else if (isAct)
                segments[i].Background = triggered ? actTriggeredMarkerBrush : accentBrush;
            else
                segments[i].Background = (cfg.RapidTriggerEnabled && i < actIdx) ? traceBrush : idleBrush;
        }

        if (summary != null)
        {
            summary.Text = travel > 0.05
                ? $"力度 {(int)Math.Round(travel * 100.0 / totalSteps)}% {(triggered ? "● 已触发" : "○ 按压中")}"
                : FormatConfigSummary(cfg);
        }
    }

    private void UpdateActiveAnalogConfig(Func<AnalogButtonConfig, AnalogButtonConfig> mutator)
    {
        if (_analogIndependent && _analogEditingRight)
            _rightAnalog = mutator(_rightAnalog) with { ButtonIndex = 1 };
        else
        {
            _leftAnalog = mutator(_leftAnalog) with { ButtonIndex = 0 };
            if (!_analogIndependent)
                _rightAnalog = _leftAnalog with { ButtonIndex = 1 };
        }
    }

    private void SetAnalogMode(bool independent)
    {
        _analogIndependent = independent;
        if (!independent)
        {
            _analogEditingRight = false;
            _rightAnalog = _leftAnalog with { ButtonIndex = 1 };
        }
        RenderAnalogSwitchControls();
    }

    private void SelectAnalogSide(bool editRight)
    {
        _analogEditingRight = editRight;
        RenderAnalogSwitchControls();
    }

    private void SetAnalogActuation(int lvl)
    {
        UpdateActiveAnalogConfig(c => c with { Actuation = lvl });
        RenderAnalogSwitchControls();
        CommitAnalogSwitchUpdate(immediate: true);
    }

    private void OnAnalogActSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_binding) return;
        int lvl = Math.Clamp((int)Math.Round(e.NewValue), 1, _caps?.AnalogMaxActuation ?? 10);
        UpdateActiveAnalogConfig(c => c with { Actuation = lvl });
        RenderAnalogSwitchControls();
        CommitAnalogSwitchUpdate(immediate: false);
    }

    private void SetAnalogRtEnabled(bool enabled)
    {
        UpdateActiveAnalogConfig(c => c with
        {
            RapidTriggerEnabled = enabled,
            RapidTrigger = Math.Max(1, c.RapidTrigger),
        });
        RenderAnalogSwitchControls();
        CommitAnalogSwitchUpdate(immediate: true);
    }

    private void SetAnalogRtSensitivity(int lvl)
    {
        UpdateActiveAnalogConfig(c => c with { RapidTriggerEnabled = true, RapidTrigger = lvl });
        RenderAnalogSwitchControls();
        CommitAnalogSwitchUpdate(immediate: true);
    }

    private void SetAnalogDiscreteHaptics(int level)
    {
        UpdateActiveAnalogConfig(c => c with { HapticsEnabled = level > 0, Haptics = level });
        RenderAnalogSwitchControls();
        CommitAnalogSwitchUpdate(immediate: true);
    }

    private void SetAnalogHapticsEnabled(bool enabled)
    {
        UpdateActiveAnalogConfig(c => c with { HapticsEnabled = enabled });
        RenderAnalogSwitchControls();
        CommitAnalogSwitchUpdate(immediate: true);
    }

    private void OnAnalogHapSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_binding) return;
        int val = Math.Clamp((int)Math.Round(e.NewValue), 0, _caps?.AnalogMaxHaptics ?? 100);
        UpdateActiveAnalogConfig(c => c with { HapticsEnabled = true, Haptics = val });
        RenderAnalogSwitchControls();
        CommitAnalogSwitchUpdate(immediate: false);
    }

    private void OnAnalogSliderReleased(object? sender, PointerReleasedEventArgs e) => FlushDebouncedUpdate();

    private void OnApplyAnalog(object? sender, RoutedEventArgs e) => CommitAnalogSwitchUpdate(immediate: true);

    private void CommitAnalogSwitchUpdate(bool immediate)
    {
        var update = new DeviceTuningUpdate
        {
            AnalogSwitches = new AnalogSwitchUpdate(_analogIndependent, _leftAnalog, _rightAnalog),
        };
        if (immediate)
        {
            _debounceTimer.Stop();
            _debouncedPending = null;
            _ = ApplyUpdateAsync(update);
        }
        else
        {
            ScheduleDebouncedUpdate(update);
        }
    }

}
