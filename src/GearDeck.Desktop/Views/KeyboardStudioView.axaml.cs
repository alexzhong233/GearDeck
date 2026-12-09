using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using GearDeck.Core;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using GearDeck.Desktop.Controls;
using GearDeck.Desktop.Services;
using GearDeck.Desktop.Windows;

namespace GearDeck.Desktop.Views;

/// <summary>
/// 通用键盘控制工作台：自动区分磁轴键盘（开放单键/成组 RT 与预设）与普通机械键盘（直显数组与硬件驱动）。
/// </summary>
public partial class KeyboardStudioView : UserControl
{
    private readonly string _deviceId;
    private readonly bool _isLeobog;
    private readonly bool _isMelGeek;
    private readonly CounterStrafeAnalyzer _strafeAnalyzer = new();
    private KeyboardStudioCapabilities? _studioCaps;
    private KeyboardLayoutDescriptor _layout = KeyboardLayoutCatalog.Ansi75;
    private MagneticRtProfile _activeProfile = new();
    private LeobogHi98View? _leobogView;
    private string _leobogActiveTab = "keymap";
    private string _baseSubtitle = string.Empty;
    private bool _binding;
    private bool _hasMagnetic;
    private bool _initialTabChosen;

    public KeyboardStudioView() : this(string.Empty) { }

    public KeyboardStudioView(string deviceId)
    {
        _deviceId = deviceId;
        _isLeobog = _deviceId.StartsWith("leobog:", StringComparison.OrdinalIgnoreCase);
        _isMelGeek = _deviceId.StartsWith("melgeek:", StringComparison.OrdinalIgnoreCase);
        InitializeComponent();

        LayoutCombo.ItemsSource = KeyboardLayoutCatalog.All;
        LayoutCombo.SelectionChanged += OnLayoutComboChanged;
        BackBtn.Click += (_, _) => MainWindow.Instance?.OpenDevicesPage();
        RenameDeviceBtn.Click += async (_, _) => await RenameCurrentDeviceAsync();
        PickImageBtn.Click += async (_, _) => await PickCurrentDeviceImageAsync();
        PinTaskbarBtn.Click += (_, _) => PinCurrentKeyboardToBar();
        ToolTip.SetTip(PinTaskbarBtn, OperatingSystem.IsMacOS() ? "固定到菜单栏" : "固定到任务栏");
        OpenOverlayBtn.Click += (_, _) => KeymapOverlayWindow.ShowFor(_deviceId);
        ShareProfileBtn.Click += async (_, _) => await OpenUniversalShareDialogAsync();
        ConnectionStatusBtn.Click += async (_, _) =>
        {
            if (_leobogView != null)
                await _leobogView.RefreshBatteryFromStudioAsync();
            else
                await InitializeAsync();
        };
        RefreshStudioBtn.Click += async (_, _) =>
        {
            if (_leobogView != null)
                await _leobogView.RefreshFromStudioAsync();
            await InitializeAsync();
        };

        TabMagneticBtn.Click += (_, _) => SwitchTab("magnetic");
        TabHardwareBtn.Click += (_, _) => SwitchTab("hardware");
        TabLeobogKeymapBtn.Click += (_, _) => SwitchTab("leobog-keymap");
        TabLeobogRgbBtn.Click += (_, _) => SwitchTab("leobog-rgb");
        TabLeobogSettingsBtn.Click += (_, _) => SwitchTab("leobog-settings");
        TabLeobogDiagBtn.Click += (_, _) => SwitchTab("leobog-diagnostics");

        WireMagneticRtEvents();
        WireHardwareAndPowerSaveEvents();
        WireMelGeekEvents();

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
            if (_isLeobog)
                _layout = KeyboardLayoutCatalog.Ansi98;
            else if (_isMelGeek)
                _layout = KeyboardLayoutCatalog.MelGeekMade90;
            else if (settings.PreferredKeyboardLayoutByDevice.TryGetValue(_deviceId, out string? savedLayoutId))
                _layout = KeyboardLayoutCatalog.GetById(savedLayoutId);
            else
                _layout = KeyboardLayoutCatalog.ResolveDefaultLayout(dev);

            LayoutCombo.SelectedItem = _layout;
            bool lockLayout = _isLeobog || _isMelGeek;
            LayoutCombo.IsVisible = !lockLayout;
            LayoutCombo.IsEnabled = !lockLayout;
            ToolTip.SetTip(LayoutCombo, _isLeobog
                ? "当前设备采用 101 键 98% 硬件矩阵"
                : _isMelGeek
                    ? "当前设备采用 MADE90 97 键硬件矩阵"
                    : "切换用于显示与分组选取的物理键盘配列");
            StudioCanvas.SetLayout(_layout);
            KeymapPreviewCanvas.SetLayout(_layout);
            KeymapPreviewCanvas.SetDisplayMode(KeyboardMatrixDisplayMode.Keymap);

            DeviceTitleText.Text = dev != null
                ? (settings.DeviceCustomNames.TryGetValue(dev.Id, out string? customName) && !string.IsNullOrWhiteSpace(customName) ? customName : dev.Name)
                : "通用键盘工作台";
            string transportText = string.IsNullOrWhiteSpace(dev?.Transport) ? "" : $" · {dev.Transport}";
            _baseSubtitle = $"{dev?.Provider ?? "Keyboard"}{transportText} · {_layout.FormFactorLabel}";
            DeviceSubtitleText.Text = _baseSubtitle;
        }
        finally
        {
            _binding = false;
        }

