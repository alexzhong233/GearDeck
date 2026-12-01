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
    // ── 板载槽位与预设 ───────────────────────────────────────────────────────────
    private void BuildOnboardProfileButtons(DeviceTuningCapabilities caps, List<CachedOnboardSlotInfo> cachedSlots)
    {
        OnboardProfileButtonsPanel.Children.Clear();
        int count = caps.OnboardProfileCount > 0 ? caps.OnboardProfileCount : cachedSlots.Count;
        int activeSlot = caps.OnboardProfileCount > 0
            ? caps.ActiveOnboardProfile
            : (App.Settings.Current.DeviceOnboardManifests.TryGetValue(_deviceId ?? "", out var m) ? m.ActiveSlot : -1);

        for (int i = 0; i < count; i++)
        {
            int slot = i;
            var cached = cachedSlots.FirstOrDefault(s => s.SlotIndex == i);
            string baseName = i < caps.OnboardProfileNames.Count && !string.IsNullOrWhiteSpace(caps.OnboardProfileNames[i])
                ? caps.OnboardProfileNames[i]
                : (cached != null && !string.IsNullOrWhiteSpace(cached.Name) ? cached.Name : $"槽位 {i + 1}");
            var btn = new Button
            {
                Content = baseName,
                FontSize = 12,
                MinWidth = 58,
                Height = 30,
                Padding = new Thickness(12, 0),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
                IsEnabled = caps.IsOnline,
            };
            string tip = !string.IsNullOrWhiteSpace(cached?.Summary)
                ? $"{baseName}: {cached.Summary}"
                : (caps.IsOnline ? $"点击切换到 {baseName}" : "待唤醒后可切换");
            ToolTip.SetTip(btn, tip);
            if (slot == activeSlot) SetActiveButton(btn, true);
            btn.Click += (_, _) => _ = ApplyUpdateAsync(new DeviceTuningUpdate { ActiveOnboardProfile = slot });
            OnboardProfileButtonsPanel.Children.Add(btn);
        }
    }

    private async void OnProbeAllOnboardSlots(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_deviceId) || _busy) return;
        SetBusy(true);
        try
        {
            var manifest = await App.Settings.ProbeAllOnboardSlotsAsync(App.Devices, _deviceId);
            var caps = await App.Devices.QueryCapabilitiesAsync(_deviceId);
            BindCapabilities(caps);
            if (manifest != null)
                ShowStatus($"已读取 {manifest.Slots.Count} 个厂家板载配置并同步至游戏切换下拉菜单。",
                    InfoBarSeverity.Success);
            else
                ShowStatus("设备未唤醒或不支持板载槽位读取。", InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            ShowStatus($"扫描板载槽位失败：{ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RefreshDeviceSavedPresets()
    {
        DeviceSavedPresetsPanel.Children.Clear();
        if (string.IsNullOrWhiteSpace(_deviceId)) return;

        var list = App.Settings.Current.Presets
            .Where(p => string.Equals(p.SourceDeviceId, _deviceId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (list.Count == 0)
        {
            DeviceSavedPresetsPanel.Children.Add(new TextBlock
            {
                Text = "暂无快速预设 · 可在此保存当前 DPI / 回报率 / RT 为一键切换预设",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(180, 150, 150, 150)),
            });
            return;
        }

        foreach (var preset in list)
        {
            var parts = new List<string>();
            if (preset.DpiX is { } x)
                parts.Add(preset.DpiY is { } y && y != x ? $"DPI X={x}/Y={y}" : $"DPI {x}");
            if (preset.PollingRateHz is { } rate) parts.Add($"{rate}Hz");
            if (preset.PerformanceMode is { } pm) parts.Add($"模式#{pm}");
            if (preset.LodCode is { } lod) parts.Add($"LOD#{lod}");
            if (preset.MotionSync == true) parts.Add("MotionSync");
            if (preset.DebounceMs is { } db) parts.Add($"防抖{db}ms");
            if (preset.AnalogSwitches != null) parts.Add($"触发{preset.AnalogSwitches.Left.Actuation}/RT");

            var chip = new Border
            {
                Background = ResolveThemeBrush("SubtleFillColorSecondaryBrush", Color.FromArgb(24, 128, 128, 128)),
                BorderBrush = ResolveThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(40, 128, 128, 128)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 6, 4),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            var applyBtn = new Button
            {
                Content = preset.Name,
                Classes = { "accent", "pill" },
                IsEnabled = _caps is { IsOnline: true },
            };
            ToolTip.SetTip(applyBtn, parts.Count > 0 ? $"点击立即写入: {string.Join(" · ", parts)}" : "点击立即写入设备");
            applyBtn.Click += (_, _) => _ = ApplyUpdateAsync(preset.ToUpdate());
            row.Children.Add(applyBtn);

            var updateBtn = new Button
            {
                Content = "覆盖",
                Classes = { "pill" },
                IsEnabled = _caps is { IsOnline: true },
            };
            ToolTip.SetTip(updateBtn, "用当前设备参数覆盖此预设");
            updateBtn.Click += (_, _) =>
            {
                if (_caps is not { IsOnline: true }) return;
                try
                {
                    var dev = App.LastDevices.FirstOrDefault(x =>
                        string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
                    var updated = MouseHardwarePreset.CaptureFrom(preset.Name, _deviceId, dev?.Name ?? _deviceId, _caps);
                    updated.Id = preset.Id;
                    int idx = App.Settings.Current.Presets.FindIndex(p => p.Id == preset.Id);
                    if (idx >= 0) App.Settings.Current.Presets[idx] = updated;
                    App.Settings.Save();
                    RefreshDeviceSavedPresets();
                    ShowStatus($"已使用当前硬件参数覆盖更新预设「{preset.Name}」。", InfoBarSeverity.Success);
                }
                catch (Exception ex)
                {
                    ShowStatus($"覆盖预设失败：{ex.Message}", InfoBarSeverity.Error);
                }
            };
            row.Children.Add(updateBtn);

            var delBtn = new Button { Content = "×", Classes = { "pill" } };
            ToolTip.SetTip(delBtn, $"删除预设「{preset.Name}」");
            delBtn.Click += (_, _) =>
            {
                try
                {
                    App.Settings.Current.Presets.RemoveAll(p => p.Id == preset.Id);
                    App.Settings.Save();
                    RefreshDeviceSavedPresets();
                }
                catch (Exception ex)
                {
                    ShowStatus($"删除预设失败：{ex.Message}", InfoBarSeverity.Error);
                }
            };
            row.Children.Add(delBtn);
            chip.Child = row;
            DeviceSavedPresetsPanel.Children.Add(chip);
        }
    }

    private void OnSaveAsGamePreset(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_caps == null || !_caps.IsOnline || string.IsNullOrWhiteSpace(_deviceId))
            {
                ShowStatus("请先唤醒设备并读取硬件参数后再保存预设。", InfoBarSeverity.Warning);
                return;
            }
            var dev = App.LastDevices.FirstOrDefault(x =>
                string.Equals(x.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
            string devName = dev?.Name ?? _deviceId;
            string name = string.IsNullOrWhiteSpace(SavePresetNameBox.Text)
                ? $"{devName} {(_caps.CurrentDpiX > 0 ? _caps.CurrentDpiX : 800)}DPI"
                : SavePresetNameBox.Text.Trim();

            var preset = MouseHardwarePreset.CaptureFrom(name, _deviceId, devName, _caps);
            App.Settings.Current.Presets.Add(preset);
            App.Settings.Save();
            SavePresetNameBox.Text = "";
            RefreshDeviceSavedPresets();
            ShowStatus($"已在本设备保存预设「{name}」，已同步加入到游戏规则下拉列表。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus($"保存预设失败：{ex.Message}", InfoBarSeverity.Error);
        }
    }

    // ── 按键重映射与快速绑宏 ─────────────────────────────────────────────────────
    private void BindButtonMappingsAndQuickMacros(DeviceTuningCapabilities caps)
    {
        if (!caps.IsOnline)
            MacroNoteText.Text = "设备当前处于无线休眠或待唤醒状态（按键板载映射需唤醒后读取；软件宏绑定与宏库编排永久可用）。";
        else if (!string.IsNullOrWhiteSpace(caps.MacroCapabilityNote))
            MacroNoteText.Text = caps.MacroCapabilityNote;
        else if (caps.SupportsOnboardMacroUpload)
            MacroNoteText.Text = "支持「绑定软件宏」或「写入硬件宏」（写入板载宏存在风险，建议优先使用官方驱动/网页驱动）。";
        else
            MacroNoteText.Text = "当前设备暂不支持写入硬件板载宏，仅支持通过 GearDeck「绑定软件宏」（如需板载宏请使用厂商官方驱动/网页驱动）。";

        QuickUploadHardwareMacroBtn.IsVisible = caps.IsOnline && caps.SupportsOnboardMacroUpload;
        ButtonBindingsSection.IsVisible = caps.ButtonBindings.Count > 0;
        ButtonBindingsPanel.Children.Clear();

        foreach (var slot in caps.ButtonBindings)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(165)));
            row.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            row.Children.Add(new TextBlock
            {
                Text = slot.ButtonName,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeight.SemiBold,
            });

            if (slot.IsReadOnly)
            {
                var ro = new TextBlock
                {
                    Text = $"{FormatBindingLabel(slot.CurrentAction)}（主键防误触锁定）",
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush", Color.FromArgb(180, 150, 150, 150)),
                };
                Grid.SetColumn(ro, 1);
                row.Children.Add(ro);
            }
            else
            {
                var options = slot.AvailableActions.ToList();
                if (!options.Contains(slot.CurrentAction))
                    options.Insert(0, slot.CurrentAction);

                var combo = new ComboBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(10, 0, 10, 0),
                };
                foreach (var act in options)
                    combo.Items.Add(new ComboBoxItem { Content = FormatBindingLabel(act), Tag = act });
                combo.SelectedIndex = Math.Max(0, options.IndexOf(slot.CurrentAction));
                combo.SelectionChanged += (_, _) =>
                {
                    if (_binding) return;
                    if (combo.SelectedItem is ComboBoxItem item && item.Tag is string actionStr
                        && actionStr != slot.CurrentAction)
                        _ = ApplyUpdateAsync(new DeviceTuningUpdate { ButtonBinding = (slot.SlotIndex, actionStr) });
                };
                Grid.SetColumn(combo, 1);
                row.Children.Add(combo);

                var kbBtn = new Button
                {
                    Content = "设组合键...",
                    Classes = { "pill" },
                    Margin = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                int slotIdx = slot.SlotIndex;
                string btnName = slot.ButtonName;
                kbBtn.Click += async (_, _) =>
                {
                    if (!kbBtn.IsEnabled) return;
                    kbBtn.IsEnabled = false;
                    try
                    {
                        await ShowKeyboardShortcutDialogAsync(slotIdx, btnName);
                    }
                    catch (Exception ex)
                    {
                        ShowStatus($"绑定快捷键失败：{ex.Message}", InfoBarSeverity.Error);
                    }
                    finally
                    {
                        kbBtn.IsEnabled = true;
                    }
                };
                Grid.SetColumn(kbBtn, 2);
                row.Children.Add(kbBtn);
            }
            ButtonBindingsPanel.Children.Add(row);
        }
        BindQuickMacroControls();
    }

    private void BindQuickMacroControls()
    {
        QuickMacroCombo.Items.Clear();
        foreach (var m in App.Settings.Current.Macros)
        {
            int actionCount = m.Steps.Count(s => s.KeyCode != 0);
            QuickMacroCombo.Items.Add(new ComboBoxItem { Content = $"{m.Name} ({actionCount} 动作)", Tag = m.Id });
        }
        if (QuickMacroCombo.Items.Count > 0) QuickMacroCombo.SelectedIndex = 0;

        QuickMacroBtnCombo.Items.Clear();
        var currentDev = App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));
        bool isKeyboardOnboard = currentDev?.Kind == DeviceKind.Keyboard && _caps is { SupportsOnboardMacroUpload: true };
        QuickBindSoftwareMacroBtn.IsVisible = !isKeyboardOnboard;

        if (isKeyboardOnboard && _caps != null)
        {
            int slots = Math.Clamp(_caps.OnboardMacroSlotCount, 1, 32);
            for (int i = 0; i < slots; i++)
                QuickMacroBtnCombo.Items.Add(new ComboBoxItem { Content = $"板载宏槽位 M{i}", Tag = $"Slot:{i}" });
        }
        else
        {
            foreach (var (key, label) in MacroExecutionService.SoftwareTriggerButtons)
                QuickMacroBtnCombo.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        }
        if (QuickMacroBtnCombo.Items.Count > 0) QuickMacroBtnCombo.SelectedIndex = 0;

        RefreshDeviceMacroBindingsSummary();
    }

    private void RefreshDeviceMacroBindingsSummary()
    {
        DeviceMacroBindingsSummary.Children.Clear();
        if (string.IsNullOrWhiteSpace(_deviceId)) return;

        string prefix = $"{_deviceId}|";
        var matches = App.Settings.Current.LocalButtonMacroBindings
            .Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var kv in matches)
        {
            string trigger = kv.Key[prefix.Length..];
            string macroName = App.Settings.Current.Macros.FirstOrDefault(m => m.Id == kv.Value)?.Name ?? kv.Value;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = $"已绑：{trigger} → 宏「{macroName}」",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ResolveThemeBrush("AccentTextFillColorPrimaryBrush", Color.FromRgb(0, 120, 215)),
            });
            var unbind = new Button { Content = "解绑", Classes = { "pill" } };
            string k = kv.Key;
            unbind.Click += (_, _) =>
            {
                try
                {
                    App.Settings.Current.LocalButtonMacroBindings.Remove(k);
                    App.Settings.Save();
                    App.MacroRunner?.SyncHookState();
                    RefreshDeviceMacroBindingsSummary();
                }
                catch (Exception ex)
                {
                    ShowStatus($"解绑失败：{ex.Message}", InfoBarSeverity.Error);
                }
            };
            row.Children.Add(unbind);
            DeviceMacroBindingsSummary.Children.Add(row);
        }
    }

    private bool TryGetQuickMacroSelection(out OnboardMacroDefinition macro, out string triggerKey)
    {
        macro = null!;
        triggerKey = (QuickMacroBtnCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "XButton1";
        if (string.IsNullOrWhiteSpace(_deviceId))
            return false;

        if (QuickMacroCombo.SelectedItem is not ComboBoxItem mItem || mItem.Tag is not string macroId)
        {
            ShowStatus("请先前往「鼠标宏中心」创建一个宏。", InfoBarSeverity.Warning);
            return false;
        }

        var found = App.Settings.Current.Macros.FirstOrDefault(m => m.Id == macroId);
        if (found == null || found.Steps.Count == 0)
        {
            ShowStatus("所选宏暂无动作步骤，请先在「鼠标宏中心」录制或添加动作。", InfoBarSeverity.Warning);
            return false;
        }

        macro = found;
        return true;
    }

    private void OnQuickBindSoftwareMacro(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || !btn.IsEnabled) return;
        btn.IsEnabled = false;
        try
        {
            if (!TryGetQuickMacroSelection(out var macro, out string triggerKey))
                return;

            App.Settings.Current.LocalButtonMacroBindings[$"{_deviceId}|{triggerKey}"] = macro.Id;
            App.Settings.Save();
            App.MacroRunner?.SyncHookState();
            RefreshDeviceMacroBindingsSummary();
            ShowStatus($"已将软件宏「{macro.Name}」绑定到本设备的 {triggerKey} 按键。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus($"绑定软件宏失败：{ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private async void OnQuickUploadHardwareMacro(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || !btn.IsEnabled) return;
        btn.IsEnabled = false;
        try
        {
            if (!TryGetQuickMacroSelection(out var macro, out string triggerKey))
                return;

            if (_caps is not { IsOnline: true, SupportsOnboardMacroUpload: true })
            {
                ShowStatus("当前设备离线或不支持写入硬件板载宏，请改用「绑定软件宏」。", InfoBarSeverity.Warning);
                return;
            }

            var dlg = new ContentDialog
            {
                Title = "写入硬件宏风险提示",
                Content = new TextBlock
                {
                    Text = $"即将向设备板载存储写入宏「{macro.Name}」（槽位：{triggerKey}）。\n\n"
                        + "⚠️ 风险说明：直接向设备内部 Flash/EEPROM 写入板载宏存在一定风险，若固件版本或协议布局存在差异，可能导致板载配置异常、按键失灵甚至需要重新恢复出厂设置。\n\n"
                        + "建议：强烈建议前往厂商官方网站或使用官方驱动/网页驱动写入板载宏；或改用更安全的「绑定软件宏」（仅在电脑端生效，不改动设备固件与板载存储）。",
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 440,
                },
                PrimaryButtonText = "仍要写入硬件宏",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };

            if (await dlg.ShowAsync() != ContentDialogResult.Primary)
                return;

            int macroSlot;
            int wireSlot;
            if (triggerKey.StartsWith("Slot:", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(triggerKey.AsSpan(5), out int parsedSlot))
            {
                macroSlot = Math.Max(0, parsedSlot);
                wireSlot = macroSlot;
            }
            else
            {
                wireSlot = triggerKey switch { "Middle" => 3, "XButton2" => 5, _ => 4 };
                macroSlot = wireSlot - 3;
            }

            var res = await App.Devices.ApplySettingsAsync(_deviceId!, new DeviceTuningUpdate
            {
                UploadMacro = (macroSlot, wireSlot, macro),
            });
            ShowStatus(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            ShowStatus($"写入硬件宏失败：{ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private void OnOpenMacroHub(object? sender, RoutedEventArgs e)
        => ShowStatus("请在主窗口左侧「鼠标宏中心」录制与编辑动作。", InfoBarSeverity.Informational);

    private static string FormatBindingLabel(string raw)
    {
        if (HidKeyCatalog.TryParseKeyboardBinding(raw, out byte mod, out byte usage))
            return $"键盘: {HidKeyCatalog.FormatModifiersAndKey(mod, usage)}";
        return raw;
    }

    private async Task ShowKeyboardShortcutDialogAsync(int slotIndex, string buttonName)
    {
        var ctrlChk = new CheckBox { Content = "Ctrl" };
        var shiftChk = new CheckBox { Content = "Shift" };
        var altChk = new CheckBox { Content = "Alt" };
        var winChk = new CheckBox { Content = "Win" };
        var modRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        modRow.Children.Add(ctrlChk);
        modRow.Children.Add(shiftChk);
        modRow.Children.Add(altChk);
        modRow.Children.Add(winChk);

        var keyCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var k in HidKeyCatalog.AllKeys.Where(k => k.Usage is >= 0x04 and < 0xF0))
            keyCombo.Items.Add(new ComboBoxItem { Content = k.Label, Tag = k.Usage });
        if (keyCombo.Items.Count > 0) keyCombo.SelectedIndex = 0;

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(modRow);
        panel.Children.Add(keyCombo);

        var dlg = new ContentDialog
        {
            Title = $"为「{buttonName}」绑定硬件键盘快捷键",
            Content = panel,
            PrimaryButtonText = "写入鼠标硬件",
            CloseButtonText = "取消",
        };
        await dlg.ShowAsync();
        if (keyCombo.SelectedItem is not ComboBoxItem selected || selected.Tag is not byte targetUsage)
            return;

        byte mods = 0;
        if (ctrlChk.IsChecked == true) mods |= HidKeyCatalog.ModLeftCtrl;
        if (shiftChk.IsChecked == true) mods |= HidKeyCatalog.ModLeftShift;
        if (altChk.IsChecked == true) mods |= HidKeyCatalog.ModLeftAlt;
        if (winChk.IsChecked == true) mods |= HidKeyCatalog.ModLeftWin;

        string action = HidKeyCatalog.FormatKeyboardBinding(mods, targetUsage);
        await ApplyUpdateAsync(new DeviceTuningUpdate { ButtonBinding = (slotIndex, action) });
    }

}
