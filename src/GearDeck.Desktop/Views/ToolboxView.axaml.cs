using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using GearDeck.Desktop.Controls;
using GearDeck.Desktop.Services;

namespace GearDeck.Desktop.Views;

/// <summary>外设性能测试工具箱：鼠标回报率/抖动测试、双击故障检测、全键无冲与 FPS 急停分析。</summary>
public partial class ToolboxView : UserControl
{
    private readonly PollingRateAnalyzer _pollingAnalyzer = new();
    private readonly DoubleClickAnalyzer _doubleClickAnalyzer = new();
    private readonly CounterStrafeAnalyzer _strafeAnalyzer = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly HashSet<string> _pressedKeys = new(StringComparer.OrdinalIgnoreCase);
    private int _maxConcurrentKeys;
    private bool _suppressLayoutSelection;
    private bool _userManuallySelectedLayout;
    private string? _lastDetectedKeyboardId;
    private bool _devicesSubscribed;

    public ToolboxView()
    {
        InitializeComponent();

        TabPollingBtn.Click += (_, _) => SwitchTab("polling");
        TabDoubleClickBtn.Click += (_, _) => SwitchTab("doubleclick");
        TabNkroStrafeBtn.Click += (_, _) => SwitchTab("nkro");

        PollingTestPad.PointerMoved += OnPollingPointerMoved;
        ResetPollingBtn.Click += (_, _) =>
        {
            _pollingAnalyzer.Reset();
            PollingCurrentText.Text = "0 Hz";
            PollingPeakText.Text = "0 Hz";
            PollingAvgText.Text = "0 Hz";
            PollingIntervalText.Text = "0.00 ms";
            PollingJitterText.Text = "0.00 ms";
            PollingChartCanvas.Children.Clear();
        };

        DoubleClickPad.PointerPressed += OnDoubleClickPadPressed;
        ResetDoubleClickBtn.Click += (_, _) =>
        {
            _doubleClickAnalyzer.Reset();
            DoubleClickLastHintText.Text = "等待第一次点击…";
            RenderDoubleClickStats();
        };

        ToolboxLayoutCombo.ItemsSource = KeyboardLayoutCatalog.All;
        ToolboxLayoutCombo.SelectionChanged += (_, _) =>
        {
            if (ToolboxLayoutCombo.SelectedItem is KeyboardLayoutDescriptor layout)
            {
                if (!_suppressLayoutSelection)
                    _userManuallySelectedLayout = true;
                NkroCanvas.SetLayout(layout);
                NkroCanvas.SetDisplayMode(KeyboardMatrixDisplayMode.Nkro);
                if (!_suppressLayoutSelection)
                {
                    var activeKb = KeyboardLayoutCatalog.SelectActiveKeyboard(App.Devices.LastSnapshot());
                    var detected = activeKb != null ? KeyboardLayoutCatalog.ResolveDefaultLayout(activeKb) : null;
                    UpdateActiveKeyboardStatusText(activeKb, detected);
                }
            }
        };

        NkroCanvas.MultiSelectEnabled = false;
        SyncActiveKeyboardLayout(force: true);

        Loaded += (_, _) =>
        {
            if (!_devicesSubscribed)
            {
                App.Devices.DevicesUpdated += OnDevicesUpdated;
                _devicesSubscribed = true;
            }
            SyncActiveKeyboardLayout(force: false);
        };
        Unloaded += (_, _) =>
        {
            if (_devicesSubscribed)
            {
                App.Devices.DevicesUpdated -= OnDevicesUpdated;
                _devicesSubscribed = false;
            }
        };

        ResetNkroBtn.Click += (_, _) =>
        {
            _pressedKeys.Clear();
            _maxConcurrentKeys = 0;
            _strafeAnalyzer.Reset();
            NkroCanvas.SetPressedKeys([]);
            UpdateNkroAndStrafeUi();
        };

        Focusable = true;
        KeyDown += OnToolboxKeyDown;
        KeyUp += OnToolboxKeyUp;
        RenderDoubleClickStats();
    }

    private void SwitchTab(string tab)
    {
        PanelPolling.IsVisible = tab == "polling";
        PanelDoubleClick.IsVisible = tab == "doubleclick";
        PanelNkroStrafe.IsVisible = tab == "nkro";

        SetTabAccent(TabPollingBtn, tab == "polling");
        SetTabAccent(TabDoubleClickBtn, tab == "doubleclick");
        SetTabAccent(TabNkroStrafeBtn, tab == "nkro");

        if (tab == "nkro")
        {
            SyncActiveKeyboardLayout(force: false);
            Focus();
        }
    }

    private void OnDevicesUpdated(IReadOnlyList<PeripheralDevice> devices)
    {
        Dispatcher.UIThread.Post(() => SyncActiveKeyboardLayout(devices, force: false));
    }

