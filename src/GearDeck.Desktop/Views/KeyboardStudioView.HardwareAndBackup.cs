using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using FluentAvalonia.UI.Controls;
using GearDeck.Core;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using GearDeck.Desktop.Services;

namespace GearDeck.Desktop.Views;

public partial class KeyboardStudioView : UserControl
{
    private LocalDriverInfo? _localDriver;
    private WebDriverInfo? _webDriver;
    private List<int> _sleepOptionsSec = [];

    private void WireHardwareAndPowerSaveEvents()
    {
        HwBrightnessSlider.ValueChanged += (_, _) =>
        {
            if (!_binding)
                HwBrightnessText.Text = $"背光亮度：{(int)Math.Round(HwBrightnessSlider.Value)}";
        };

        ApplyGenericHwBtn.Click += async (_, _) => await ApplyGenericHardwareAsync();

        KbLowBatEnableChk.IsCheckedChanged += (_, _) => SaveKbLowBatteryPolicy();
        KbLowBatNotifyChk.IsCheckedChanged += (_, _) => SaveKbLowBatteryPolicy();
        KbLowBatThresholdBox.ValueChanged += (_, _) => SaveKbLowBatteryPolicy();
        KbLowBatPowerSaveChk.IsCheckedChanged += (_, _) => SaveKbLowBatteryPolicy();
        KbLowBatDimLightChk.IsCheckedChanged += (_, _) => SaveKbLowBatteryPolicy();
        KbLowBatPollingCombo.SelectionChanged += (_, _) => SaveKbLowBatteryPolicy();

        KbLocalDriverBtn.Click += (_, _) =>
        {
            if (_localDriver == null) return;
            var res = VendorDriverLauncher.LaunchLocal(_localDriver);
            MainWindow.ShowToast(res.Message, res.Launched ? InfoBarSeverity.Informational : InfoBarSeverity.Warning);
        };
        KbWebDriverBtn.Click += (_, _) =>
        {
            if (_webDriver == null) return;
            var res = VendorDriverLauncher.LaunchWeb(_webDriver);
            MainWindow.ShowToast(res.Message, res.Launched ? InfoBarSeverity.Informational : InfoBarSeverity.Warning);
        };
        KbResumeCoexistenceBtn.Click += async (_, _) =>
        {
            ExternalConfiguratorGuard.ResumeNow();
            _ = App.Devices.RefreshAsync(bypassCoexistenceGuard: true);
            await InitializeAsync();
            MainWindow.ShowToast("已恢复 GearDeck 同步控制并重新读取设备参数。", InfoBarSeverity.Success);
        };
    }

