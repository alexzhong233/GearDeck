using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;
using GearDeck.Core.Models;

namespace GearDeck.Desktop.Views;

public partial class KeyboardStudioView : UserControl
{
    private sealed record ColorChoice(string Label, string Hex)
    {
        public override string ToString() => Label;
    }

    private static readonly ColorChoice[] GroupPalette =
    [
        new("冰蓝", "#38BDF8"),
        new("翡翠", "#34D399"),
        new("紫罗兰", "#A78BFA"),
        new("琥珀", "#FBBF24"),
        new("玫瑰", "#F472B6"),
        new("烈红", "#F87171"),
    ];

    private List<MagneticRtProfile> _deviceProfiles = [];
    private MagneticRtGroup? _selectedGroup;

    private void WireMagneticRtEvents()
    {
        GroupColorCombo.ItemsSource = GroupPalette;
        GroupColorCombo.SelectedIndex = 0;

        ProfileSelectCombo.SelectionChanged += (_, _) =>
        {
            if (_binding || ProfileSelectCombo.SelectedItem is not MagneticRtProfile p)
                return;
            _activeProfile = p;
            App.Settings.Current.ActiveMagneticProfileByDevice[_deviceId] = p.Id;
            App.Settings.Save();
            BindMagneticProfileToUi();
        };

        NewProfileBtn.Click += (_, _) => CreateNewBlankProfile();
        SaveProfileBtn.Click += (_, _) => PersistActiveProfile(showToast: true);
        ApplyMagneticBtn.Click += async (_, _) => await ApplyMagneticToHardwareAsync();

        PresetFpsBtn.Click += (_, _) => ApplyPresetTemplate("fps_strafe");
        PresetApexBtn.Click += (_, _) => ApplyPresetTemplate("apex_movement");
        PresetRhythmBtn.Click += (_, _) => ApplyPresetTemplate("rhythm_osu");
        PresetOfficeBtn.Click += (_, _) => ApplyPresetTemplate("office_safe");

        QuickWasdBtn.Click += (_, _) => StudioCanvas.SelectQuickZone("wasd");
        QuickSkillsBtn.Click += (_, _) => StudioCanvas.SelectQuickZone("skills");
        QuickNumbersBtn.Click += (_, _) => StudioCanvas.SelectQuickZone("numbers");
        QuickModsBtn.Click += (_, _) => StudioCanvas.SelectQuickZone("modifiers");
        QuickAllBtn.Click += (_, _) => StudioCanvas.SelectQuickZone("all");
        QuickClearBtn.Click += (_, _) => StudioCanvas.SelectQuickZone("clear");

        GroupSelectCombo.SelectionChanged += (_, _) =>
        {
            if (_binding) return;
            _selectedGroup = GroupSelectCombo.SelectedItem as MagneticRtGroup;
            BindSelectedGroupToUi();
            if (_selectedGroup != null && _selectedGroup.KeyIds.Count > 0)
                StudioCanvas.SetSelectedKeys(_selectedGroup.KeyIds, raiseEvent: true);
        };

        AddGroupBtn.Click += (_, _) => CreateNewGroupFromSelection();
        DeleteGroupBtn.Click += (_, _) => DeleteCurrentGroup();
        GroupNameBox.LostFocus += (_, _) => UpdateSelectedGroupFromUi();
        GroupColorCombo.SelectionChanged += (_, _) => UpdateSelectedGroupFromUi();
        GroupRtEnableChk.IsCheckedChanged += (_, _) => UpdateSelectedGroupFromUi();
        GroupContinuousChk.IsCheckedChanged += (_, _) => UpdateSelectedGroupFromUi();
        GroupApSlider.ValueChanged += (_, _) => UpdateSelectedGroupFromUi();
        GroupPressRtSlider.ValueChanged += (_, _) => UpdateSelectedGroupFromUi();
        GroupReleaseRtSlider.ValueChanged += (_, _) => UpdateSelectedGroupFromUi();

        AssignSelectedToGroupBtn.Click += (_, _) => AssignSelectionToGroup(remove: false);
        RemoveSelectedFromGroupBtn.Click += (_, _) => AssignSelectionToGroup(remove: true);

        ApplyPerKeyBtn.Click += (_, _) => ApplyPerKeyOverridesToSelection();
        ClearPerKeyBtn.Click += (_, _) => ClearPerKeyOverridesOnSelection();
        PerKeyApSlider.ValueChanged += (_, _) => RefreshPerKeyLabels();
        PerKeyPressRtSlider.ValueChanged += (_, _) => RefreshPerKeyLabels();
        PerKeyReleaseRtSlider.ValueChanged += (_, _) => RefreshPerKeyLabels();

        GlobalRtEnableChk.IsCheckedChanged += (_, _) => UpdateGlobalFromUi();
        GlobalApSlider.ValueChanged += (_, _) => UpdateGlobalFromUi();
        GlobalPressRtSlider.ValueChanged += (_, _) => UpdateGlobalFromUi();
        GlobalReleaseRtSlider.ValueChanged += (_, _) => UpdateGlobalFromUi();
        DeadzoneTopSlider.ValueChanged += (_, _) => UpdateGlobalFromUi();
        DeadzoneBottomSlider.ValueChanged += (_, _) => UpdateGlobalFromUi();
        SocdAdChk.IsCheckedChanged += (_, _) => UpdateSocdFromUi();
        SocdWsChk.IsCheckedChanged += (_, _) => UpdateSocdFromUi();

        ResetStudioStrafeBtn.Click += (_, _) =>
        {
            _strafeAnalyzer.Reset();
            UpdateStudioStrafeSummary();
        };
    }

