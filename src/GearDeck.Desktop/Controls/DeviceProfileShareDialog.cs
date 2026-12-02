using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using GearDeck.Core;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using GearDeck.Desktop.Services;

namespace GearDeck.Desktop.Controls;

/// <summary>
/// 全品类外设统一方案备份与分享对话框（兼容鼠标、键盘、耳机、手柄与磁轴方案）：
/// 支持生成并复制 GD1 分享码、从分享码导入并下发硬件、导出 JSON 备份文件以及从 JSON 恢复。
/// </summary>
public static class DeviceProfileShareDialog
{
    private static readonly JsonSerializerOptions PrettyJsonOpts = new() { WriteIndented = true };

    public static async Task ShowAsync(
        Window owner,
        PeripheralDevice? device,
        DeviceTuningCapabilities? caps,
        MagneticRtProfile? activeMagnetic = null,
        Action<MagneticRtProfile>? onMagneticImported = null,
        Action<DeviceTuningCapabilities>? onHardwareApplied = null)
    {
        string deviceId = device?.Id ?? caps?.DeviceId ?? string.Empty;
        string deviceName = device?.Name ?? (string.IsNullOrWhiteSpace(deviceId) ? "当前外设" : deviceId);
        var policy = !string.IsNullOrWhiteSpace(deviceId) ? App.Settings.GetLowBatteryPolicy(deviceId) : null;

        var statusText = new TextBlock
        {
            Text = "可导出包含当前设备硬件参数的 GD1 分享码或 JSON 备份文件，亦可在任意同品类设备间跨机导入。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.85,
        };

        var codeBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 110,
            FontSize = 12,
            FontFamily = new FontFamily("Consolas,Menlo,monospace"),
            Watermark = Loc.T("点击下方按钮生成 GD1:... 分享码，或在此粘贴他人分享的配置码..."),
        };

        var genBtn = new Button { Content = Loc.T("生成并复制分享码"), Margin = new Thickness(0, 0, 6, 4) };
        genBtn.Classes.Add("accent");
        var importCodeBtn = new Button { Content = Loc.T("导入分享码并应用"), Margin = new Thickness(0, 0, 6, 4) };
        var exportJsonBtn = new Button { Content = Loc.T("导出 JSON 备份"), Margin = new Thickness(0, 0, 6, 4) };
        var importJsonBtn = new Button { Content = Loc.T("从 JSON 恢复并应用"), Margin = new Thickness(0, 0, 0, 4) };

        UniversalDeviceProfileSnapshot BuildSnapshot() => UniversalDeviceProfileSnapshot.CaptureFrom(
            profileName: $"{deviceName} 备份",
            device: device,
            caps: caps,
            magneticProfile: KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(device) ? activeMagnetic : null,
            autoPowerSaveEnabled: policy?.AutoPowerSaveEnabled,
            powerSavePollingHz: policy?.PowerSavePollingHz,
            dimLightingOnLowBattery: policy?.DimLightingOnLowBattery);