    private void SyncActiveKeyboardLayout(IReadOnlyList<PeripheralDevice>? snapshot = null, bool force = false)
    {
        var devices = snapshot ?? App.Devices.LastSnapshot();
        var activeKb = KeyboardLayoutCatalog.SelectActiveKeyboard(devices);
        KeyboardLayoutDescriptor detectedLayout;
        if (activeKb != null &&
            App.Settings.Current.PreferredKeyboardLayoutByDevice.TryGetValue(activeKb.Id, out string? savedLayoutId) &&
            !string.IsNullOrWhiteSpace(savedLayoutId))
        {
            detectedLayout = KeyboardLayoutCatalog.GetById(savedLayoutId);
        }
        else
        {
            detectedLayout = activeKb != null
                ? KeyboardLayoutCatalog.ResolveDefaultLayout(activeKb)
                : KeyboardLayoutCatalog.Ansi75;
        }

        if (!string.Equals(_lastDetectedKeyboardId, activeKb?.Id, StringComparison.OrdinalIgnoreCase))
        {
            _lastDetectedKeyboardId = activeKb?.Id;
            _userManuallySelectedLayout = false;
        }

        if (force || !_userManuallySelectedLayout)
        {
            _suppressLayoutSelection = true;
            ToolboxLayoutCombo.SelectedItem = detectedLayout;
            _suppressLayoutSelection = false;
            NkroCanvas.SetLayout(detectedLayout);
            NkroCanvas.SetDisplayMode(KeyboardMatrixDisplayMode.Nkro);
        }

        UpdateActiveKeyboardStatusText(activeKb, detectedLayout);
    }

    private void UpdateActiveKeyboardStatusText(PeripheralDevice? activeKb, KeyboardLayoutDescriptor? detectedLayout = null)
    {
        var activeLayout = NkroCanvas.Layout;
        if (activeKb == null)
        {
            NkroActiveKeyboardText.Text = $"未检测到在用外接键盘，当前显示配列：{activeLayout.DisplayName}（可手动切换）";
            return;
        }

        bool isMagnetic = KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(activeKb);
        string kindLabel = isMagnetic ? "磁轴键盘" : "键盘";
        string modeLabel = _userManuallySelectedLayout
            ? $"手动切换为 {activeLayout.DisplayName}（设备默认 {detectedLayout?.DisplayName ?? activeLayout.DisplayName}）"
            : $"已自动匹配 {activeLayout.DisplayName}";
        NkroActiveKeyboardText.Text = $"当前在用{kindLabel}：{activeKb.Name} · {modeLabel}";
    }

    private static void SetTabAccent(Button btn, bool active)
    {
        if (active)
        {
            if (!btn.Classes.Contains("accent"))
                btn.Classes.Add("accent");
        }
        else
        {
            btn.Classes.Remove("accent");
        }
    }

    private void OnPollingPointerMoved(object? sender, PointerEventArgs e)
    {
        double nowMs = _clock.Elapsed.TotalMilliseconds;
        var stats = _pollingAnalyzer.RecordSample(nowMs);

        PollingCurrentText.Text = $"{stats.CurrentHz:0} Hz";
        PollingPeakText.Text = $"{stats.PeakHz:0} Hz";
        PollingAvgText.Text = $"{stats.AverageHz:0} Hz";
        PollingIntervalText.Text = string.Create(CultureInfo.InvariantCulture, $"{stats.AvgIntervalMs:0.00} ms");
        PollingJitterText.Text = string.Create(CultureInfo.InvariantCulture, $"{stats.JitterMs:0.00} ms");
        DrawPollingChart(stats.RecentHzHistory, Math.Max(1000.0, stats.PeakHz));
    }

    private void DrawPollingChart(IReadOnlyList<double> history, double scaleMax)
    {
        double w = PollingChartCanvas.Bounds.Width;
        double h = PollingChartCanvas.Bounds.Height;
        if (w <= 10 || h <= 10 || history.Count < 2)
            return;

        PollingChartCanvas.Children.Clear();
        var pts = new Points();
        double stepX = w / Math.Max(1, history.Count - 1);
        for (int i = 0; i < history.Count; i++)
        {
            double x = i * stepX;
            double ratio = Math.Clamp(history[i] / scaleMax, 0.0, 1.0);
            double y = h - 10 - ratio * (h - 24);
            pts.Add(new Point(x, y));
        }

        PollingChartCanvas.Children.Add(new Polyline
        {
            Points = pts,
            Stroke = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            StrokeThickness = 2.0,
        });
    }