    private void BindGenericHardware(DeviceTuningCapabilities caps, PeripheralDevice? dev)
    {
        bool prev = _binding;
        _binding = true;
        try
        {
            HwStatusSummaryText.Text = caps.StatusMessage ?? (caps.IsOnline ? "硬件已连接" : "设备离线或休眠");

            if (caps.OnboardProfileCount > 0)
            {
                var names = caps.OnboardProfileNames.Count >= caps.OnboardProfileCount
                    ? caps.OnboardProfileNames
                    : Enumerable.Range(1, caps.OnboardProfileCount).Select(i => $"板载配置 {i}").ToList();
                HwProfileSlotCombo.ItemsSource = names;
                HwProfileSlotCombo.SelectedIndex = Math.Clamp(caps.ActiveOnboardProfile, 0, Math.Max(0, names.Count - 1));
                HwProfileSlotCombo.IsEnabled = true;
            }
            else
            {
                HwProfileSlotCombo.ItemsSource = new[] { "暂不支持板载槽位" };
                HwProfileSlotCombo.SelectedIndex = 0;
                HwProfileSlotCombo.IsEnabled = false;
            }

            if (caps.SupportedPollingRates.Count > 0)
            {
                HwPollingCombo.ItemsSource = caps.SupportedPollingRates.Select(r => $"{r} Hz").ToList();
                int idx = caps.SupportedPollingRates.IndexOf(caps.CurrentPollingRate);
                HwPollingCombo.SelectedIndex = idx >= 0 ? idx : 0;
                HwPollingCombo.IsEnabled = true;
            }
            else
            {
                HwPollingCombo.ItemsSource = new[] { "固定回报率" };
                HwPollingCombo.SelectedIndex = 0;
                HwPollingCombo.IsEnabled = false;
            }

            if (caps.SupportsLighting)
            {
                var modes = caps.SupportedLightingModes.Count > 0
                    ? caps.SupportedLightingModes.Select(m => m.Label).ToList()
                    : ["默认背光"];
                HwLightModeCombo.ItemsSource = modes;
                int mIdx = caps.SupportedLightingModes.FindIndex(m => m.Code == caps.CurrentLightingMode);
                HwLightModeCombo.SelectedIndex = mIdx >= 0 ? mIdx : 0;
                HwLightModeCombo.IsEnabled = caps.SupportedLightingModes.Count > 0;

                int maxBright = Math.Max(1, caps.MaxLightingBrightness);
                HwBrightnessSlider.Maximum = maxBright;
                HwBrightnessSlider.Minimum = 0;
                HwBrightnessSlider.Value = Math.Clamp(caps.CurrentLightingBrightness, 0, maxBright);
                HwBrightnessSlider.IsEnabled = true;
                HwBrightnessText.Text = $"背光亮度：{(int)Math.Round(HwBrightnessSlider.Value)} / {maxBright}";
            }
            else
            {
                HwLightModeCombo.ItemsSource = new[] { "当前协议未开放灯效" };
                HwLightModeCombo.SelectedIndex = 0;
                HwLightModeCombo.IsEnabled = false;
                HwBrightnessSlider.IsEnabled = false;
                HwBrightnessText.Text = "背光亮度：不支持";
            }

            if (caps.SupportedSleepSeconds.Count > 0 || caps.SupportsSleepTimeout)
            {
                int minS = Math.Max(30, caps.MinSleepSeconds);
                int maxS = Math.Max(minS, caps.MaxSleepSeconds);
                _sleepOptionsSec = caps.SupportedSleepSeconds.Count > 0
                    ? caps.SupportedSleepSeconds.Distinct().OrderBy(s => s).ToList()
                    : new[] { 60, 120, 180, 300, 600, 900, 1200, 1800 }
                        .Where(s => s >= minS && s <= maxS)
                        .Append(Math.Clamp(caps.CurrentSleepSeconds, minS, maxS))
                        .Distinct()
                        .OrderBy(s => s)
                        .ToList();

                HwSleepCombo.ItemsSource = _sleepOptionsSec
                    .Select(sec => sec % 60 == 0 ? $"{sec / 60} 分钟 ({sec} 秒)" : $"{sec} 秒")
                    .ToList();
                int sIdx = _sleepOptionsSec.IndexOf(caps.CurrentSleepSeconds);
                HwSleepCombo.SelectedIndex = sIdx >= 0 ? sIdx : 0;
                HwSleepSection.IsVisible = _sleepOptionsSec.Count > 0;
            }
            else
            {
                _sleepOptionsSec = [];
                HwSleepSection.IsVisible = false;
            }

            HwExtendedOptionsPanel.Children.Clear();
            bool hasExtended = caps.FeatureToggles.Count > 0 || caps.ChoiceGroups.Count > 0;
            if (hasExtended)
            {
                foreach (var toggle in caps.FeatureToggles)
                {
                    var sw = new ToggleSwitch
                    {
                        Content = toggle.Label,
                        OnContent = "开启",
                        OffContent = "关闭",
                        IsChecked = toggle.Enabled,
                        MinWidth = 0,
                    };
                    string key = toggle.Key;
                    sw.IsCheckedChanged += async (_, _) =>
                    {
                        if (_binding) return;
                        var res = await App.Devices.ApplySettingsAsync(_deviceId, new DeviceTuningUpdate
                        {
                            FeatureToggle = (key, sw.IsChecked == true),
                        });
                        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                    };
                    HwExtendedOptionsPanel.Children.Add(sw);
                }

                foreach (var group in caps.ChoiceGroups)
                {
                    var combo = new ComboBox
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        ItemsSource = group.Options.Select(o => o.Label).ToList(),
                    };
                    int cIdx = group.Options.FindIndex(o => o.Code == group.CurrentCode);
                    combo.SelectedIndex = cIdx >= 0 ? cIdx : 0;
                    var captured = group;
                    combo.SelectionChanged += async (_, _) =>
                    {
                        if (_binding || combo.SelectedIndex is < 0 and _ || combo.SelectedIndex >= captured.Options.Count)
                            return;
                        int code = captured.Options[combo.SelectedIndex].Code;
                        var res = await App.Devices.ApplySettingsAsync(_deviceId, new DeviceTuningUpdate
                        {
                            FeatureChoice = (captured.Key, code),
                        });
                        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                    };

                    HwExtendedOptionsPanel.Children.Add(new StackPanel
                    {
                        Spacing = 4,
                        Children =
                        {
                            new TextBlock { Text = group.Label, FontSize = 12, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                            combo,
                        },
                    });
                }
            }
            HwExtendedOptionsSection.IsVisible = hasExtended;

            var policy = App.Settings.GetLowBatteryPolicy(_deviceId);
            int effThreshold = App.Settings.GetEffectiveLowBatteryThreshold(_deviceId);
            KbLowBatEnableChk.IsChecked = policy.Enabled;
            KbLowBatNotifyChk.IsChecked = policy.WindowsNotification;
            KbLowBatThresholdBox.Maximum = 80;
            KbLowBatThresholdBox.Minimum = 5;
            KbLowBatThresholdBox.Value = Math.Clamp(effThreshold, 5, 80);

            bool isWireless = !(dev?.Transport?.Contains("USB", StringComparison.OrdinalIgnoreCase) == true
                || string.Equals(dev?.Transport, "Wired", StringComparison.OrdinalIgnoreCase));
            bool canAutoPowerSave = isWireless && (caps.SupportedPollingRates.Count > 0 || caps.SupportsLighting);
            KbLowBatPowerSavePanel.IsVisible = canAutoPowerSave;
            KbLowBatPollingCombo.IsVisible = caps.SupportedPollingRates.Count > 0;
            KbLowBatDimLightChk.IsVisible = caps.SupportsLighting;
            KbLowBatPowerSaveChk.IsChecked = policy.AutoPowerSaveEnabled;
            KbLowBatDimLightChk.IsChecked = policy.DimLightingOnLowBattery;
            SelectKbLowBatPolling(policy.PowerSavePollingHz);

            var links = dev != null ? VendorDriverCatalog.Resolve(dev) : new VendorDriverLinks(null, null);
            _localDriver = links.Local;
            _webDriver = links.Web;
            KbLocalDriverBtn.IsVisible = _localDriver != null;
            if (_localDriver != null)
                KbLocalDriverBtn.Content = _localDriver.DisplayName;
            KbWebDriverBtn.IsVisible = _webDriver != null;
            if (_webDriver != null)
                KbWebDriverBtn.Content = _webDriver.DisplayName;

            bool yieldActive = ExternalConfiguratorGuard.IsBackgroundYieldActive(out string? yieldReason);
            KbCoexistencePanel.IsVisible = yieldActive;
            if (yieldActive && !string.IsNullOrWhiteSpace(yieldReason))
                KbCoexistenceText.Text = yieldReason;
            KbDriversCard.IsVisible = _localDriver != null || _webDriver != null || yieldActive;
        }
        finally
        {
            _binding = prev;
        }
    }