        async Task ApplySnapshotAsync(UniversalDeviceProfileSnapshot snap)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                statusText.Text = Loc.T("未绑定有效设备 ID，仅保存参数预设。");
                return;
            }

            bool appliedAnything = false;
            var latestCaps = caps;

            var hwUpdate = snap.ToTuningUpdate(caps);
            if (hwUpdate != null && HasAnyHardwareUpdate(hwUpdate))
            {
                var res = await App.Devices.ApplySettingsAsync(deviceId, hwUpdate);
                if (res.Capabilities != null)
                {
                    latestCaps = res.Capabilities;
                    onHardwareApplied?.Invoke(res.Capabilities);
                }
                appliedAnything = res.Success;
            }

            if (snap.HardwarePreset != null && snap.Kind == DeviceKind.Mouse)
            {
                snap.HardwarePreset.Id = Guid.NewGuid().ToString("N")[..10];
                snap.HardwarePreset.SourceDeviceId = deviceId;
                snap.HardwarePreset.SourceDeviceName = deviceName;
                App.Settings.Current.Presets.Add(snap.HardwarePreset);
            }

            if (snap.MagneticProfile != null)
            {
                snap.MagneticProfile.Id = Guid.NewGuid().ToString("N")[..10];
                snap.MagneticProfile.TargetDeviceId = deviceId;
                App.Settings.Current.MagneticProfiles.Add(snap.MagneticProfile);
                App.Settings.Current.ActiveMagneticProfileByDevice[deviceId] = snap.MagneticProfile.Id;
                onMagneticImported?.Invoke(snap.MagneticProfile);

                if (KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(device))
                {
                    var layout = KeyboardLayoutCatalog.ResolveDefaultLayout(device);
                    var mRes = await App.Devices.ApplyMagneticRtProfileAsync(deviceId, snap.MagneticProfile, layout);
                    if (mRes.Success) appliedAnything = true;
                }
            }

            if (snap.FeatureToggles is { Count: > 0 } && latestCaps != null)
            {
                foreach (var kv in snap.FeatureToggles)
                {
                    if (latestCaps.FeatureToggles.Any(t => string.Equals(t.Key, kv.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        var r = await App.Devices.ApplySettingsAsync(deviceId, new DeviceTuningUpdate { FeatureToggle = (kv.Key, kv.Value) });
                        if (r.Capabilities != null) latestCaps = r.Capabilities;
                    }
                }
                if (latestCaps != null) onHardwareApplied?.Invoke(latestCaps);
            }

            if (snap.FeatureChoices is { Count: > 0 } && latestCaps != null)
            {
                foreach (var kv in snap.FeatureChoices)
                {
                    if (latestCaps.ChoiceGroups.Any(c => string.Equals(c.Key, kv.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        var r = await App.Devices.ApplySettingsAsync(deviceId, new DeviceTuningUpdate { FeatureChoice = (kv.Key, kv.Value) });
                        if (r.Capabilities != null) latestCaps = r.Capabilities;
                    }
                }
                if (latestCaps != null) onHardwareApplied?.Invoke(latestCaps);
            }

            if (snap.AutoPowerSaveEnabled.HasValue && policy != null)
            {
                policy.AutoPowerSaveEnabled = snap.AutoPowerSaveEnabled.Value;
                if (snap.PowerSavePollingHz is > 0) policy.PowerSavePollingHz = snap.PowerSavePollingHz.Value;
                if (snap.DimLightingOnLowBattery.HasValue) policy.DimLightingOnLowBattery = snap.DimLightingOnLowBattery.Value;
                App.Settings.Current.DeviceLowBatteryPolicies[deviceId] = policy;
            }

            App.Settings.Save();
            statusText.Text = appliedAnything
                ? Loc.T($"已成功导入配置「{snap.ProfileName}」并同步到当前设备。")
                : Loc.T($"已导入配置「{snap.ProfileName}」（跨型号不支持字段已自动过滤）。");
            MainWindow.ShowToast(statusText.Text, InfoBarSeverity.Success);
        }

        genBtn.Click += async (_, _) =>
        {
            string code = ProfileShareCodec.EncodeUniversalDeviceProfile(BuildSnapshot());
            codeBox.Text = code;
            try
            {
                if (TopLevel.GetTopLevel(owner)?.Clipboard is { } cb)
                    await cb.SetTextAsync(code);
                statusText.Text = Loc.T("已生成全品类 GD1 分享码并复制到剪贴板。");
            }
            catch
            {
                statusText.Text = Loc.T("已生成 GD1 分享码，请从输入框手动复制。");
            }
        };

        importCodeBtn.Click += async (_, _) =>
        {
            if (!ProfileShareCodec.TryDecodeUniversalDeviceProfile(codeBox.Text, out var snap, out string? error) || snap == null)
            {
                statusText.Text = Loc.T(error ?? "分享码解析失败。");
                return;
            }
            await ApplySnapshotAsync(snap);
        };

        exportJsonBtn.Click += async (_, _) =>
        {
            var sp = TopLevel.GetTopLevel(owner)?.StorageProvider;
            if (sp == null) return;
            var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T("导出外设配置备份"),
                SuggestedFileName = $"GearDeck-{device?.Kind.ToString() ?? "Device"}-Backup.json",
                DefaultExtension = "json",
            });
            if (file == null) return;
            string json = JsonSerializer.Serialize(BuildSnapshot(), PrettyJsonOpts);
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(json);
            statusText.Text = Loc.T($"已导出配置备份到 {file.Name}。");
        };

        importJsonBtn.Click += async (_, _) =>
        {
            var sp = TopLevel.GetTopLevel(owner)?.StorageProvider;
            if (sp == null) return;
            var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("从 JSON 备份恢复外设配置"),
                AllowMultiple = false,
            });
            if (files.Count == 0) return;

            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream);
            string json = await reader.ReadToEndAsync();
            try
            {
                var snap = JsonSerializer.Deserialize<UniversalDeviceProfileSnapshot>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (snap == null)
                {
                    statusText.Text = Loc.T("JSON 配置内容无效。");
                    return;
                }
                await ApplySnapshotAsync(snap);
            }
            catch (Exception ex)
            {
                statusText.Text = Loc.T($"读取备份失败：{ex.Message}");
            }
        };

        var body = new StackPanel
        {
            Spacing = 10,
            MinWidth = 480,
            Children =
            {
                statusText,
                new WrapPanel { Children = { genBtn, importCodeBtn, exportJsonBtn, importJsonBtn } },
                codeBox,
            },
        };

        var dialog = new ContentDialog
        {
            Title = Loc.T($"方案备份与分享 · {deviceName}"),
            Content = body,
            CloseButtonText = Loc.T("关闭"),
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 620.0;
        if (Loc.IsEnglish)
            Loc.ApplyToTree(dialog);
        await dialog.ShowAsync(owner);
    }

    private static bool HasAnyHardwareUpdate(DeviceTuningUpdate u) =>
        u.Dpi.HasValue
        || u.DpiStages != null
        || u.ActiveDpiStage.HasValue
        || u.PollingRateHz.HasValue
        || u.PerformanceMode.HasValue
        || u.LodCode.HasValue
        || u.AsymmetricLod.HasValue
        || u.MotionSync.HasValue
        || u.AngleSnapping.HasValue
        || u.RippleControl.HasValue
        || u.LongRangeMode.HasValue
        || u.AngleTuningDeg.HasValue
        || u.DebounceMs.HasValue
        || u.SleepSeconds.HasValue
        || u.LowBatteryWarningPercent.HasValue
        || u.AnalogSwitches != null
        || u.ActiveOnboardProfile.HasValue
        || u.Sidetone.HasValue
        || u.AncMode.HasValue
        || u.VoicePromptEnabled.HasValue
        || u.Equalizer.HasValue
        || u.Lighting.HasValue;
}
