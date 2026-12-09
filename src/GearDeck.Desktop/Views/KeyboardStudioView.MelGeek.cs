using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using GearDeck.Core.Models;
using GearDeck.Core.Providers;
using GearDeck.Desktop.Controls;

namespace GearDeck.Desktop.Views;

public partial class KeyboardStudioView : UserControl
{
    private MelGeekStudioSnapshot? _mgSnapshot;
    private byte _mgSelectedLayer;
    private int? _mgSelectedMatrixIndex;
    private byte _mgRgbR = 255;
    private byte _mgRgbG = 255;
    private byte _mgRgbB = 255;
    private string _melGeekActiveTab = "melgeek-keymap";

    private static readonly (byte Usage, string Label)[] StandardKeyChoices =
    [
        .. Enumerable.Range(0, 26).Select(i => ((byte)(0x04 + i), ((char)('A' + i)).ToString())),
        .. Enumerable.Range(0, 9).Select(i => ((byte)(0x1E + i), ((char)('1' + i)).ToString())),
        (0x27, "0"),
        .. Enumerable.Range(0, 12).Select(i => ((byte)(0x3A + i), $"F{i + 1}")),
        (0x29, "Esc"), (0x2B, "Tab"), (0x39, "Caps"), (0x2A, "Backspace"), (0x28, "Enter"), (0x2C, "Space"),
        (0x4A, "Home"), (0x4C, "Delete"), (0x4B, "PgUp"), (0x4E, "PgDn"), (0x4D, "End"),
        (0x52, "↑"), (0x51, "↓"), (0x50, "←"), (0x4F, "→"),
        (0xE0, "Left Ctrl"), (0xE1, "Left Shift"), (0xE2, "Left Alt/Opt"), (0xE3, "Left Win/Cmd"),
        (0xE4, "Right Ctrl"), (0xE5, "Right Shift"), (0xE6, "Right Alt/Opt"), (0xE7, "Right Win/Cmd"),
        (0x01, "透明继承 (Fn穿透)"), (0x00, "禁用该键"),
    ];

    private static readonly (byte Code, string Label)[] MediaKeyChoices =
    [
        (0xE9, "音量 +"),
        (0xEA, "音量 -"),
        (0xE2, "静音"),
        (0xCD, "播放 / 暂停"),
        (0xB6, "上一曲"),
        (0xB5, "下一曲"),
        (0x6F, "屏幕亮度 +"),
        (0x70, "屏幕亮度 -"),
        (0xCF, "搜索"),
    ];

    private void WireMelGeekEvents()
    {
        TabMelGeekKeymapBtn.Click += (_, _) => SwitchTab("melgeek-keymap");
        TabMelGeekRgbBtn.Click += (_, _) => SwitchTab("melgeek-rgb");

        MgLayerCombo.ItemsSource = MelGeekMade90Protocol.LayerNames;
        MgLayerCombo.SelectedIndex = 0;
        MgLayerCombo.SelectionChanged += (_, _) =>
        {
            if (_binding || MgLayerCombo.SelectedIndex < 0) return;
            _mgSelectedLayer = (byte)MgLayerCombo.SelectedIndex;
            RefreshMelGeekCanvasLabels();
            UpdateMelGeekSelectedKeyUi();
        };

        MgSwitchLayerBtn.Click += async (_, _) =>
        {
            byte target = _mgSelectedLayer;
            var res = await Task.Run(() => MelGeekMade90Provider.SetActiveLayer(_deviceId, target));
            MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            if (res.Success) await InitializeMelGeekAsync();
        };

        MgKeymapCanvas.MultiSelectEnabled = false;
        MgKeymapCanvas.SetDisplayMode(KeyboardMatrixDisplayMode.Keymap);
        MgKeymapCanvas.SelectionChanged += keys =>
        {
            if (!_isMelGeek || keys.Count == 0) return;
            var def = KeyboardLayoutCatalog.MelGeekMade90.FindKey(keys[0]);
            _mgSelectedMatrixIndex = def?.MatrixIndex;
            UpdateMelGeekSelectedKeyUi();
        };

        MgTargetTypeCombo.SelectionChanged += (_, _) =>
        {
            if (!_binding) PopulateMelGeekTargetValues();
        };

        MgWriteKeyBtn.Click += async (_, _) => await WriteSelectedMelGeekKeyAsync();

        MgLedBrightSlider.ValueChanged += (_, _) =>
        {
            if (!_binding) MgLedBrightText.Text = $"背光亮度：{(int)Math.Round(MgLedBrightSlider.Value)}%";
        };
        MgLedSpeedSlider.ValueChanged += (_, _) =>
        {
            if (!_binding) MgLedSpeedText.Text = $"灯效速度：{(int)Math.Round(MgLedSpeedSlider.Value)}%";
        };

        MgLedModeCombo.ItemsSource = MelGeekMade90Protocol.MatrixLedModes.Select(m => m.Label).ToList();
        MgOutframeModeCombo.ItemsSource = MelGeekMade90Protocol.OutframeLedModes.Select(m => m.Label).ToList();
        MgOutframeModeCombo.SelectedIndex = 1;

        MgColorWhiteBtn.Click += (_, _) => SetMelGeekPresetColor(255, 255, 255);
        MgColorBlueBtn.Click += (_, _) => SetMelGeekPresetColor(59, 130, 246);
        MgColorVioletBtn.Click += (_, _) => SetMelGeekPresetColor(139, 92, 246);
        MgColorAmberBtn.Click += (_, _) => SetMelGeekPresetColor(245, 158, 11);
        MgColorGreenBtn.Click += (_, _) => SetMelGeekPresetColor(34, 197, 94);

        MgApplyLedBtn.Click += async (_, _) => await ApplyMelGeekLightingAsync();
        MgApplyOutframeBtn.Click += async (_, _) => await ApplyMelGeekOutframeAsync();
        MgStandardModeBtn.Click += async (_, _) => await ToggleMelGeekCodexModeAsync(false);
        MgCodexModeBtn.Click += async (_, _) => await ToggleMelGeekCodexModeAsync(true);
    }