    private void LoadProfilesForDevice()
    {
        var settings = App.Settings.Current;
        _deviceProfiles = settings.MagneticProfiles
            .Where(p => string.IsNullOrWhiteSpace(p.TargetDeviceId)
                || string.Equals(p.TargetDeviceId, _deviceId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (_deviceProfiles.Count == 0)
        {
            var initial = MagneticRtCompiler.BuildPresetProfile("fps_strafe", _deviceId, _layout);
            settings.MagneticProfiles.Add(initial);
            settings.ActiveMagneticProfileByDevice[_deviceId] = initial.Id;
            App.Settings.Save();
            _deviceProfiles.Add(initial);
        }

        settings.ActiveMagneticProfileByDevice.TryGetValue(_deviceId, out string? activeId);
        _activeProfile = _deviceProfiles.FirstOrDefault(p => string.Equals(p.Id, activeId, StringComparison.OrdinalIgnoreCase))
            ?? _deviceProfiles[0];

        if (_studioCaps?.BaseCapabilities is { SupportsAnalogSwitchTuning: true, LeftAnalogButton: { } hwCfg })
        {
            // 当固件已有现成全局 AP/RT 且当前尚未调整过，保持同步可见但不破坏玩家自建分组
            if (_activeProfile.Groups.Count == 0 && _activeProfile.PerKeyOverrides.Count == 0)
            {
                _activeProfile.GlobalDefault.ActuationMm = Math.Round(hwCfg.Actuation / 10.0, 1);
                _activeProfile.GlobalDefault.RapidTriggerEnabled = hwCfg.RapidTriggerEnabled;
                _activeProfile.GlobalDefault.PressSensitivityMm = Math.Round(hwCfg.RapidTrigger / 10.0, 1);
                _activeProfile.GlobalDefault.ReleaseSensitivityMm = Math.Round(hwCfg.RapidTrigger / 10.0, 1);
            }
        }

        BindMagneticProfileToUi();
    }

    private void BindMagneticProfileToUi()
    {
        bool prev = _binding;
        _binding = true;
        try
        {
            ProfileSelectCombo.ItemsSource = null;
            ProfileSelectCombo.ItemsSource = _deviceProfiles;
            ProfileSelectCombo.SelectedItem = _activeProfile;

            GroupSelectCombo.ItemsSource = null;
            GroupSelectCombo.ItemsSource = _activeProfile.Groups;
            _selectedGroup = _selectedGroup != null && _activeProfile.Groups.Contains(_selectedGroup)
                ? _selectedGroup
                : _activeProfile.Groups.FirstOrDefault();
            GroupSelectCombo.SelectedItem = _selectedGroup;

            var g = _activeProfile.GlobalDefault;
            GlobalRtEnableChk.IsChecked = g.RapidTriggerEnabled;
            GlobalApSlider.Value = Math.Clamp(g.ActuationMm, 0.1, 4.0);
            GlobalPressRtSlider.Value = Math.Clamp(g.PressSensitivityMm, 0.1, 2.5);
            GlobalReleaseRtSlider.Value = Math.Clamp(g.ReleaseSensitivityMm, 0.1, 2.5);
            DeadzoneTopSlider.Value = Math.Clamp(g.TopDeadzoneMm, 0.05, 1.0);
            DeadzoneBottomSlider.Value = Math.Clamp(g.BottomDeadzoneMm, 0.05, 1.0);

            SocdAdChk.IsChecked = _activeProfile.SocdPairs.Any(p =>
                string.Equals(p.LeftKeyId, "a", StringComparison.OrdinalIgnoreCase) && p.Mode != SocdMode.Off);
            SocdWsChk.IsChecked = _activeProfile.SocdPairs.Any(p =>
                string.Equals(p.LeftKeyId, "w", StringComparison.OrdinalIgnoreCase) && p.Mode != SocdMode.Off);

            RefreshGlobalLabels();
            BindSelectedGroupToUi();
            StudioCanvas.SetMagneticProfile(_activeProfile);
            UpdateSelectionInspector(StudioCanvas.SelectedKeyIds);
        }
        finally
        {
            _binding = prev;
        }
    }

    private void BindSelectedGroupToUi()
    {
        bool prev = _binding;
        _binding = true;
        try
        {
            bool hasGroup = _selectedGroup != null;
            GroupNameBox.IsEnabled = hasGroup;
            GroupColorCombo.IsEnabled = hasGroup;
            GroupRtEnableChk.IsEnabled = hasGroup;
            GroupContinuousChk.IsEnabled = hasGroup;
            GroupApSlider.IsEnabled = hasGroup;
            GroupPressRtSlider.IsEnabled = hasGroup;
            GroupReleaseRtSlider.IsEnabled = hasGroup;
            DeleteGroupBtn.IsEnabled = hasGroup;
            AssignSelectedToGroupBtn.IsEnabled = hasGroup;
            RemoveSelectedFromGroupBtn.IsEnabled = hasGroup;

            if (_selectedGroup == null)
            {
                GroupNameBox.Text = "";
                GroupKeysInfoText.Text = "当前方案暂无分组，可框选键帽后点击「+ 新建组」。";
                return;
            }

            GroupNameBox.Text = _selectedGroup.Name;
            GroupColorCombo.SelectedItem = GroupPalette.FirstOrDefault(c =>
                string.Equals(c.Hex, _selectedGroup.ColorHex, StringComparison.OrdinalIgnoreCase)) ?? GroupPalette[0];
            GroupKeysInfoText.Text = $"组成员：{_selectedGroup.KeyIds.Count} 键" +
                (_selectedGroup.KeyIds.Count > 0 ? $"（{string.Join(", ", _selectedGroup.KeyIds.Take(8))}{(_selectedGroup.KeyIds.Count > 8 ? "…" : "")}）" : "");

            var t = _selectedGroup.Tuning;
            GroupRtEnableChk.IsChecked = t.RapidTriggerEnabled;
            GroupContinuousChk.IsChecked = t.ContinuousRapidTrigger;
            GroupApSlider.Value = Math.Clamp(t.ActuationMm, 0.1, 4.0);
            GroupPressRtSlider.Value = Math.Clamp(t.PressSensitivityMm, 0.1, 2.5);
            GroupReleaseRtSlider.Value = Math.Clamp(t.ReleaseSensitivityMm, 0.1, 2.5);
            RefreshGroupLabels();
        }
        finally
        {
            _binding = prev;
        }
    }

    private void RefreshGroupLabels()
    {
        GroupApText.Text = string.Create(CultureInfo.InvariantCulture, $"触发行程 AP：{GroupApSlider.Value:0.0} mm");
        GroupPressRtText.Text = string.Create(CultureInfo.InvariantCulture, $"按下灵敏度：{GroupPressRtSlider.Value:0.0} mm");
        GroupReleaseRtText.Text = string.Create(CultureInfo.InvariantCulture, $"抬起复位灵敏度：{GroupReleaseRtSlider.Value:0.0} mm");
    }

    private void RefreshPerKeyLabels()
    {
        PerKeyApText.Text = string.Create(CultureInfo.InvariantCulture, $"单键触发行程：{PerKeyApSlider.Value:0.0} mm");
        PerKeyPressRtText.Text = string.Create(CultureInfo.InvariantCulture, $"单键按下 RT：{PerKeyPressRtSlider.Value:0.0} mm");
        PerKeyReleaseRtText.Text = string.Create(CultureInfo.InvariantCulture, $"单键抬起 RT：{PerKeyReleaseRtSlider.Value:0.0} mm");
    }

    private void RefreshGlobalLabels()
    {
        GlobalApText.Text = string.Create(CultureInfo.InvariantCulture, $"全局默认触发：{GlobalApSlider.Value:0.0} mm");
        GlobalPressRtText.Text = string.Create(CultureInfo.InvariantCulture, $"全局默认按下 RT：{GlobalPressRtSlider.Value:0.0} mm");
        GlobalReleaseRtText.Text = string.Create(CultureInfo.InvariantCulture, $"全局默认抬起 RT：{GlobalReleaseRtSlider.Value:0.0} mm");
        DeadzoneTopText.Text = string.Create(CultureInfo.InvariantCulture, $"顶部防抖死区：{DeadzoneTopSlider.Value:0.00} mm");
        DeadzoneBottomText.Text = string.Create(CultureInfo.InvariantCulture, $"触底防断触死区：{DeadzoneBottomSlider.Value:0.00} mm");
    }

    private void UpdateSelectedGroupFromUi()
    {
        if (_binding || _selectedGroup == null) return;
        _selectedGroup.Name = string.IsNullOrWhiteSpace(GroupNameBox.Text) ? "未命名组" : GroupNameBox.Text.Trim();
        if (GroupColorCombo.SelectedItem is ColorChoice cc)
            _selectedGroup.ColorHex = cc.Hex;
        _selectedGroup.Tuning.RapidTriggerEnabled = GroupRtEnableChk.IsChecked == true;
        _selectedGroup.Tuning.ContinuousRapidTrigger = GroupContinuousChk.IsChecked == true;
        _selectedGroup.Tuning.ActuationMm = Math.Round(GroupApSlider.Value, 1);
        _selectedGroup.Tuning.PressSensitivityMm = Math.Round(GroupPressRtSlider.Value, 1);
        _selectedGroup.Tuning.ReleaseSensitivityMm = Math.Round(GroupReleaseRtSlider.Value, 1);
        RefreshGroupLabels();
        StudioCanvas.RefreshStyles();
    }

    private void UpdateGlobalFromUi()
    {
        if (_binding) return;
        var g = _activeProfile.GlobalDefault;
        g.RapidTriggerEnabled = GlobalRtEnableChk.IsChecked == true;
        g.ActuationMm = Math.Round(GlobalApSlider.Value, 1);
        g.PressSensitivityMm = Math.Round(GlobalPressRtSlider.Value, 1);
        g.ReleaseSensitivityMm = Math.Round(GlobalReleaseRtSlider.Value, 1);
        g.TopDeadzoneMm = Math.Round(DeadzoneTopSlider.Value, 2);
        g.BottomDeadzoneMm = Math.Round(DeadzoneBottomSlider.Value, 2);
        RefreshGlobalLabels();
        StudioCanvas.RefreshStyles();
    }

    private void UpdateSocdFromUi()
    {
        if (_binding) return;
        _activeProfile.SocdPairs.Clear();
        if (SocdAdChk.IsChecked == true)
            _activeProfile.SocdPairs.Add(new SocdKeyPair("a", "d", SocdMode.LastInputPriority));
        if (SocdWsChk.IsChecked == true)
            _activeProfile.SocdPairs.Add(new SocdKeyPair("w", "s", SocdMode.LastInputPriority));
    }

    private void OnCanvasSelectionChanged(IReadOnlyList<string> selectedIds)
        => UpdateSelectionInspector(selectedIds);

    private void UpdateSelectionInspector(IReadOnlyList<string> selectedIds)
    {
        if (selectedIds.Count == 0)
        {
            SelectionSummaryText.Text = "未选中按键（点击或左键拖拽框选）";
            PerKeyTargetText.Text = "请在上方画布点击或框选需要单独覆写的按键";
            return;
        }

        SelectionSummaryText.Text = selectedIds.Count == 1
            ? $"已选 1 键：{selectedIds[0].ToUpperInvariant()}"
            : $"已框选 {selectedIds.Count} 键";

        var firstKey = _layout.FindKey(selectedIds[0]);
        if (firstKey == null) return;

        var resolved = MagneticRtCompiler.ResolveKey(_activeProfile, firstKey);
        string scopeTag = resolved.Scope switch
        {
            MagneticSettingScope.PerKey => "单键覆写",
            MagneticSettingScope.Group => $"分组「{resolved.GroupName}」",
            _ => "全局基线",
        };
        PerKeyTargetText.Text = selectedIds.Count == 1
            ? $"目标：{firstKey.Label} · 当前继承来源：{scopeTag}"
            : $"目标：批量 {selectedIds.Count} 键（参考首键来源：{scopeTag}）";

        bool prev = _binding;
        _binding = true;
        try
        {
            PerKeyRtEnableChk.IsChecked = resolved.Tuning.RapidTriggerEnabled;
            PerKeyContinuousChk.IsChecked = resolved.Tuning.ContinuousRapidTrigger;
            PerKeyApSlider.Value = Math.Clamp(resolved.Tuning.ActuationMm, 0.1, 4.0);
            PerKeyPressRtSlider.Value = Math.Clamp(resolved.Tuning.PressSensitivityMm, 0.1, 2.5);
            PerKeyReleaseRtSlider.Value = Math.Clamp(resolved.Tuning.ReleaseSensitivityMm, 0.1, 2.5);
            RefreshPerKeyLabels();
        }
        finally
        {
            _binding = prev;
        }
    }

    private void CreateNewGroupFromSelection()
    {
        var keys = StudioCanvas.SelectedKeyIds.ToList();
        if (keys.Count == 0)
            keys = new[] { "w", "a", "s", "d" }.Where(id => _layout.FindKey(id) != null).ToList();

        foreach (var grp in _activeProfile.Groups)
            grp.KeyIds.RemoveAll(id => keys.Contains(id, StringComparer.OrdinalIgnoreCase));

        var color = GroupPalette[_activeProfile.Groups.Count % GroupPalette.Length].Hex;
        var created = new MagneticRtGroup
        {
            Name = $"自定义组 {_activeProfile.Groups.Count + 1}",
            ColorHex = color,
            KeyIds = keys,
            Tuning = new MagneticKeyTuning
            {
                ActuationMm = 0.4,
                RapidTriggerEnabled = true,
                PressSensitivityMm = 0.1,
                ReleaseSensitivityMm = 0.1,
                ContinuousRapidTrigger = true,
            },
        };
        _activeProfile.Groups.Add(created);
        _selectedGroup = created;
        BindMagneticProfileToUi();
        PersistActiveProfile(showToast: false);
    }

    private void DeleteCurrentGroup()
    {
        if (_selectedGroup == null) return;
        _activeProfile.Groups.Remove(_selectedGroup);
        _selectedGroup = _activeProfile.Groups.FirstOrDefault();
        BindMagneticProfileToUi();
        PersistActiveProfile(showToast: false);
    }

    private void AssignSelectionToGroup(bool remove)
    {
        if (_selectedGroup == null) return;
        var selected = StudioCanvas.SelectedKeyIds;
        if (selected.Count == 0)
        {
            MainWindow.ShowToast("请先在上方键阵画布中点击或框选按键。", InfoBarSeverity.Warning);
            return;
        }

        if (remove)
        {
            _selectedGroup.KeyIds.RemoveAll(k => selected.Contains(k, StringComparer.OrdinalIgnoreCase));
        }
        else
        {
            foreach (var grp in _activeProfile.Groups)
            {
                if (!ReferenceEquals(grp, _selectedGroup))
                    grp.KeyIds.RemoveAll(k => selected.Contains(k, StringComparer.OrdinalIgnoreCase));
            }
            foreach (string id in selected)
            {
                if (!_selectedGroup.KeyIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                    _selectedGroup.KeyIds.Add(id);
            }
        }
        BindMagneticProfileToUi();
        PersistActiveProfile(showToast: false);
    }

    private void ApplyPerKeyOverridesToSelection()
    {
        var selected = StudioCanvas.SelectedKeyIds;
        if (selected.Count == 0)
        {
            MainWindow.ShowToast("请先在画布中选中要设置单键 RT 的按键。", InfoBarSeverity.Warning);
            return;
        }

        var tuning = new MagneticKeyTuning
        {
            ActuationMm = Math.Round(PerKeyApSlider.Value, 1),
            RapidTriggerEnabled = PerKeyRtEnableChk.IsChecked == true,
            PressSensitivityMm = Math.Round(PerKeyPressRtSlider.Value, 1),
            ReleaseSensitivityMm = Math.Round(PerKeyReleaseRtSlider.Value, 1),
            ContinuousRapidTrigger = PerKeyContinuousChk.IsChecked == true,
            TopDeadzoneMm = Math.Round(DeadzoneTopSlider.Value, 2),
            BottomDeadzoneMm = Math.Round(DeadzoneBottomSlider.Value, 2),
        };

        foreach (string id in selected)
            _activeProfile.PerKeyOverrides[id] = tuning.Clone();

        BindMagneticProfileToUi();
        PersistActiveProfile(showToast: false);
        MainWindow.ShowToast($"已为 {selected.Count} 枚按键设置独立单键 RT 参数。", InfoBarSeverity.Success);
    }

    private void ClearPerKeyOverridesOnSelection()
    {
        var selected = StudioCanvas.SelectedKeyIds;
        if (selected.Count == 0)
        {
            _activeProfile.PerKeyOverrides.Clear();
        }
        else
        {
            foreach (string id in selected)
                _activeProfile.PerKeyOverrides.Remove(id);
        }
        BindMagneticProfileToUi();
        PersistActiveProfile(showToast: false);
        MainWindow.ShowToast("已清除所选按键的单键覆写（回退到分组或全局配置）。", InfoBarSeverity.Informational);
    }

    private void ApplyPresetTemplate(string presetKind)
    {
        var preset = MagneticRtCompiler.BuildPresetProfile(presetKind, _deviceId, _layout);
        preset.Id = _activeProfile.Id;
        int idx = App.Settings.Current.MagneticProfiles.FindIndex(p => string.Equals(p.Id, _activeProfile.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            App.Settings.Current.MagneticProfiles[idx] = preset;
        else
            App.Settings.Current.MagneticProfiles.Add(preset);

        _activeProfile = preset;
        _selectedGroup = _activeProfile.Groups.FirstOrDefault();
        LoadProfilesForDevice();
        App.Settings.Save();
        MainWindow.ShowToast($"已载入玩家模板：{preset.Name}", InfoBarSeverity.Success);
    }

    private void CreateNewBlankProfile()
    {
        var profile = MagneticRtCompiler.BuildPresetProfile("fps_strafe", _deviceId, _layout);
        profile.Name = $"自定义方案 {_deviceProfiles.Count + 1}";
        App.Settings.Current.MagneticProfiles.Add(profile);
        App.Settings.Current.ActiveMagneticProfileByDevice[_deviceId] = profile.Id;
        App.Settings.Save();
        LoadProfilesForDevice();
        MainWindow.ShowToast($"已新建磁轴方案：{profile.Name}", InfoBarSeverity.Success);
    }

    private void PersistActiveProfile(bool showToast)
    {
        var list = App.Settings.Current.MagneticProfiles;
        int idx = list.FindIndex(p => string.Equals(p.Id, _activeProfile.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            list[idx] = _activeProfile;
        else
            list.Add(_activeProfile);
        App.Settings.Current.ActiveMagneticProfileByDevice[_deviceId] = _activeProfile.Id;
        App.Settings.Save();
        if (showToast)
            MainWindow.ShowToast($"已保存方案「{_activeProfile.Name}」。", InfoBarSeverity.Success);
    }

    private async Task ApplyMagneticToHardwareAsync()
    {
        PersistActiveProfile(showToast: false);
        var res = await App.Devices.ApplyMagneticRtProfileAsync(_deviceId, _activeProfile, _layout);
        MainWindow.ShowToast(res.Message, res.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }
}
