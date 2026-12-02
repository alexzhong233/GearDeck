using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using GearDeck.Core.Models;
using GearDeck.Core.Services;

namespace GearDeck.Desktop.Views;

public partial class KeyboardStudioView : UserControl
{
    private void WireHardwareAndBackupEvents()
    {
        HwBrightnessSlider.ValueChanged += (_, _) =>
        {
            if (!_binding)
                HwBrightnessText.Text = $"背光亮度：{(int)Math.Round(HwBrightnessSlider.Value)}";
        };

        ApplyGenericHwBtn.Click += async (_, _) => await ApplyGenericHardwareAsync();
        GoClassicMacroBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_deviceId))
                MainWindow.Instance?.OpenClassicDeviceDetail(_deviceId);
        };

        ExportShareCodeBtn.Click += async (_, _) => await ExportShareCodeAsync();
        ImportShareCodeBtn.Click += (_, _) => ImportShareCodeFromBox();
        ExportJsonFileBtn.Click += async (_, _) => await ExportJsonFileAsync();
        ImportJsonFileBtn.Click += async (_, _) => await ImportJsonFileAsync();
    }

    private void BindGenericHardware(DeviceTuningCapabilities caps, bool isLeobog)
    {
        if (isLeobog)
        {
            GenericHardwareScroll.IsVisible = false;
            LeobogHost.IsVisible = true;
            if (_embeddedLeobogView == null)
            {
                _embeddedLeobogView = new LeobogHi98View(_deviceId);
                LeobogHost.Content = _embeddedLeobogView;
            }
            return;
        }

        LeobogHost.IsVisible = false;
        GenericHardwareScroll.IsVisible = true;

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
        }
        finally
        {
            _binding = prev;
        }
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

        var res = await App.Devices.ApplySettingsAsync(_deviceId, update);
        if (res.Capabilities != null && _studioCaps != null)
        {
            _studioCaps.BaseCapabilities = res.Capabilities;
            BindGenericHardware(res.Capabilities, _studioCaps.IsLeobog);
        }
        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private async Task ExportShareCodeAsync()
    {
        PersistActiveProfile(showToast: false);
        string code = ProfileShareCodec.EncodeMagneticProfile(_activeProfile);
        ShareCodeBox.Text = code;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard != null)
                await top.Clipboard.SetTextAsync(code);
            MainWindow.ShowToast("已生成磁轴 RT 分享码并复制到剪贴板。", InfoBarSeverity.Success);
        }
        catch
        {
            MainWindow.ShowToast("已生成分享码，请从下方输入框复制。", InfoBarSeverity.Informational);
        }
    }

    private void ImportShareCodeFromBox()
    {
        if (!ProfileShareCodec.TryDecodeMagneticProfile(ShareCodeBox.Text, out var imported, out string? error) || imported == null)
        {
            MainWindow.ShowToast(error ?? "分享码解析失败。", InfoBarSeverity.Warning);
            return;
        }

        imported.TargetDeviceId = _deviceId;
        App.Settings.Current.MagneticProfiles.Add(imported);
        App.Settings.Current.ActiveMagneticProfileByDevice[_deviceId] = imported.Id;
        App.Settings.Save();
        LoadProfilesForDevice();
        SwitchTab("magnetic");
        MainWindow.ShowToast($"已导入磁轴方案：{imported.Name}", InfoBarSeverity.Success);
    }

    private async Task ExportJsonFileAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider == null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出磁轴 RT 方案",
            SuggestedFileName = $"GearDeck-Magnetic-{_activeProfile.LayoutId}.json",
            DefaultExtension = "json",
        });
        if (file == null) return;

        string json = JsonSerializer.Serialize(_activeProfile, new JsonSerializerOptions { WriteIndented = true });
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(json);
        MainWindow.ShowToast($"已导出方案到 {file.Name}。", InfoBarSeverity.Success);
    }

    private async Task ImportJsonFileAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider == null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "从 JSON 恢复磁轴 RT 方案",
            AllowMultiple = false,
        });
        if (files.Count == 0) return;

        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        string json = await reader.ReadToEndAsync();
        var imported = JsonSerializer.Deserialize<MagneticRtProfile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (imported == null)
        {
            MainWindow.ShowToast("JSON 文件格式无效。", InfoBarSeverity.Warning);
            return;
        }
        imported.Id = Guid.NewGuid().ToString("N")[..10];
        imported.TargetDeviceId = _deviceId;
        App.Settings.Current.MagneticProfiles.Add(imported);
        App.Settings.Current.ActiveMagneticProfileByDevice[_deviceId] = imported.Id;
        App.Settings.Save();
        LoadProfilesForDevice();
        SwitchTab("magnetic");
        MainWindow.ShowToast($"已从 JSON 导入：{imported.Name}", InfoBarSeverity.Success);
    }
}