    private void SetMelGeekPresetColor(byte r, byte g, byte b)
    {
        _mgRgbR = r;
        _mgRgbG = g;
        _mgRgbB = b;
        MainWindow.ShowToast($"已选定预设色 RGB({r}, {g}, {b})，点击“应用矩阵背光”即可写入。", InfoBarSeverity.Informational);
    }

    private async Task InitializeMelGeekAsync(PeripheralDevice? dev)
    {
        _hasMagnetic = false;
        MagneticBadge.IsVisible = false;
        OpenOverlayBtn.IsVisible = true;
        TabMagneticBtn.IsVisible = false;
        TabLeobogKeymapBtn.IsVisible = false;
        TabLeobogRgbBtn.IsVisible = false;
        TabLeobogSettingsBtn.IsVisible = false;
        TabLeobogDiagBtn.IsVisible = false;
        LeobogContentHost.IsVisible = false;
        PanelMagnetic.IsVisible = false;

        TabMelGeekKeymapBtn.IsVisible = true;
        TabMelGeekRgbBtn.IsVisible = true;
        TabHardwareBtn.IsVisible = true;
        StudioTabBar.IsVisible = true;

        MgKeymapCanvas.SetLayout(KeyboardLayoutCatalog.MelGeekMade90);
        await InitializeMelGeekAsync();

        var hwCaps = await App.Devices.QueryKeyboardStudioCapabilitiesAsync(_deviceId, dev);
        BindGenericHardware(hwCaps.BaseCapabilities, dev);

        if (!_initialTabChosen)
        {
            _initialTabChosen = true;
            SwitchTab("melgeek-keymap");
        }
        else
        {
            SwitchTab(_melGeekActiveTab);
        }
    }