    private void OnDoubleClickPadPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(DoubleClickPad).Properties;
        string btnName = props.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => "左键 (LMB)",
            PointerUpdateKind.RightButtonPressed => "右键 (RMB)",
            PointerUpdateKind.MiddleButtonPressed => "中键 (MMB)",
            PointerUpdateKind.XButton1Pressed => "侧键 1 (X1)",
            PointerUpdateKind.XButton2Pressed => "侧键 2 (X2)",
            _ => "左键 (LMB)",
        };

        var stat = _doubleClickAnalyzer.RecordClick(btnName, _clock.Elapsed.TotalMilliseconds);
        DoubleClickLastHintText.Text = stat.LastIntervalMs is { } last
            ? $"{btnName} 第 {stat.TotalClicks} 次点击 · 间隔 {last:0.0} ms{(last < _doubleClickAnalyzer.ThresholdMs ? "（⚠️ 疑似双击！）" : "")}"
            : $"{btnName} 第 {stat.TotalClicks} 次点击";
        RenderDoubleClickStats();
    }

    private void RenderDoubleClickStats()
    {
        DoubleClickStatsPanel.Children.Clear();
        var items = _doubleClickAnalyzer.Snapshot();
        if (items.Count == 0)
        {
            DoubleClickStatsPanel.Children.Add(new TextBlock
            {
                Text = "尚无点击记录，请在上方测试区域点击鼠标按键。",
                FontSize = 12,
                Opacity = 0.7,
            });
            return;
        }

        foreach (var item in items)
        {
            string warnColor = item.SuspectedDoubleClicks > 0 ? "#F87171" : "#34D399";
            string minText = item.MinIntervalMs is { } m ? $"{m:0.0} ms" : "--";
            string lastText = item.LastIntervalMs is { } l ? $"{l:0.0} ms" : "--";
            DoubleClickStatsPanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8),
                Background = new SolidColorBrush(Color.FromArgb(24, 148, 163, 184)),
                Child = new TextBlock
                {
                    FontSize = 13,
                    Foreground = Brush.Parse(warnColor),
                    Text = $"{item.ButtonName}：总点击 {item.TotalClicks} 次 · 疑似双击 {item.SuspectedDoubleClicks} 次 · 最短间隔 {minText} · 最近间隔 {lastText}",
                },
            });
        }
    }

    private void OnToolboxKeyDown(object? sender, KeyEventArgs e)
    {
        if (!PanelNkroStrafe.IsVisible)
            return;
        string? keyId = KeyboardStudioView.ResolveAvaloniaKeyToLayoutId(e.Key, NkroCanvas.Layout);
        if (keyId == null) return;

        if (_pressedKeys.Add(keyId))
        {
            if (_pressedKeys.Count > _maxConcurrentKeys)
                _maxConcurrentKeys = _pressedKeys.Count;
            _strafeAnalyzer.RecordKeyDownTracked(keyId, _clock.Elapsed.TotalMilliseconds);
            NkroCanvas.SetPressedKeys(_pressedKeys);
            UpdateNkroAndStrafeUi();
        }
    }

    private void OnToolboxKeyUp(object? sender, KeyEventArgs e)
    {
        if (!PanelNkroStrafe.IsVisible)
            return;
        string? keyId = KeyboardStudioView.ResolveAvaloniaKeyToLayoutId(e.Key, NkroCanvas.Layout);
        if (keyId == null) return;

        if (_pressedKeys.Remove(keyId))
        {
            _strafeAnalyzer.RecordKeyUp(keyId, _clock.Elapsed.TotalMilliseconds);
            NkroCanvas.SetPressedKeys(_pressedKeys);
            UpdateNkroAndStrafeUi();
        }
    }

    private void UpdateNkroAndStrafeUi()
    {
        NkroMaxText.Text = $"{_maxConcurrentKeys} 键";
        NkroPressedListText.Text = _pressedKeys.Count == 0
            ? "当前按下的键：无"
            : $"当前按下的键 ({_pressedKeys.Count})：{string.Join(" + ", _pressedKeys.Select(k => k.ToUpperInvariant()))}";

        var stats = _strafeAnalyzer.Snapshot();
        if (stats.SampleCount == 0 || stats.Latest == null)
        {
            StrafeLatestText.Text = "-- ms";
            StrafeAvgText.Text = "-- ms";
            StrafePerfectText.Text = "-- %";
            return;
        }

        string tag = stats.Latest.IsOverlap ? "重叠" : "空档";
        StrafeLatestText.Text = string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(stats.Latest.SignedDeltaMs):0.0} ms ({tag})");
        StrafeAvgText.Text = string.Create(CultureInfo.InvariantCulture, $"{stats.AvgAbsDeltaMs:0.0} ms");
        StrafePerfectText.Text = string.Create(CultureInfo.InvariantCulture, $"{stats.PerfectRatePercent:0} %");
    }
}
