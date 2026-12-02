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
    private static readonly int[] CommonDpiPresets = [400, 800, 1200, 1600, 2400, 3200, 6400];
    private static readonly int[] AutoWakeBackoffMs = [3000, 8000, 20000];

    private string _deviceId = string.Empty;
    private DeviceTuningCapabilities? _caps;
    private bool _binding;
    private bool _busy;
    private bool _pickingImage;
    private DeviceTuningUpdate? _queuedUpdate;
    private string _activeTab = "perf";
    private LocalDriverInfo? _localDriver;
    private WebDriverInfo? _webDriver;
    private int? _turboModeCode;

    private List<LodOption> _lodOptions = [];
    private bool _lodUsesDirectMm;
    private double _lodMinMm = 0.7;

    private readonly DispatcherTimer _debounceTimer;
    private DeviceTuningUpdate? _debouncedPending;

    private bool _analogModeInitialized;
    private bool _analogIndependent;
    private bool _analogEditingRight;
    private AnalogButtonConfig _leftAnalog = new(0, 4, true, 3, true, 4);
    private AnalogButtonConfig _rightAnalog = new(1, 4, true, 3, true, 4);
    private Border[] _leftBarSegments = [];
    private Border[] _rightBarSegments = [];
    private TextBlock? _leftBarSummary;
    private TextBlock? _rightBarSummary;
    private DispatcherTimer? _analogPressTimer;
    private double _leftTravel;
    private double _rightTravel;
    private double _leftRtExtreme;
    private double _rightRtExtreme;
    private bool _leftTriggered;
    private bool _rightTriggered;
    private bool _macLeftPointerPressed;
    private bool _macRightPointerPressed;

    private bool _wakeOnMove = true;
    private int _autoWakeAttempts;
    private long _nextAutoWakeTick;
    private long _suppressPostBindUntilTick;

    public DeviceDetailView() : this(string.Empty) { }

    public DeviceDetailView(string deviceId)
    {
        _deviceId = deviceId ?? string.Empty;
        InitializeComponent();

        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _debounceTimer.Tick += (_, _) => FlushDebouncedUpdate();

        if (OperatingSystem.IsMacOS())
            ToolTip.SetTip(PinTaskbarBtn, "固定到菜单栏");

        WireEvents();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (App.Devices == null) return;

        App.Devices.DevicesUpdated += OnDevicesUpdated;
        DeviceImageService.ImagesUpdated += OnImagesUpdated;
        ExternalConfiguratorGuard.StateChanged += OnGuardStateChanged;
        RootShellGrid.PointerMoved += OnPagePointerMoved;

        if (!string.IsNullOrWhiteSpace(_deviceId))
        {
            _autoWakeAttempts = 0;
            _nextAutoWakeTick = Environment.TickCount64 + AutoWakeBackoffMs[0];
            ShowOverview();
            BindDeviceLowBatteryPolicy();
            RefreshDeviceSavedPresets();
            BindQuickMacroControls();
            SelectTab(_activeTab);
            _ = LoadCapabilitiesAsync();
        }
        UpdateCoexistenceBanner();
        UpdateAnalogPressTimerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (App.Devices != null)
            App.Devices.DevicesUpdated -= OnDevicesUpdated;
        DeviceImageService.ImagesUpdated -= OnImagesUpdated;
        ExternalConfiguratorGuard.StateChanged -= OnGuardStateChanged;
        RootShellGrid.PointerMoved -= OnPagePointerMoved;
        _debounceTimer.Stop();
        _debouncedPending = null;
        _queuedUpdate = null;
        _analogPressTimer?.Stop();
        MainWindow.HideToast();
        base.OnDetachedFromVisualTree(e);
    }

    private void WireEvents()
    {
        // XAML 已声明大部分事件处理器；此处只绑定 XAML 未声明的控件，避免重复订阅。
        BackBtn.Click += (_, _) => NavigateBack();
        ReadCapsBtn.Click += OnRetryProbe;
        ShareProfileBtn.Click += async (_, _) => await OpenShareDialogAsync();
        DeviceLowBatThresholdBox.ValueChanged += (_, _) => OnDeviceLowBatThresholdChanged();
        DeviceLowBatPollingCombo.SelectionChanged += (_, _) => OnDeviceLowBatPollingChanged();
        LocalDriverBtn.Click += (_, _) => LaunchLocalDriver();
        WebDriverBtn.Click += (_, _) => LaunchWebDriver();
        ResumeCoexistenceBtn.Click += (_, _) => ResumeCoexistence();

        TabPerfBtn.Click += (_, _) => SelectTab("perf");
        TabButtonsBtn.Click += (_, _) => SelectTab("buttons");
        TabAdvancedBtn.Click += (_, _) => SelectTab("advanced");

        DpiXBox.ValueChanged += (_, _) => OnDpiXBoxChanged();
        DpiYBox.ValueChanged += (_, _) => OnDpiYBoxChanged();

        WakeOnMoveSwitch.IsCheckedChanged += (_, _) =>
        {
            _wakeOnMove = WakeOnMoveSwitch.IsChecked == true;
            ShowStatus(_wakeOnMove ? "已开启移动唤醒：移动鼠标可自动尝试唤醒休眠设备。" : "已关闭移动唤醒。",
                InfoBarSeverity.Informational);
        };

        AnalogLinkBothBtn.Click += (_, _) => SetAnalogMode(independent: false);
        AnalogIndepBtn.Click += (_, _) => SetAnalogMode(independent: true);
        AnalogSelectLeftBtn.Click += (_, _) => SelectAnalogSide(editRight: false);
        AnalogSelectRightBtn.Click += (_, _) => SelectAnalogSide(editRight: true);
        AnalogRtOffBtn.Click += (_, _) => SetAnalogRtEnabled(false);
        AnalogRtOnBtn.Click += (_, _) => SetAnalogRtEnabled(true);
        AnalogHapOffBtn.Click += (_, _) => SetAnalogHapticsEnabled(false);
        AnalogHapOnBtn.Click += (_, _) => SetAnalogHapticsEnabled(true);
        ApplyAnalogBtn.Click += (_, _) => CommitAnalogSwitchUpdate(immediate: true);

        AnalogPressTestPad.PointerPressed += OnAnalogPressDown;
        AnalogPressTestPad.PointerCaptureLost += (_, _) =>
        {
            _macLeftPointerPressed = false;
            _macRightPointerPressed = false;
        };

        AsymLiftSlider.ValueChanged += OnAsymSliderChanged;
        AsymLandSlider.ValueChanged += OnAsymSliderChanged;
        LowBatSlider.ValueChanged += (_, _) =>
            LowBatValueText.Text = $"低于 {(int)Math.Round(LowBatSlider.Value)}% 提醒";
    }

    // ── 生命周期与状态 ───────────────────────────────────────────────────────────
    private void OnDevicesUpdated(IReadOnlyList<PeripheralDevice> devices) => App.UiPost(ShowOverview);
    private void OnImagesUpdated() => App.UiPost(ShowOverview);
    private void OnGuardStateChanged() => App.UiPost(UpdateCoexistenceBanner);

    private void NavigateBack()
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is MainWindow main)
            {
                main.OpenDevicesPage();
                return;
            }
            if (MainWindow.Instance != null)
            {
                MainWindow.Instance.OpenDevicesPage();
                return;
            }
            var window = TopLevel.GetTopLevel(this) as Window;
            var host = window?.GetVisualDescendants()
                .OfType<ContentControl>()
                .FirstOrDefault(c => string.Equals(c.Name, "PageHost", StringComparison.OrdinalIgnoreCase));
            if (host != null)
                host.Content = new DevicesView();
        }
        catch (Exception ex)
        {
            Diag.Log($"DeviceDetailView.NavigateBack 异常: {ex.Message}");
        }
    }

    private void SelectTab(string tabKey)
    {
        _activeTab = tabKey is "buttons" or "advanced" ? tabKey : "perf";
        PanelPerf.IsVisible = _activeTab == "perf";
        PanelButtons.IsVisible = _activeTab == "buttons";
        PanelAdvanced.IsVisible = _activeTab == "advanced";

        SetActiveButton(TabPerfBtn, _activeTab == "perf");
        SetActiveButton(TabButtonsBtn, _activeTab == "buttons");
        SetActiveButton(TabAdvancedBtn, _activeTab == "advanced");

        UpdateAnalogPressTimerState();
        if (_caps is { IsOnline: false } && FallbackCard.IsVisible)
            MainWindow.HideToast();
    }

    private static void SetActiveButton(Button button, bool active)
    {
        if (active) button.Classes.Add("accent");
        else button.Classes.Remove("accent");
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyText.IsVisible = busy;
        ReadCapsBtn.IsEnabled = !busy;
        ProbeAllSlotsBtn.IsEnabled = !busy && _caps is { IsOnline: true, OnboardProfileCount: > 1 };
    }

    private void ShowStatus(string message, InfoBarSeverity severity)
    {
        if (string.IsNullOrWhiteSpace(message))
            MainWindow.HideToast();
        else
            MainWindow.ShowToast(message, severity);
    }

    private void UpdateCoexistenceBanner()
    {
        bool active = ExternalConfiguratorGuard.IsBackgroundYieldActive(out var reason);
        CoexistenceBanner.IsVisible = active;
        if (active && !string.IsNullOrWhiteSpace(reason))
            CoexistenceText.Text = reason;
    }

    private void LaunchLocalDriver()
    {
        if (_localDriver == null) return;
        try
        {
            var res = VendorDriverLauncher.LaunchLocal(_localDriver);
            ShowStatus(res.Message, res.Launched ? InfoBarSeverity.Informational : InfoBarSeverity.Warning);
            UpdateCoexistenceBanner();
        }
        catch (Exception ex)
        {
            ShowStatus($"打开本地驱动失败：{ex.Message}", InfoBarSeverity.Error);
        }
    }

    private void LaunchWebDriver()
    {
        if (_webDriver == null) return;
        try
        {
            var res = VendorDriverLauncher.LaunchWeb(_webDriver);
            ShowStatus(res.Message, res.Launched ? InfoBarSeverity.Informational : InfoBarSeverity.Warning);
            UpdateCoexistenceBanner();
        }
        catch (Exception ex)
        {
            ShowStatus($"打开网页驱动失败：{ex.Message}", InfoBarSeverity.Error);
        }
    }

    private void ResumeCoexistence()
    {
        try
        {
            ExternalConfiguratorGuard.ResumeNow();
            UpdateCoexistenceBanner();
            _ = App.Devices.RefreshAsync(bypassCoexistenceGuard: true);
            _ = LoadCapabilitiesAsync();
            ShowStatus("已恢复 GearDeck 同步控制并重新读取设备参数。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus($"恢复同步失败：{ex.Message}", InfoBarSeverity.Error);
        }
    }

    // ── Hero 展示区 ──────────────────────────────────────────────────────────────
    private void ShowOverview()
    {
        try
        {
            var d = App.LastDevices.FirstOrDefault(x =>
                string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
            if (d == null)
            {
                TitleText.Text = "设备未找到";
                SubtitleText.Text = "可能已断开；回到总览刷新后再试";
                BatteryText.Text = "--";
                OverviewBatteryText.Text = "--";
                OverviewPerfText.Text = "--";
                OverviewProtocolText.Text = "--";
                LocalDriverBtn.IsVisible = false;
                WebDriverBtn.IsVisible = false;
                DriverButtonsPanel.IsVisible = false;
                AvatarHost.Children.Clear();
                return;
            }

            TitleText.Text = d.Name;
            SubtitleText.Text = $"设备 > {d.Provider} · {d.Transport} · {d.Kind}";

            var cached = App.Settings.GetLastKnownBattery(d.Id);
            var chip = BatteryHistoryHelper.BuildChipText(d, string.Empty, true, cached);
            string batText = !string.IsNullOrEmpty(chip.TextTop) && !string.IsNullOrEmpty(chip.TextBottom)
                ? $"{chip.TextTop}\n{chip.TextBottom}"
                : chip.Text;

            bool isTws = d.Kind == DeviceKind.Headset && (
                d.LeftEarPercent.HasValue || d.RightEarPercent.HasValue
                || (d.VendorId == 0x054C && d.ProductId == 0x0EC2)
                || (d.VendorId == 0x1038 && d.ProductId is 0x230A or 0x2317)
                || (cached != null && (cached.LeftEarPercent.HasValue || cached.RightEarPercent.HasValue)));

            if (isTws)
            {
                OverviewBatteryLabel.Text = "双耳 / 耳机盒";
                int? effL = d.LeftEarPercent ?? cached?.LeftEarPercent;
                int? effR = d.RightEarPercent ?? cached?.RightEarPercent;
                int? effCase = d.CaseBatteryPercent ?? cached?.CaseBatteryPercent;
                string earLine = $"L {(effL.HasValue ? $"{effL}%" : "--")}{(d.LeftEarCharging ? "⚡" : "")} · R {(effR.HasValue ? $"{effR}%" : "--")}{(d.RightEarCharging ? "⚡" : "")}";
                string caseLine = $"盒 {(effCase.HasValue ? $"{effCase}%" : "--")}{(d.CaseCharging ? "⚡" : "")}";
                OverviewBatteryText.Text = $"{earLine}\n{caseLine}";
                BatteryText.Text = effCase.HasValue ? $"{earLine}\n{caseLine}" : batText;
            }
            else if (d.CaseBatteryPercent.HasValue || cached?.CaseBatteryPercent.HasValue == true ||
                     d.Id.StartsWith("am:", StringComparison.OrdinalIgnoreCase))
            {
                OverviewBatteryLabel.Text = "鼠标 / 备用电池";
                int? effCase = d.CaseBatteryPercent ?? cached?.CaseBatteryPercent;
                string chg = d.CaseCharging ? "⚡" : "";
                OverviewBatteryText.Text = $"鼠标 {batText}\n备电 {(effCase.HasValue ? $"{effCase}%{chg}" : "--")}";
                BatteryText.Text = effCase.HasValue ? $"{batText}\n备 {effCase.Value}%{chg}" : batText;
            }
            else
            {
                OverviewBatteryLabel.Text = "电量 / 充电";
                BatteryText.Text = batText;
                OverviewBatteryText.Text = batText;
            }

            bool isSleepingState = d.IsSleeping || (_caps is { IsOnline: false } && _caps.DeviceId == d.Id);
            StateText.Text = d.State switch
            {
                BatteryState.Charging => "● 充电中 ⚡",
                BatteryState.FullyCharged => "● 已充满",
                _ => isSleepingState ? "○ 接收器已连接 · 休眠" : (d.Connected ? "● 在线" : "○ 离线"),
            };
            NoteText.Text = "";

            var links = VendorDriverCatalog.Resolve(d);
            _localDriver = links.Local;
            _webDriver = links.Web;
            LocalDriverBtn.IsVisible = _localDriver != null;
            if (_localDriver != null) LocalDriverBtnText.Text = _localDriver.DisplayName;
            WebDriverBtn.IsVisible = _webDriver != null;
            if (_webDriver != null) WebDriverBtnText.Text = _webDriver.DisplayName;
            DriverButtonsPanel.IsVisible = _localDriver != null || _webDriver != null;

            AvatarHost.Children.Clear();
            AvatarHost.Children.Add(CreateHeroDeviceVisual(d, 136));

            UpdateOverviewKpis(d, _caps);
            UpdateCoexistenceBanner();
        }
        catch (Exception ex)
        {
            Diag.Log($"ShowOverview 异常: {ex.Message}");
        }
    }

    /// <summary>Avalonia 版 UiBuilders.CreateHeroDeviceVisual：真实产品图优先，缺失时用纯文本符号兜底。</summary>
    private static Control CreateHeroDeviceVisual(PeripheralDevice device, double maxVisualSize = 168)
    {
        var source = DeviceImageService.LoadImageSource(device, maxVisualSize);
        if (source != null)
        {
            return new Image
            {
                Source = source,
                Stretch = Stretch.Uniform,
                MaxHeight = maxVisualSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        return new TextBlock
        {
            Text = FallbackGlyph(device.Kind),
            FontSize = Math.Max(28, maxVisualSize * 0.34),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static string FallbackGlyph(DeviceKind kind) => kind switch
    {
        DeviceKind.Keyboard => "⌨",
        DeviceKind.Headset => "♪",
        DeviceKind.Controller => "◉",
        _ => "▰",
    };

    private void UpdateOverviewKpis(PeripheralDevice d, DeviceTuningCapabilities? caps)
    {
        bool isDpiCapable = caps?.SupportsDpi == true || d.Kind == DeviceKind.Mouse;
        OverviewPerfLabel.Text = isDpiCapable ? "DPI / 回报率" : "连接方式";

        string vidPid = (d.VendorId, d.ProductId) is ({ } v, { } p) ? $"{v:X4}:{p:X4}" : "HID";
        string providerPart = string.IsNullOrWhiteSpace(d.Provider) ? "未知协议" : d.Provider;
        string layered = $"{vidPid} · {d.Kind} · {providerPart}";

        if (caps is { IsOnline: true })
        {
            var perfParts = new List<string>();
            if (caps.SupportsDpi)
                perfParts.Add(caps.CurrentDpiX == caps.CurrentDpiY
                    ? $"{caps.CurrentDpiX} DPI"
                    : $"{caps.CurrentDpiX}/{caps.CurrentDpiY} DPI");
            if (caps.CurrentPollingRate > 0)
                perfParts.Add($"{caps.CurrentPollingRate} Hz");
            OverviewPerfText.Text = perfParts.Count > 0 ? string.Join(" · ", perfParts) : d.Transport;

            OverviewProtocolText.Text = caps.SupportsAnalogSwitchTuning
                ? $"{layered} · {caps.AnalogSwitchTechName}"
                : layered;
        }
        else
        {
            OverviewPerfText.Text = (d.IsSleeping && d.Kind == DeviceKind.Mouse) ? "待唤醒读取" : d.Transport;
            OverviewProtocolText.Text = layered;
        }
    }

    private async void OnPickDeviceImage(object? sender, RoutedEventArgs e)
    {
        if (_pickingImage) return;
        _pickingImage = true;
        PickImageBtn.IsEnabled = false;
        try
        {
            var d = App.LastDevices.FirstOrDefault(x =>
                string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
            if (d == null) return;
            if (await DeviceImagePickerDialog.ShowAsync(TopLevel.GetTopLevel(this) as Window, d))
                ShowOverview();
        }
        catch (Exception ex)
        {
            ShowStatus($"更换设备图失败：{ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            _pickingImage = false;
            PickImageBtn.IsEnabled = true;
        }
    }

    private void OnPinToTaskbar(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_deviceId)) return;
            var d = App.LastDevices.FirstOrDefault(x =>
                string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
            if (d == null) return;
            string groupId = d.Kind switch
            {
                DeviceKind.Keyboard => "builtin:keyboard",
                DeviceKind.Headset => "builtin:headset",
                DeviceKind.Controller => "builtin:controller",
                _ => "builtin:mouse",
            };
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
            ShowStatus(OperatingSystem.IsMacOS() ? "已固定到菜单栏对应分组。" : "已固定到任务栏对应分组。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(OperatingSystem.IsMacOS() ? $"固定到菜单栏失败：{ex.Message}" : $"固定到任务栏失败：{ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void OnRenameDeviceClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_deviceId)) return;
        var currentDev = App.LastDevices.FirstOrDefault(x =>
            string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        if (currentDev == null) return;

        var box = new TextBox
        {
            Text = currentDev.Name,
            Watermark = "输入该接收器/设备对应的真实型号，如 LAMZU ORCUS",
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

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            string nextName = (box.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(nextName)) return;
            App.Settings.Current.DeviceCustomNames[_deviceId] = nextName;
            ReceiverModelRegistry.SetCustomName(_deviceId, nextName);
            App.Settings.Save();
            currentDev.Name = nextName;
            ShowOverview();
            App.RefreshWidget();
            _ = DeviceImageService.EnsureAutoCloudImagesAsync([currentDev], forceRecheck: true);
            ShowStatus($"已将设备型号保存为「{nextName}」。", InfoBarSeverity.Success);
        }
        else if (result == ContentDialogResult.Secondary)
        {
            App.Settings.Current.DeviceCustomNames.Remove(_deviceId);
            ReceiverModelRegistry.SetCustomName(_deviceId, null);
            App.Settings.Save();
            App.RequestRefresh();
            ShowStatus("已清除自定义名称，正在重新读取硬件名称。", InfoBarSeverity.Informational);
        }
    }

    // ── 单设备低电量策略 ─────────────────────────────────────────────────────────
    private void BindDeviceLowBatteryPolicy()
    {
        if (string.IsNullOrWhiteSpace(_deviceId)) return;
        _binding = true;
        try
        {
            var policy = App.Settings.GetLowBatteryPolicy(_deviceId);
            int eff = App.Settings.GetEffectiveLowBatteryThreshold(_deviceId);
            DeviceLowBatEnableChk.IsChecked = policy.Enabled;
            DeviceLowBatNotifyChk.IsChecked = policy.WindowsNotification;
            DeviceLowBatPowerSaveChk.IsChecked = policy.AutoPowerSaveEnabled;
            DeviceLowBatDimLightChk.IsChecked = policy.DimLightingOnLowBattery;
            SelectDeviceLowBatPolling(policy.PowerSavePollingHz);
            SafeSetNumberBox(DeviceLowBatThresholdBox, 5, 80, 1, eff);
        }
        finally
        {
            _binding = false;
        }
    }

    private void SelectDeviceLowBatPolling(int hz)
    {
        string target = (hz <= 0 ? 1000 : hz).ToString();
        for (int i = 0; i < DeviceLowBatPollingCombo.Items.Count; i++)
        {
            if (DeviceLowBatPollingCombo.Items[i] is ComboBoxItem ci && string.Equals(ci.Tag as string, target, StringComparison.Ordinal))
            {
                DeviceLowBatPollingCombo.SelectedIndex = i;
                return;
            }
        }
        DeviceLowBatPollingCombo.SelectedIndex = 0;
    }

    private int GetSelectedDeviceLowBatPollingHz()
        => DeviceLowBatPollingCombo.SelectedItem is ComboBoxItem ci && int.TryParse(ci.Tag as string, out int hz) ? hz : 1000;

    private void SaveDeviceLowBatteryPolicy(int? customThreshold)
    {
        if (string.IsNullOrWhiteSpace(_deviceId)) return;
        App.Settings.Current.DeviceLowBatteryPolicies[_deviceId] = new DeviceLowBatteryPolicy
        {
            Enabled = DeviceLowBatEnableChk.IsChecked == true,
            CustomThresholdPercent = customThreshold,
            WindowsNotification = DeviceLowBatNotifyChk.IsChecked == true,
            AutoPowerSaveEnabled = DeviceLowBatPowerSaveChk.IsChecked == true,
            PowerSavePollingHz = GetSelectedDeviceLowBatPollingHz(),
            DimLightingOnLowBattery = DeviceLowBatDimLightChk.IsChecked == true,
        };
        App.Settings.Save();
        App.RefreshWidget();
    }

    private void OnDeviceLowBatPollingChanged()
    {
        if (_binding || string.IsNullOrWhiteSpace(_deviceId)) return;
        SaveDeviceLowBatteryPolicy(App.Settings.GetLowBatteryPolicy(_deviceId).CustomThresholdPercent);
    }

    private async Task OpenShareDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var currentDev = App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        await DeviceProfileShareDialog.ShowAsync(
            owner,
            currentDev,
            _caps,
            activeMagnetic: null,
            onHardwareApplied: updatedCaps => BindCapabilities(updatedCaps));
    }

    private void OnDeviceLowBatCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_binding || string.IsNullOrWhiteSpace(_deviceId)) return;
        SaveDeviceLowBatteryPolicy(App.Settings.GetLowBatteryPolicy(_deviceId).CustomThresholdPercent);
    }

    private void OnDeviceLowBatThresholdChanged()
    {
        if (_binding || string.IsNullOrWhiteSpace(_deviceId)) return;
        if (Environment.TickCount64 < _suppressPostBindUntilTick) return;
        double? raw = DeviceLowBatThresholdBox.Value;
        if (raw == null || double.IsNaN(raw.Value)) return;
        int clamped = Math.Clamp((int)Math.Round(raw.Value), 5, 80);
        if (clamped == App.Settings.GetEffectiveLowBatteryThreshold(_deviceId)) return;
        SaveDeviceLowBatteryPolicy(clamped);
    }

    // ── 能力读取与绑定 ───────────────────────────────────────────────────────────
    private async Task LoadCapabilitiesAsync()
    {
        if (string.IsNullOrWhiteSpace(_deviceId) || _busy) return;
        SetBusy(true);
        try
        {
            var caps = await App.Devices.QueryCapabilitiesAsync(_deviceId);
            if (!IsLoaded) return;
            BindCapabilities(caps);
        }
        catch (Exception ex)
        {
            Diag.Log($"LoadCapabilitiesAsync 异常: {ex.Message}");
            if (IsLoaded)
                ShowStatus($"读取硬件参数失败: {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private bool IsLeobog() => !string.IsNullOrWhiteSpace(_deviceId)
        && _deviceId.StartsWith("leobog:", StringComparison.OrdinalIgnoreCase);

    private bool IsLeobogWireless() => IsLeobog()
        && !_deviceId.Contains("258A-010C", StringComparison.OrdinalIgnoreCase);

    private static int SafeSleepSeconds(int seconds) => seconds <= 0 ? 30 : seconds;

    private static int? FindTurboModeCode(DeviceTuningCapabilities caps)
        => caps.SupportedPerformanceModes.FirstOrDefault(o =>
               o.Label.Contains("竞技", StringComparison.Ordinal) ||
               o.Label.Contains("Turbo", StringComparison.OrdinalIgnoreCase) ||
               o.Label.Contains("Ultra", StringComparison.OrdinalIgnoreCase) ||
               o.Label.Contains("HP", StringComparison.OrdinalIgnoreCase))?.Code;

    private void BindCapabilities(DeviceTuningCapabilities caps)
    {
        _caps = caps;
        _debounceTimer.Stop();
        _debouncedPending = null;
        _binding = true;
        try
        {
            var currentDev = App.LastDevices.FirstOrDefault(x =>
                string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(_deviceId) && caps.IsOnline)
                App.Settings.RecordCapabilitiesManifest(_deviceId, caps);

            if (currentDev != null)
            {
                UpdateOverviewKpis(currentDev, caps);
                if (currentDev.State == BatteryState.Normal && currentDev.Connected)
                    StateText.Text = caps.IsOnline ? "● 已连接" : "○ 无线休眠中";
            }

            var cachedSlots = !string.IsNullOrWhiteSpace(_deviceId)
                ? App.Settings.GetDeviceOnboardSlots(currentDev, _deviceId)
                : [];
            bool hasOnboardProfiles = caps.OnboardProfileCount > 0 || cachedSlots.Count > 0;
            bool hasAnyTunable = caps.SupportsDpi || caps.SupportedPollingRates.Count > 0
                || caps.SupportedLodOptions.Count > 0 || caps.SupportsAnalogSwitchTuning;
            bool isConfigurableKind = currentDev?.Kind is DeviceKind.Mouse or DeviceKind.Controller;
            bool leobogWireless = IsLeobogWireless();

            TopProfileBarCard.IsVisible = isConfigurableKind || caps.SupportsHostModeSwitch
                || (caps.IsOnline && (hasOnboardProfiles || hasAnyTunable));
            OnboardProfileButtonsPanel.IsVisible = hasOnboardProfiles;
            ProbeAllSlotsBtn.IsVisible = caps.IsOnline && caps.OnboardProfileCount > 1;
            ProbeAllSlotsBtn.IsEnabled = !_busy && caps.IsOnline && caps.OnboardProfileCount > 1;
            SaveDevicePresetBtn.IsEnabled = caps.IsOnline && (hasAnyTunable || caps.OnboardProfileCount > 0);

            if (hasOnboardProfiles)
                BuildOnboardProfileButtons(caps, cachedSlots);
            RefreshDeviceSavedPresets();

            HostModeCard.IsVisible = caps.SupportsHostModeSwitch;
            if (caps.SupportsHostModeSwitch)
                HostModeSwitch.IsChecked = !caps.IsHostMode;

            // ── DPI ──
            DpiCard.IsVisible = caps.SupportsDpi;
            if (caps.SupportsDpi)
            {
                int minDpi = Math.Max(10, caps.MinDpi);
                int maxDpi = Math.Max(minDpi + 50, caps.MaxDpi);
                int step = Math.Max(1, caps.DpiStep);

                SyncXySwitch.IsVisible = caps.SupportsIndependentXY;
                bool independent = caps.SupportsIndependentXY && caps.CurrentDpiX != caps.CurrentDpiY;
                SyncXySwitch.IsChecked = !independent;
                DpiYSection.IsVisible = independent;
                DpiXLabel.Text = independent ? "X 轴:" : "DPI:";

                ConfigureDpiRange(DpiXSlider, DpiXBox, minDpi, maxDpi, step, caps.CurrentDpiX);
                ConfigureDpiRange(DpiYSlider, DpiYBox, minDpi, maxDpi, step, caps.CurrentDpiY);

                DpiRangeHint.Text = $"硬件范围 {minDpi} - {maxDpi}（步进 {step}）";
                UpdateDpiSummaryText();
                BuildDpiPresets(minDpi, maxDpi);
                BuildDpiStages();
            }

            // ── 回报率 ──
            RateCard.IsVisible = caps.SupportedPollingRates.Count > 0;
            if (caps.SupportedPollingRates.Count > 0)
                BuildPollingRateGrid(caps.SupportedPollingRates, caps.CurrentPollingRate);

            // ── 性能模式与传感器增强 ──
            bool hasPerfModes = caps.SupportedPerformanceModes.Count > 0;
            bool hasSwitches = caps.SupportsMotionSync || caps.SupportsAngleSnapping
                || caps.SupportsRippleControl || caps.SupportsLongRangeMode;
            _turboModeCode = FindTurboModeCode(caps);
            ModeCard.IsVisible = hasPerfModes || hasSwitches;
            PerfModeSection.IsVisible = hasPerfModes;
            if (hasPerfModes)
                BuildPerformanceModeButtons(caps);

            MotionSyncSwitch.IsVisible = caps.SupportsMotionSync;
            if (caps.SupportsMotionSync) MotionSyncSwitch.IsChecked = caps.MotionSync;
            AngleSnapSwitch.IsVisible = caps.SupportsAngleSnapping;
            if (caps.SupportsAngleSnapping) AngleSnapSwitch.IsChecked = caps.AngleSnapping;
            RippleSwitch.IsVisible = caps.SupportsRippleControl;
            if (caps.SupportsRippleControl) RippleSwitch.IsChecked = caps.RippleControl;
            LongRangeSwitch.IsVisible = caps.SupportsLongRangeMode;
            if (caps.SupportsLongRangeMode)
                LongRangeSwitch.IsChecked = caps.LongRangeMode;
            WakeOnMoveSwitch.IsVisible = false;

            // ── 高级：LOD / 防抖 / 休眠（仅展示设备实际支持的能力） ──
            bool hasLod = caps.SupportedLodOptions.Count > 0;
            bool hasAsym = caps.SupportsAsymmetricLod;
            bool hasDebounce = caps.SupportsDebounce;
            bool hasAngle = caps.SupportsAngleTuning;
            bool hasDiscreteSleep = caps.SupportsSleepTimeout && caps.SupportedSleepSeconds.Count > 0;
            bool hasSliderSleep = caps.SupportsSleepTimeout && caps.SupportedSleepSeconds.Count == 0;
            bool hasLowBat = caps.SupportsLowBatteryWarning;
            AdvancedCard.IsVisible = hasLod || hasAsym || hasDebounce || hasAngle
                || hasDiscreteSleep || hasSliderSleep || hasLowBat;

            LodSection.IsVisible = hasLod;
            if (hasLod)
                BuildLodButtons(caps.SupportedLodOptions, caps.CurrentLod);

            AsymLodSection.IsVisible = hasAsym;
            if (hasAsym)
            {
                AsymLodSwitch.IsChecked = caps.AsymmetricLodEnabled;
                int lift = Math.Clamp(caps.AsymmetricLiftOff, 2, 26);
                int land = Math.Clamp(caps.AsymmetricLanding, 1, lift - 1);
                SafeSetSlider(AsymLiftSlider, 0.2, 2.6, 0.1, lift * 0.1);
                SafeSetSlider(AsymLandSlider, 0.1, 2.5, 0.1, land * 0.1);
                AsymLiftText.Text = $"{lift * 0.1:0.0} mm";
                AsymLandText.Text = $"{land * 0.1:0.0} mm";
            }

            DebounceSection.IsVisible = hasDebounce;
            if (hasDebounce)
            {
                int maxDb = Math.Max(1, caps.MaxDebounceMs);
                int curDb = Math.Clamp(caps.CurrentDebounceMs, 0, maxDb);
                SafeSetSlider(DebounceSlider, 0, maxDb, 1, curDb);
                DebounceValueText.Text = $"{curDb} ms";
            }

            AngleTuningSection.IsVisible = hasAngle;
            if (hasAngle)
            {
                int curAng = Math.Clamp(caps.AngleTuningDeg, -30, 30);
                SafeSetSlider(AngleSlider, -30, 30, 1, curAng);
                AngleValueText.Text = $"{curAng}°";
            }

            DiscreteSleepSection.IsVisible = hasDiscreteSleep;
            if (hasDiscreteSleep)
                BuildDiscreteSleepButtons(caps.SupportedSleepSeconds, caps.CurrentSleepSeconds);

            SleepSection.IsVisible = hasSliderSleep;
            if (hasSliderSleep)
            {
                int minMin = Math.Max(1, caps.MinSleepSeconds / 60);
                int maxMin = Math.Max(minMin + 1, caps.MaxSleepSeconds / 60);
                int curMin = Math.Clamp((int)Math.Round(caps.CurrentSleepSeconds / 60.0), minMin, maxMin);
                SafeSetSlider(SleepSlider, minMin, maxMin, 1, curMin);
                SleepValueText.Text = $"{curMin} 分钟后休眠";
            }

            LowBatWarnSection.IsVisible = hasLowBat;
            if (hasLowBat)
            {
                int curWarn = Math.Clamp(caps.CurrentLowBatteryWarningPercent, 5, 50);
                SafeSetSlider(LowBatSlider, 5, 50, 1, curWarn);
                LowBatValueText.Text = $"低于 {curWarn}% 提醒";
            }

            // 灯光调节：当前设备未提供鼠标 HID 写灯能力，默认屏蔽不展示
            LightingSection.IsVisible = false;

            bool isWirelessCapable = !(currentDev?.Transport?.Contains("USB", StringComparison.OrdinalIgnoreCase) == true
                || string.Equals(currentDev?.Transport, "Wired", StringComparison.OrdinalIgnoreCase));
            bool canAutoPowerSave = isWirelessCapable && (caps.SupportedPollingRates.Count > 0 || caps.SupportsLighting);
            DeviceLowBatAutoPowerSavePanel.IsVisible = canAutoPowerSave;
            DeviceLowBatPollingCombo.IsVisible = caps.SupportedPollingRates.Count > 0;
            DeviceLowBatDimLightChk.IsVisible = caps.SupportsLighting;

            LeobogReadOnlyText.IsVisible = leobogWireless;
            if (leobogWireless)
            {
                foreach (var btn in DiscreteSleepPanel.Children.OfType<Button>())
                    btn.IsEnabled = false;
                SleepSlider.IsEnabled = false;
                LowBatSlider.IsEnabled = false;
            }
            ApplyPowerBtn.IsVisible = (hasSliderSleep || hasLowBat) && !leobogWireless;

            BindHeadsetAudioAndLighting(caps);
            BindAnalogSwitches(caps);

            bool showMacroCard = caps.ButtonBindings.Count > 0
                || caps.SupportsOnboardMacroUpload
                || currentDev?.Kind == DeviceKind.Mouse;
            MacroAndButtonsCard.IsVisible = showMacroCard;
            if (showMacroCard)
                BindButtonMappingsAndQuickMacros(caps);

            bool anyControl = caps.SupportsHostModeSwitch || caps.SupportsDpi
                || caps.SupportedPollingRates.Count > 0 || hasLod || hasAsym || hasDebounce || hasAngle
                || caps.SupportsSleepTimeout || hasLowBat || hasPerfModes || hasSwitches
                || caps.ButtonBindings.Count > 0 || caps.SupportsOnboardMacroUpload || caps.SupportsAnalogSwitchTuning
                || caps.SupportsSidetone || caps.SupportsAncMode || caps.SupportsVoicePrompt
                || caps.SupportsEqualizer || caps.SupportsLighting || !string.IsNullOrWhiteSpace(caps.ChatMixSummary)
                || caps.FeatureToggles.Count > 0 || caps.ChoiceGroups.Count > 0;
            FallbackCard.IsVisible = !anyControl;
            if (!anyControl)
            {
                FallbackTitle.Text = caps.IsOnline ? "硬件参数说明" : "设备休眠或未唤醒";
                FallbackMessage.Text = caps.StatusMessage ?? "当前设备暂无可调节的公开 HID 参数。";
            }

            bool hasPerfTab = DpiCard.IsVisible || RateCard.IsVisible || ModeCard.IsVisible
                || HeadsetAudioCard.IsVisible || DeviceLightingCard.IsVisible || HardwareOptionsCard.IsVisible
                || FallbackCard.IsVisible;
            bool hasButtonsTab = AnalogSwitchCard.IsVisible || MacroAndButtonsCard.IsVisible;
            bool hasAdvTab = AdvancedCard.IsVisible;
            TabPerfBtn.IsVisible = hasPerfTab;
            TabButtonsBtn.IsVisible = hasButtonsTab;
            TabAdvancedBtn.IsVisible = hasAdvTab;
            TabNavBar.IsVisible = ((hasPerfTab ? 1 : 0) + (hasButtonsTab ? 1 : 0) + (hasAdvTab ? 1 : 0)) > 1;
            if ((_activeTab == "buttons" && !hasButtonsTab) || (_activeTab == "advanced" && !hasAdvTab))
                SelectTab("perf");

            if (caps.IsOnline)
                _autoWakeAttempts = 0;

            MainWindow.HideToast();
        }
        catch (Exception ex)
        {
            Diag.Log($"BindCapabilities 异常: {ex.Message}");
            ShowStatus($"参数界面渲染异常: {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            _binding = false;
            _suppressPostBindUntilTick = Environment.TickCount64 + 350;
        }
    }

    // ── DPI ──────────────────────────────────────────────────────────────────────

    // ── 硬件下发引擎 ─────────────────────────────────────────────────────────────
    private void ScheduleDebouncedUpdate(DeviceTuningUpdate update, int delayMs = 180)
    {
        _debouncedPending = _debouncedPending == null ? update : MergeUpdates(_debouncedPending, update);
        _debounceTimer.Stop();
        _debounceTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(delayMs, 80, 600));
        _debounceTimer.Start();
    }

    private void FlushDebouncedUpdate()
    {
        _debounceTimer.Stop();
        var pending = _debouncedPending;
        _debouncedPending = null;
        if (pending != null)
            _ = ApplyUpdateAsync(pending);
    }

    private static IBrush ResolveThemeBrush(string key, Color fallback)
    {
        if (Application.Current is { } app &&
            app.TryFindResource(key, app.ActualThemeVariant, out var res) &&
            res is IBrush brush)
            return brush;
        return new SolidColorBrush(fallback);
    }

    private async Task ApplyUpdateAsync(DeviceTuningUpdate update)
    {
        if (string.IsNullOrWhiteSpace(_deviceId) || !IsLoaded) return;
        if (_busy)
        {
            _queuedUpdate = _queuedUpdate == null ? update : MergeUpdates(_queuedUpdate, update);
            return;
        }
        SetBusy(true);
        try
        {
            DeviceTuningUpdate? next = update;
            while (next != null)
            {
                var res = await App.Devices.ApplySettingsAsync(_deviceId, next);
                if (!IsLoaded) return;
                if (res.Capabilities != null)
                    BindCapabilities(res.Capabilities);
                ShowStatus(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
                next = _queuedUpdate;
                _queuedUpdate = null;
            }
        }
        catch (Exception ex)
        {
            if (IsLoaded)
                ShowStatus($"写入硬件参数失败：{ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static DeviceTuningUpdate MergeUpdates(DeviceTuningUpdate prev, DeviceTuningUpdate next) => new()
    {
        SetHostMode = next.SetHostMode ?? prev.SetHostMode,
        ActiveOnboardProfile = next.ActiveOnboardProfile ?? prev.ActiveOnboardProfile,
        Dpi = next.Dpi ?? prev.Dpi,
        DpiStages = next.DpiStages ?? prev.DpiStages,
        ActiveDpiStage = next.ActiveDpiStage ?? prev.ActiveDpiStage,
        PollingRateHz = next.PollingRateHz ?? prev.PollingRateHz,
        PerformanceMode = next.PerformanceMode ?? prev.PerformanceMode,
        LodCode = next.LodCode ?? prev.LodCode,
        AsymmetricLod = next.AsymmetricLod ?? prev.AsymmetricLod,
        MotionSync = next.MotionSync ?? prev.MotionSync,
        AngleSnapping = next.AngleSnapping ?? prev.AngleSnapping,
        RippleControl = next.RippleControl ?? prev.RippleControl,
        LongRangeMode = next.LongRangeMode ?? prev.LongRangeMode,
        AngleTuningDeg = next.AngleTuningDeg ?? prev.AngleTuningDeg,
        DebounceMs = next.DebounceMs ?? prev.DebounceMs,
        SleepSeconds = next.SleepSeconds ?? prev.SleepSeconds,
        LowBatteryWarningPercent = next.LowBatteryWarningPercent ?? prev.LowBatteryWarningPercent,
        ButtonBinding = next.ButtonBinding ?? prev.ButtonBinding,
        UploadMacro = next.UploadMacro ?? prev.UploadMacro,
        AnalogSwitches = next.AnalogSwitches ?? prev.AnalogSwitches,
    };

    private async void OnRetryProbe(object? sender, RoutedEventArgs e)
    {
        if (_busy || !ReadCapsBtn.IsEnabled) return;
        ReadCapsBtn.IsEnabled = false;
        try
        {
            _autoWakeAttempts = 0;
            _nextAutoWakeTick = Environment.TickCount64 + AutoWakeBackoffMs[0];
            await RefreshAndReloadAsync(manual: true);
        }
        catch (Exception ex)
        {
            ShowStatus($"重新读取失败：{ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            ReadCapsBtn.IsEnabled = true;
        }
    }

    private void OnPagePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_wakeOnMove || _busy || string.IsNullOrWhiteSpace(_deviceId) || _caps is not { IsOnline: false })
            return;
        if (_autoWakeAttempts >= AutoWakeBackoffMs.Length) return;
        long now = Environment.TickCount64;
        if (now < _nextAutoWakeTick) return;
        if (ExternalConfiguratorGuard.IsBackgroundYieldActive(out _)) return;

        int delay = AutoWakeBackoffMs[_autoWakeAttempts];
        _autoWakeAttempts++;
        _nextAutoWakeTick = now + delay;
        _ = RefreshAndReloadAsync(manual: false);
    }

    private async Task RefreshAndReloadAsync(bool manual)
    {
        if (string.IsNullOrWhiteSpace(_deviceId) || _busy) return;
        try
        {
            if (manual || !ExternalConfiguratorGuard.IsBackgroundYieldActive(out _))
            {
                await App.Devices.RefreshAsync(bypassCoexistenceGuard: manual);
                ShowOverview();
            }
        }
        catch { }

        await LoadCapabilitiesAsync();
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