    private async Task InitializeMelGeekAsync()
    {
        _mgSnapshot = await Task.Run(() => MelGeekMade90Provider.ReadStudioSnapshot(_deviceId, includeKeymap: true));
        var snap = _mgSnapshot;

        ConnectionStatusBtn.IsVisible = true;
        string batTxt = snap.BatteryPercent is { } pct
            ? (snap.IsCharging ? $"充电中 · {pct}%" : $"电量 {pct}%")
            : (snap.IsOnline ? "已连接" : "离线");
        ConnectionStatusText.Text = batTxt;
        ConnectionStatusBtn.Background = new SolidColorBrush(snap.IsOnline
            ? Color.FromArgb(40, 16, 185, 129)
            : Color.FromArgb(40, 148, 163, 184));
        ConnectionStatusText.Foreground = new SolidColorBrush(snap.IsOnline
            ? Color.FromRgb(52, 211, 153)
            : Color.FromRgb(148, 163, 184));

        WriteModeBadge.IsVisible = true;
        WriteModeBadgeText.Text = snap.CodexMode ? "Codex 模式" : "标准模式";
        WriteModeBadge.Background = new SolidColorBrush(snap.CodexMode
            ? Color.FromArgb(40, 56, 189, 248)
            : Color.FromArgb(40, 148, 163, 184));
        WriteModeBadgeText.Foreground = new SolidColorBrush(snap.CodexMode
            ? Color.FromRgb(56, 189, 248)
            : Color.FromRgb(203, 213, 225));

        _binding = true;
        try
        {
            if (snap.IsOnline && snap.ActiveLayer < MelGeekMade90Protocol.LayerCount)
                _mgSelectedLayer = snap.ActiveLayer;
            MgLayerCombo.SelectedIndex = Math.Clamp((int)_mgSelectedLayer, 0, MelGeekMade90Protocol.LayerCount - 1);

            MgLedPowerChk.IsChecked = snap.LedPower;
            int mIdx = MelGeekMade90Protocol.MatrixLedModes.ToList().FindIndex(m => m.Code == snap.LedModeId);
            MgLedModeCombo.SelectedIndex = mIdx >= 0 ? mIdx : 1;
            MgLedBrightSlider.Value = Math.Clamp((int)snap.LedBrightness, 0, 100);
            MgLedBrightText.Text = $"背光亮度：{snap.LedBrightness}%";
            MgLedSpeedSlider.Value = Math.Clamp((int)snap.LedSpeed, 0, 100);
            MgLedSpeedText.Text = $"灯效速度：{snap.LedSpeed}%";
            _mgRgbR = snap.LedR;
            _mgRgbG = snap.LedG;
            _mgRgbB = snap.LedB;

            MgModeStatusText.Text = snap.IsOnline
                ? $"当前模式：{(snap.CodexMode ? "Codex 模式（0xFF00 + 小键盘 AI 映射生效）" : "标准键盘模式")} · 固件 {snap.FirmwareVersion ?? "--"}"
                : (snap.ErrorMessage ?? "未检测到 MADE90 配置接口");
        }
        finally
        {
            _binding = false;
        }

        RefreshMelGeekCanvasLabels();
        UpdateMelGeekSelectedKeyUi();
    }

    private void RefreshMelGeekCanvasLabels()
    {
        if (_mgSnapshot == null || !_mgSnapshot.Layers.TryGetValue(_mgSelectedLayer, out var layerKeys))
        {
            MgKeymapCanvas.SetKeymapOverlay(null);
            return;
        }

        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var customized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        MelGeekKeyBinding[]? baseLayerKeys = _mgSnapshot.Layers.TryGetValue(0, out var l0) ? l0 : null;

        foreach (var def in KeyboardLayoutCatalog.MelGeekMade90.Keys)
        {
            if (def.MatrixIndex is not { } idx || idx < 0 || idx >= layerKeys.Length)
                continue;
            var b = layerKeys[idx];
            labels[def.Id] = b.FormatLabel();
            if (b.IsCodexKey || b.IsMediaKey || (_mgSelectedLayer == 0 && b.IsStandardHidKey && b.Code != def.HidUsage)
                || (_mgSelectedLayer != 0 && baseLayerKeys != null && idx < baseLayerKeys.Length && b != baseLayerKeys[idx] && b.Code != 0x01))
            {
                customized.Add(def.Id);
            }
        }
        MgKeymapCanvas.SetKeymapOverlay(labels, customized, dirtyBadge: "映射");
    }

    private void UpdateMelGeekSelectedKeyUi()
    {
        if (_mgSelectedMatrixIndex is not { } idx)
        {
            MgSelectedKeyText.Text = "请在上方点击需要查看或修改的按键";
            MgTargetTypeCombo.SelectedIndex = 0;
            PopulateMelGeekTargetValues();
            return;
        }

        var def = KeyboardLayoutCatalog.MelGeekMade90.Keys.FirstOrDefault(k => k.MatrixIndex == idx);
        MelGeekKeyBinding? current = _mgSnapshot != null && _mgSnapshot.Layers.TryGetValue(_mgSelectedLayer, out var arr) && idx < arr.Length
            ? arr[idx]
            : null;
        string currentLabel = current?.FormatLabel() ?? def?.Label ?? $"#{idx}";
        MgSelectedKeyText.Text = $"物理键 [{def?.Label ?? idx.ToString()}]（索引 {idx}）· 当前层映射：{currentLabel}";

        _binding = true;
        try
        {
            if (current is { IsCodexKey: true })
                MgTargetTypeCombo.SelectedIndex = 1;
            else if (current is { IsMediaKey: true })
                MgTargetTypeCombo.SelectedIndex = 2;
            else
                MgTargetTypeCombo.SelectedIndex = 0;

            PopulateMelGeekTargetValues(current);
        }
        finally
        {
            _binding = false;
        }
    }