        if (_isLeobog)
        {
            _hasMagnetic = false;
            MagneticBadge.IsVisible = false;
            OpenOverlayBtn.IsVisible = true;
            TabMagneticBtn.IsVisible = false;
            TabHardwareBtn.IsVisible = false;
            PanelMagnetic.IsVisible = false;
            PanelHardware.IsVisible = false;

            TabLeobogKeymapBtn.IsVisible = true;
            TabLeobogRgbBtn.IsVisible = true;
            TabLeobogSettingsBtn.IsVisible = true;
            TabLeobogDiagBtn.IsVisible = true;
            StudioTabBar.IsVisible = true;
            LeobogContentHost.IsVisible = true;

            if (_leobogView == null)
            {
                _leobogView = new LeobogHi98View(_deviceId, embeddedInStudio: true);
                _leobogView.StudioHeaderChanged += ApplyLeobogHeaderSnapshot;
                LeobogContentHost.Content = _leobogView;
            }
            ApplyLeobogHeaderSnapshot(_leobogView.GetHeaderSnapshot());

            if (!_initialTabChosen)
            {
                _initialTabChosen = true;
                SwitchTab("leobog-keymap");
            }
            else
            {
                SwitchTab($"leobog-{_leobogActiveTab}");
            }

            if (Loc.IsEnglish)
                Loc.ApplyToTree(this);
            return;
        }

        if (_isMelGeek)
        {
            await InitializeMelGeekAsync(dev);
            if (Loc.IsEnglish)
                Loc.ApplyToTree(this);
            return;
        }

        TabLeobogKeymapBtn.IsVisible = false;
        TabLeobogRgbBtn.IsVisible = false;
        TabLeobogSettingsBtn.IsVisible = false;
        TabLeobogDiagBtn.IsVisible = false;
        TabMelGeekKeymapBtn.IsVisible = false;
        TabMelGeekRgbBtn.IsVisible = false;
        PanelMelGeekKeymap.IsVisible = false;
        PanelMelGeekRgb.IsVisible = false;
        LeobogContentHost.IsVisible = false;
        WriteModeBadge.IsVisible = false;

        if (dev != null)
        {
            string connBadge = dev.BatteryPercent is { } pct
                ? $"{(string.IsNullOrWhiteSpace(dev.Transport) ? "无线" : dev.Transport.ToUpperInvariant())} · 电量 {pct}%"
                : (dev.Connected ? "已连接" : "离线");
            ConnectionStatusText.Text = connBadge;
            ConnectionStatusBtn.Background = new SolidColorBrush(dev.Connected
                ? Color.FromArgb(40, 16, 185, 129)
                : Color.FromArgb(40, 148, 163, 184));
            ConnectionStatusText.Foreground = new SolidColorBrush(dev.Connected
                ? Color.FromRgb(52, 211, 153)
                : Color.FromRgb(148, 163, 184));
            ConnectionStatusBtn.IsVisible = true;
        }
        else
        {
            ConnectionStatusBtn.IsVisible = false;
        }

        _studioCaps = await App.Devices.QueryKeyboardStudioCapabilitiesAsync(_deviceId, dev);
        _hasMagnetic = KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(dev, _studioCaps.Magnetic);