    private void SelectKbLowBatPolling(int hz)
    {
        string target = (hz <= 0 ? 1000 : hz).ToString();
        for (int i = 0; i < KbLowBatPollingCombo.Items.Count; i++)
        {
            if (KbLowBatPollingCombo.Items[i] is ComboBoxItem ci && string.Equals(ci.Tag as string, target, StringComparison.Ordinal))
            {
                KbLowBatPollingCombo.SelectedIndex = i;
                return;
            }
        }
        KbLowBatPollingCombo.SelectedIndex = 0;
    }

    private void SaveKbLowBatteryPolicy()
    {
        if (_binding || string.IsNullOrWhiteSpace(_deviceId))
            return;
        int hz = KbLowBatPollingCombo.SelectedItem is ComboBoxItem ci && int.TryParse(ci.Tag as string, out int v) ? v : 1000;
        int? customThreshold = KbLowBatThresholdBox.Value is { } raw && double.IsFinite(raw)
            ? Math.Clamp((int)Math.Round(raw), 5, 80)
            : App.Settings.GetLowBatteryPolicy(_deviceId).CustomThresholdPercent;
        App.Settings.Current.DeviceLowBatteryPolicies[_deviceId] = new DeviceLowBatteryPolicy
        {
            Enabled = KbLowBatEnableChk.IsChecked == true,
            CustomThresholdPercent = customThreshold,
            WindowsNotification = KbLowBatNotifyChk.IsChecked == true,
            AutoPowerSaveEnabled = KbLowBatPowerSaveChk.IsChecked == true,
            PowerSavePollingHz = hz,
            DimLightingOnLowBattery = KbLowBatDimLightChk.IsChecked == true,
        };
        App.Settings.Save();
        App.RefreshWidget();
    }

    private async Task ApplyGenericHardwareAsync()
    {
        var caps = _studioCaps?.BaseCapabilities;
        if (caps == null)
            return;

        var update = new DeviceTuningUpdate();
        if (caps.OnboardProfileCount > 0 && HwProfileSlotCombo.SelectedIndex >= 0)
            update.ActiveOnboardProfile = HwProfileSlotCombo.SelectedIndex;

        if (caps.SupportedPollingRates.Count > 0 && HwPollingCombo.SelectedIndex is >= 0 and var pIdx && pIdx < caps.SupportedPollingRates.Count)
            update.PollingRateHz = caps.SupportedPollingRates[pIdx];

        if (caps.SupportsLighting)
        {
            int modeCode = caps.CurrentLightingMode;
            if (caps.SupportedLightingModes.Count > 0 && HwLightModeCombo.SelectedIndex is >= 0 and var mIdx && mIdx < caps.SupportedLightingModes.Count)
                modeCode = caps.SupportedLightingModes[mIdx].Code;
            update.Lighting = (modeCode, (int)Math.Round(HwBrightnessSlider.Value));
        }

        if (HwSleepSection.IsVisible && HwSleepCombo.SelectedIndex is >= 0 and var sIdx && sIdx < _sleepOptionsSec.Count)
            update.SleepSeconds = _sleepOptionsSec[sIdx];

        var res = await App.Devices.ApplySettingsAsync(_deviceId, update);
        if (res.Capabilities != null && _studioCaps != null)
        {
            _studioCaps.BaseCapabilities = res.Capabilities;
            var dev = App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
            BindGenericHardware(res.Capabilities, dev);
        }
        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }
}
