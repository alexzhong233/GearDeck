using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using GearDeck.Desktop.Controls;
using GearDeck.Desktop.Services;
using GearDeck.Desktop.Windows;

namespace GearDeck.Desktop.Views;

/// <summary>
/// 通用键盘控制工作台：兼容全品牌键盘（含完整嵌入 LEOBOG 驱动与通用磁轴单键/成组 RT）。
/// </summary>
public partial class KeyboardStudioView : UserControl
{
    private readonly string _deviceId;
    private readonly CounterStrafeAnalyzer _strafeAnalyzer = new();
    private KeyboardStudioCapabilities? _studioCaps;
    private KeyboardLayoutDescriptor _layout = KeyboardLayoutCatalog.Ansi75;
    private MagneticRtProfile _activeProfile = new();
    private LeobogHi98View? _embeddedLeobogView;
    private bool _binding;
    private bool _initialTabChosen;

    public KeyboardStudioView() : this(string.Empty) { }

    public KeyboardStudioView(string deviceId)
    {
        _deviceId = deviceId;
        InitializeComponent();

        LayoutCombo.ItemsSource = KeyboardLayoutCatalog.All;
        LayoutCombo.SelectionChanged += OnLayoutComboChanged;
        BackBtn.Click += (_, _) => MainWindow.Instance?.OpenDevicesPage();
        OpenOverlayBtn.Click += (_, _) => KeymapOverlayWindow.ShowFor(_deviceId);
        OpenClassicDetailBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_deviceId))
                MainWindow.Instance?.OpenClassicDeviceDetail(_deviceId);
        };
        RefreshStudioBtn.Click += async (_, _) => await InitializeAsync();

        TabMagneticBtn.Click += (_, _) => SwitchTab("magnetic");
        TabHardwareBtn.Click += (_, _) => SwitchTab("hardware");
        TabBackupBtn.Click += (_, _) => SwitchTab("backup");

        WireMagneticRtEvents();
        WireHardwareAndBackupEvents();

        StudioCanvas.SelectionChanged += OnCanvasSelectionChanged;
        KeyDown += OnStudioKeyDown;
        KeyUp += OnStudioKeyUp;
        Focusable = true;

        Loaded += async (_, _) => await InitializeAsync();
    }

    public async Task InitializeAsync()
    {
        var dev = App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        var settings = App.Settings.Current;

        _binding = true;
        try
        {
            if (settings.PreferredKeyboardLayoutByDevice.TryGetValue(_deviceId, out string? savedLayoutId))
                _layout = KeyboardLayoutCatalog.GetById(savedLayoutId);
            else
                _layout = KeyboardLayoutCatalog.ResolveDefaultLayout(dev);

            LayoutCombo.SelectedItem = _layout;
            StudioCanvas.SetLayout(_layout);
            KeymapPreviewCanvas.SetLayout(_layout);
            KeymapPreviewCanvas.SetDisplayMode(KeyboardMatrixDisplayMode.Keymap);

            DeviceTitleText.Text = dev != null
                ? (settings.DeviceCustomNames.TryGetValue(dev.Id, out string? customName) && !string.IsNullOrWhiteSpace(customName) ? customName : dev.Name)
                : "通用键盘工作台";
            string transportText = string.IsNullOrWhiteSpace(dev?.Transport) ? "" : $" · {dev.Transport}";
            DeviceSubtitleText.Text = $"{dev?.Provider ?? "Keyboard"}{transportText} · {_layout.FormFactorLabel}";
        }
        finally
        {
            _binding = false;
        }

        _studioCaps = await App.Devices.QueryKeyboardStudioCapabilitiesAsync(_deviceId, dev);
        bool isLeobog = _studioCaps.IsLeobog;
        bool isMagnetic = _studioCaps.Magnetic?.SupportsMagneticSwitches == true;

        MagneticBadge.IsVisible = isMagnetic;
        if (isMagnetic && _studioCaps.Magnetic != null)
        {
            MagneticBadgeText.Text = _studioCaps.Magnetic.SupportsPerKeyRapidTrigger ? "逐键磁轴 RT" : "全局 + 分组 RT";
            MagneticCapDescText.Text = _studioCaps.Magnetic.Notes
                ?? "三层覆盖优先级：全局默认 < 成组 RT < 单键覆写；支持左键框选或 Ctrl+点击多选按键加入分组。";
        }
        else if (isLeobog)
        {
            MagneticCapDescText.Text = "当前为 LEOBOG 机械轴键盘：本页可演练与管理磁轴分组方案（导出分享给磁轴设备），点击「按键与硬件驱动」可使用完整 101 键改键与 RGB 控制台。";
        }
        else
        {
            MagneticCapDescText.Text = "当前键盘为标准机械轴或尚未开放磁轴硬件协议，仍可在此设计/保存磁轴 RT 方案、训练急停或通过分享码跨机迁移。";
        }

        LoadProfilesForDevice();
        BindGenericHardware(_studioCaps.BaseCapabilities, isLeobog);

        if (!_initialTabChosen)
        {
            _initialTabChosen = true;
            if (isLeobog)
                SwitchTab("hardware");
            else if (isMagnetic)
                SwitchTab("magnetic");
            else
                SwitchTab("hardware");
        }

        if (Loc.IsEnglish)
            Loc.ApplyToTree(this);
    }

    private void SwitchTab(string tab)
    {
        PanelMagnetic.IsVisible = tab == "magnetic";
        PanelHardware.IsVisible = tab == "hardware";
        PanelBackup.IsVisible = tab == "backup";

        SetTabAccent(TabMagneticBtn, tab == "magnetic");
        SetTabAccent(TabHardwareBtn, tab == "hardware");
        SetTabAccent(TabBackupBtn, tab == "backup");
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

    private void OnLayoutComboChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_binding || LayoutCombo.SelectedItem is not KeyboardLayoutDescriptor layout)
            return;

        _layout = layout;
        App.Settings.Current.PreferredKeyboardLayoutByDevice[_deviceId] = layout.LayoutId;
        _activeProfile.LayoutId = layout.LayoutId;
        App.Settings.Save();

        StudioCanvas.SetLayout(layout);
        KeymapPreviewCanvas.SetLayout(layout);
        StudioCanvas.SetMagneticProfile(_activeProfile);
        DeviceSubtitleText.Text = $"{(_studioCaps?.BaseCapabilities != null ? "" : "")}{layout.FormFactorLabel}";
        var dev = App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        if (dev != null)
        {
            string transportText = string.IsNullOrWhiteSpace(dev.Transport) ? "" : $" · {dev.Transport}";
            DeviceSubtitleText.Text = $"{dev.Provider}{transportText} · {layout.FormFactorLabel}";
        }
    }

    private void OnStudioKeyDown(object? sender, KeyEventArgs e)
    {
        if (!PanelMagnetic.IsVisible || e.Source is TextBox)
            return;
        string? keyId = MapAvaloniaKeyToId(e.Key);
        if (keyId == null) return;
        _strafeAnalyzer.RecordKeyDownTracked(keyId, Environment.TickCount64);
    }

    private void OnStudioKeyUp(object? sender, KeyEventArgs e)
    {
        if (!PanelMagnetic.IsVisible || e.Source is TextBox)
            return;
        string? keyId = MapAvaloniaKeyToId(e.Key);
        if (keyId == null) return;
        _strafeAnalyzer.RecordKeyUp(keyId, Environment.TickCount64);
        UpdateStudioStrafeSummary();
    }

    private void UpdateStudioStrafeSummary()
    {
        var stats = _strafeAnalyzer.Snapshot();
        if (stats.SampleCount == 0 || stats.Latest == null)
        {
            StudioStrafeLiveText.Text = "等待按键测试中… 点击空白区后敲击 A/D 即可实时评估重叠/空档毫秒。";
            return;
        }
        string dirLabel = stats.Latest.IsOverlap ? "重叠" : "空档";
        StudioStrafeLiveText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"最近 {stats.Latest.PairLabel}：{Math.Abs(stats.Latest.SignedDeltaMs):0.0} ms（{dirLabel}） | 近 {stats.SampleCount} 次均值 {stats.AvgAbsDeltaMs:0.0} ms | 完美急停率 (≤15ms)：{stats.PerfectRatePercent:0}%");
    }

    internal static string? MapAvaloniaKeyToId(Key key) => key switch
    {
        Key.W => "w",
        Key.A => "a",
        Key.S => "s",
        Key.D => "d",
        Key.Q => "q",
        Key.E => "e",
        Key.R => "r",
        Key.F => "f",
        Key.Z => "z",
        Key.X => "x",
        Key.C => "c",
        Key.V => "v",
        Key.G => "g",
        Key.B => "b",
        Key.T => "t",
        Key.Y => "y",
        Key.U => "u",
        Key.I => "i",
        Key.O => "o",
        Key.P => "p",
        Key.H => "h",
        Key.J => "j",
        Key.K => "k",
        Key.L => "l",
        Key.N => "n",
        Key.M => "m",
        Key.D1 => "1",
        Key.D2 => "2",
        Key.D3 => "3",
        Key.D4 => "4",
        Key.D5 => "5",
        Key.D6 => "6",
        Key.D7 => "7",
        Key.D8 => "8",
        Key.D9 => "9",
        Key.D0 => "0",
        Key.Space => "space",
        Key.LeftShift => "lshift",
        Key.LeftCtrl => "lctrl",
        Key.LeftAlt => "lalt",
        Key.Tab => "tab",
        Key.Escape => "esc",
        Key.Enter => "enter",
        Key.Back => "bsp",
        Key.Up => "up",
        Key.Down => "down",
        Key.Left => "left",
        Key.Right => "right",
        _ => null,
    };
}