        MagneticBadge.IsVisible = _hasMagnetic;
        OpenOverlayBtn.IsVisible = true;
        TabMagneticBtn.IsVisible = _hasMagnetic;
        TabHardwareBtn.IsVisible = _hasMagnetic;
        StudioTabBar.IsVisible = _hasMagnetic;

        if (_hasMagnetic)
        {
            bool perKey = _studioCaps.Magnetic?.SupportsPerKeyRapidTrigger == true;
            MagneticBadgeText.Text = perKey ? "逐键磁轴 RT" : "全局 + 分组 RT";
            MagneticCapDescText.Text = _studioCaps.Magnetic?.Notes
                ?? "三层覆盖优先级：全局默认 < 成组 RT < 单键覆写；支持左键框选或 Ctrl+点击多选按键加入分组。";
            LoadProfilesForDevice();
        }
        else
        {
            PanelMagnetic.IsVisible = false;
        }

        BindGenericHardware(_studioCaps.BaseCapabilities, dev);

        if (!_initialTabChosen)
        {
            _initialTabChosen = true;
            SwitchTab(_hasMagnetic ? "magnetic" : "hardware");
        }
        else if (!_hasMagnetic)
        {
            SwitchTab("hardware");
        }

        if (Loc.IsEnglish)
            Loc.ApplyToTree(this);
    }

    private void ApplyLeobogHeaderSnapshot(LeobogStudioHeaderSnapshot state)
    {
        ConnectionStatusBtn.IsVisible = true;
        ConnectionStatusText.Text = $"{state.TransportLabel} · {state.BatteryLabel}";
        ConnectionStatusBtn.Background = new SolidColorBrush(state.TransportBg);
        ConnectionStatusText.Foreground = new SolidColorBrush(state.TransportFg);

        WriteModeBadge.IsVisible = true;
        WriteModeBadgeText.Text = state.WriteModeLabel;
        WriteModeBadge.Background = new SolidColorBrush(state.CanWriteEeprom
            ? Color.FromArgb(40, 16, 185, 129)
            : Color.FromArgb(40, 251, 146, 60));
        WriteModeBadgeText.Foreground = new SolidColorBrush(state.CanWriteEeprom
            ? Color.FromRgb(52, 211, 153)
            : Color.FromRgb(253, 186, 116));

        DeviceSubtitleText.Text = state.IsBusy
            ? $"{_baseSubtitle} · 正在与键盘通信…"
            : _baseSubtitle;
    }

    private void SwitchTab(string tab)
    {
        if (_isLeobog)
        {
            string innerTab = tab switch
            {
                "leobog-rgb" or "rgb" => "rgb",
                "leobog-settings" or "settings" or "hardware" => "settings",
                "leobog-diagnostics" or "diagnostics" => "diagnostics",
                _ => "keymap",
            };
            _leobogActiveTab = innerTab;
            PanelMagnetic.IsVisible = false;
            PanelHardware.IsVisible = false;
            LeobogContentHost.IsVisible = true;

            SetTabAccent(TabLeobogKeymapBtn, innerTab == "keymap");
            SetTabAccent(TabLeobogRgbBtn, innerTab == "rgb");
            SetTabAccent(TabLeobogSettingsBtn, innerTab == "settings");
            SetTabAccent(TabLeobogDiagBtn, innerTab == "diagnostics");

            _leobogView?.SelectStudioTab(innerTab);
            return;
        }

        if (_isMelGeek)
        {
            string activeTab = tab is "melgeek-rgb" or "hardware" ? tab : "melgeek-keymap";
            _melGeekActiveTab = activeTab;
            LeobogContentHost.IsVisible = false;
            PanelMagnetic.IsVisible = false;
            PanelMelGeekKeymap.IsVisible = activeTab == "melgeek-keymap";
            PanelMelGeekRgb.IsVisible = activeTab == "melgeek-rgb";
            PanelHardware.IsVisible = activeTab == "hardware";

            SetTabAccent(TabMelGeekKeymapBtn, activeTab == "melgeek-keymap");
            SetTabAccent(TabMelGeekRgbBtn, activeTab == "melgeek-rgb");
            SetTabAccent(TabHardwareBtn, activeTab == "hardware");
            return;
        }

        if (!_hasMagnetic && tab == "magnetic")
            tab = "hardware";

        PanelMelGeekKeymap.IsVisible = false;
        PanelMelGeekRgb.IsVisible = false;
        LeobogContentHost.IsVisible = false;
        PanelMagnetic.IsVisible = _hasMagnetic && tab == "magnetic";
        PanelHardware.IsVisible = tab == "hardware";

        SetTabAccent(TabMagneticBtn, tab == "magnetic");
        SetTabAccent(TabHardwareBtn, tab == "hardware");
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
        if (_hasMagnetic)
            _activeProfile.LayoutId = layout.LayoutId;
        App.Settings.Save();

        StudioCanvas.SetLayout(layout);
        KeymapPreviewCanvas.SetLayout(layout);
        if (_hasMagnetic)
            StudioCanvas.SetMagneticProfile(_activeProfile);

        var dev = App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        string transportText = string.IsNullOrWhiteSpace(dev?.Transport) ? "" : $" · {dev.Transport}";
        DeviceSubtitleText.Text = $"{dev?.Provider ?? "Keyboard"}{transportText} · {layout.FormFactorLabel}";
    }

    private async Task RenameCurrentDeviceAsync()
    {
        if (string.IsNullOrWhiteSpace(_deviceId) || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var currentDev = App.LastDevices.FirstOrDefault(x => string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        if (currentDev == null)
            return;

        var box = new TextBox
        {
            Text = currentDev.Name,
            Watermark = "输入自定义名称或绑定真实设备型号",
        };
        var dialog = new ContentDialog
        {
            Title = "重命名 / 绑定设备真实型号",
            Content = box,
            PrimaryButtonText = "保存",
            SecondaryButtonText = "恢复默认",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };

        var result = await dialog.ShowAsync(owner);
        if (result == ContentDialogResult.Primary)
        {
            string nextName = (box.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(nextName)) return;
            App.Settings.Current.DeviceCustomNames[_deviceId] = nextName;
            ReceiverModelRegistry.SetCustomName(_deviceId, nextName);
            App.Settings.Save();
            currentDev.Name = nextName;
            DeviceTitleText.Text = nextName;
            App.RefreshWidget();
            _ = DeviceImageService.EnsureAutoCloudImagesAsync([currentDev], forceRecheck: true);
            MainWindow.ShowToast($"已将设备名称更新为「{nextName}」。", InfoBarSeverity.Success);
        }
        else if (result == ContentDialogResult.Secondary)
        {
            App.Settings.Current.DeviceCustomNames.Remove(_deviceId);
            ReceiverModelRegistry.SetCustomName(_deviceId, null);
            App.Settings.Save();
            App.RequestRefresh();
            MainWindow.ShowToast("已恢复默认设备名称。", InfoBarSeverity.Informational);
        }
    }

    private async Task PickCurrentDeviceImageAsync()
    {
        if (string.IsNullOrWhiteSpace(_deviceId) || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var dev = App.LastDevices.FirstOrDefault(x => string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        if (dev == null)
            return;
        if (await DeviceImagePickerDialog.ShowAsync(owner, dev))
            App.RefreshWidget();
    }

    private void PinCurrentKeyboardToBar()
    {
        if (string.IsNullOrWhiteSpace(_deviceId))
            return;
        const string groupId = "builtin:keyboard";
        App.Settings.Current.RemovedBuiltinGroups?.RemoveAll(x => string.Equals(x, groupId, StringComparison.OrdinalIgnoreCase));
        App.Settings.EnsureDefaults();
        var cfg = App.Settings.Current.TaskbarGroups.FirstOrDefault(g => g.GroupId == groupId);
        if (cfg == null)
        {
            cfg = new TaskbarGroupConfig { GroupId = groupId, Visible = true };
            App.Settings.Current.TaskbarGroups.Add(cfg);
        }
        cfg.Visible = true;
        cfg.DefaultDeviceId = _deviceId;
        App.Settings.Current.WidgetVisible = true;
        App.Settings.Save();
        App.RefreshWidget();
        MainWindow.ShowToast(OperatingSystem.IsMacOS() ? "已固定到菜单栏对应分组。" : "已固定到任务栏对应分组。", InfoBarSeverity.Success);
    }

    private async Task OpenUniversalShareDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var dev = App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        var baseCaps = _studioCaps?.BaseCapabilities ?? await App.Devices.QueryCapabilitiesAsync(_deviceId);
        await DeviceProfileShareDialog.ShowAsync(
            owner,
            dev,
            baseCaps,
            activeMagnetic: _hasMagnetic ? _activeProfile : null,
            onMagneticImported: imported =>
            {
                if (!_hasMagnetic) return;
                _activeProfile = imported;
                LoadProfilesForDevice();
                SwitchTab("magnetic");
            },
            onHardwareApplied: updatedCaps =>
            {
                if (_studioCaps != null)
                {
                    _studioCaps.BaseCapabilities = updatedCaps;
                    BindGenericHardware(updatedCaps, dev);
                }
            });
    }

    private void OnStudioKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_hasMagnetic || !PanelMagnetic.IsVisible || e.Source is TextBox)
            return;
        string? keyId = MapAvaloniaKeyToId(e.Key);
        if (keyId == null) return;
        _strafeAnalyzer.RecordKeyDownTracked(keyId, Environment.TickCount64);
    }

    private void OnStudioKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_hasMagnetic || !PanelMagnetic.IsVisible || e.Source is TextBox)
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

    internal static string? ResolveAvaloniaKeyToLayoutId(Key key, KeyboardLayoutDescriptor? layout)
    {
        if (layout != null)
        {
            string[]? candidates = key switch
            {
                Key.Back => ["bsp", "backspace"],
                Key.CapsLock => ["caps", "capslock"],
                Key.Delete => ["del", "delete"],
                Key.Insert => ["ins", "insert"],
                Key.OemPipe => ["bslash", "backslash"],
                Key.Divide => ["numdiv", "num_slash"],
                Key.Multiply => ["nummul", "num_star"],
                Key.Subtract => ["numsub", "num_minus"],
                Key.Add => ["numadd", "num_plus"],
                Key.Decimal => ["numdot", "num_dot"],
                _ => null,
            };
            if (candidates != null)
            {
                foreach (string candidate in candidates)
                {
                    if (layout.FindKey(candidate) != null)
                        return candidate;
                }
            }

            if (key is Key.D0 or Key.D1 or Key.D2 or Key.D3 or Key.D4 or Key.D5 or Key.D6 or Key.D7 or Key.D8 or Key.D9)
            {
                string numKey = key.ToString()[1..];
                if (layout.FindKey(numKey) != null)
                    return numKey;
            }
        }

        return MapAvaloniaKeyToId(key);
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
        Key.F1 => "f1",
        Key.F2 => "f2",
        Key.F3 => "f3",
        Key.F4 => "f4",
        Key.F5 => "f5",
        Key.F6 => "f6",
        Key.F7 => "f7",
        Key.F8 => "f8",
        Key.F9 => "f9",
        Key.F10 => "f10",
        Key.F11 => "f11",
        Key.F12 => "f12",
        Key.OemTilde => "grave",
        Key.OemMinus => "minus",
        Key.OemPlus => "equal",
        Key.OemOpenBrackets => "lbracket",
        Key.OemCloseBrackets => "rbracket",
        Key.OemPipe => "bslash",
        Key.OemSemicolon => "semicolon",
        Key.OemQuotes => "quote",
        Key.OemComma => "comma",
        Key.OemPeriod => "period",
        Key.OemQuestion => "slash",
        Key.Space => "space",
        Key.LeftShift => "lshift",
        Key.RightShift => "rshift",
        Key.LeftCtrl => "lctrl",
        Key.RightCtrl => "rctrl",
        Key.LeftAlt => "lalt",
        Key.RightAlt => "ralt",
        Key.LWin => "lwin",
        Key.RWin => "rwin",
        Key.CapsLock => "caps",
        Key.Tab => "tab",
        Key.Escape => "esc",
        Key.Enter => "enter",
        Key.Back => "bsp",
        Key.Delete => "del",
        Key.Insert => "ins",
        Key.Home => "home",
        Key.End => "end",
        Key.PageUp => "pgup",
        Key.PageDown => "pgdn",
        Key.PrintScreen => "prtsc",
        Key.Scroll => "scrlk",
        Key.Pause => "pause",
        Key.NumLock => "numlock",
        Key.NumPad0 => "num0",
        Key.NumPad1 => "num1",
        Key.NumPad2 => "num2",
        Key.NumPad3 => "num3",
        Key.NumPad4 => "num4",
        Key.NumPad5 => "num5",
        Key.NumPad6 => "num6",
        Key.NumPad7 => "num7",
        Key.NumPad8 => "num8",
        Key.NumPad9 => "num9",
        Key.Divide => "numdiv",
        Key.Multiply => "nummul",
        Key.Subtract => "numsub",
        Key.Add => "numadd",
        Key.Decimal => "numdot",
        Key.Up => "up",
        Key.Down => "down",
        Key.Left => "left",
        Key.Right => "right",
        _ => null,
    };
}