    private void PopulateMelGeekTargetValues(MelGeekKeyBinding? current = null)
    {
        int typeIdx = MgTargetTypeCombo.SelectedIndex;
        if (typeIdx == 1)
        {
            var items = MelGeekMade90Protocol.CodexCodeCatalog.Select(c => c.Label).ToList();
            MgTargetValueCombo.ItemsSource = items;
            int sel = current is { IsCodexKey: true }
                ? MelGeekMade90Protocol.CodexCodeCatalog.ToList().FindIndex(c => c.Code == current.Value.Code)
                : 0;
            MgTargetValueCombo.SelectedIndex = sel >= 0 ? sel : 0;
        }
        else if (typeIdx == 2)
        {
            var items = MediaKeyChoices.Select(m => m.Label).ToList();
            MgTargetValueCombo.ItemsSource = items;
            int sel = current is { IsMediaKey: true }
                ? Array.FindIndex(MediaKeyChoices, m => m.Code == current.Value.Code)
                : 0;
            MgTargetValueCombo.SelectedIndex = sel >= 0 ? sel : 0;
        }
        else
        {
            var items = StandardKeyChoices.Select(k => k.Label).ToList();
            MgTargetValueCombo.ItemsSource = items;
            int sel = current is { IsStandardHidKey: true }
                ? Array.FindIndex(StandardKeyChoices, k => k.Usage == current.Value.Code)
                : 0;
            MgTargetValueCombo.SelectedIndex = sel >= 0 ? sel : 0;
        }
    }

    private async Task WriteSelectedMelGeekKeyAsync()
    {
        if (_mgSelectedMatrixIndex is not { } idx)
        {
            MainWindow.ShowToast("请先在键位图上点选一颗按键。", InfoBarSeverity.Warning);
            return;
        }

        int vIdx = Math.Max(0, MgTargetValueCombo.SelectedIndex);
        MelGeekKeyBinding binding = MgTargetTypeCombo.SelectedIndex switch
        {
            1 => MelGeekKeyBinding.FromCodex(MelGeekMade90Protocol.CodexCodeCatalog[Math.Min(vIdx, MelGeekMade90Protocol.CodexCodeCatalog.Count - 1)].Code),
            2 => MelGeekKeyBinding.FromMedia(MediaKeyChoices[Math.Min(vIdx, MediaKeyChoices.Length - 1)].Code),
            _ => MelGeekKeyBinding.FromStandardHid(StandardKeyChoices[Math.Min(vIdx, StandardKeyChoices.Length - 1)].Usage),
        };

        byte layer = _mgSelectedLayer;
        byte keyIndex = (byte)idx;
        var res = await Task.Run(() => MelGeekMade90Provider.WriteKeyBinding(_deviceId, layer, keyIndex, binding));
        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
        if (res.Success)
        {
            MelGeekMade90Provider.TryGetCachedSnapshot(_deviceId, out _mgSnapshot);
            RefreshMelGeekCanvasLabels();
            UpdateMelGeekSelectedKeyUi();
        }
    }

    private async Task ApplyMelGeekLightingAsync()
    {
        bool power = MgLedPowerChk.IsChecked == true;
        int modeIdx = Math.Clamp(MgLedModeCombo.SelectedIndex, 0, MelGeekMade90Protocol.MatrixLedModes.Count - 1);
        byte modeId = MelGeekMade90Protocol.MatrixLedModes[modeIdx].Code;
        byte bright = (byte)Math.Clamp((int)Math.Round(MgLedBrightSlider.Value), 0, 100);
        byte speed = (byte)Math.Clamp((int)Math.Round(MgLedSpeedSlider.Value), 0, 100);
        byte r = _mgRgbR, g = _mgRgbG, b = _mgRgbB;

        var res = await Task.Run(() => MelGeekMade90Provider.SetMatrixLighting(_deviceId, power, modeId, r, g, b, bright, speed));
        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private async Task ApplyMelGeekOutframeAsync()
    {
        int idx = Math.Clamp(MgOutframeModeCombo.SelectedIndex, 0, MelGeekMade90Protocol.OutframeLedModes.Count - 1);
        byte effectId = MelGeekMade90Protocol.OutframeLedModes[idx].Code;
        var res = await Task.Run(() => MelGeekMade90Provider.SetOutframeMode(_deviceId, zone: 0x00, effectId));
        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private async Task ToggleMelGeekCodexModeAsync(bool enableCodex)
    {
        var res = await Task.Run(() => MelGeekMade90Provider.SetCodexMode(_deviceId, enableCodex));
        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        if (res.Success) await InitializeMelGeekAsync();
    }
}
