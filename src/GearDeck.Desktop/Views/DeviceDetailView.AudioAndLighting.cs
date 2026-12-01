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
    private void BindHeadsetAudioAndLighting(DeviceTuningCapabilities caps)
    {
        bool hasChatMix = !string.IsNullOrWhiteSpace(caps.ChatMixSummary);
        bool hasAudio = caps.SupportsSidetone || caps.SupportsAncMode || caps.SupportsVoicePrompt
            || caps.SupportsEqualizer || hasChatMix;
        HeadsetAudioCard.IsVisible = hasAudio;
        if (hasAudio)
        {
            ChatMixText.IsVisible = hasChatMix;
            ChatMixText.Text = caps.ChatMixSummary ?? "";

            SidetoneSection.IsVisible = caps.SupportsSidetone;
            if (caps.SupportsSidetone)
            {
                SidetoneSwitch.IsChecked = caps.SidetoneEnabled;
                int maxSt = Math.Max(1, caps.MaxSidetoneLevel);
                int curSt = Math.Clamp(caps.CurrentSidetoneLevel, 0, maxSt);
                SafeSetSlider(SidetoneSlider, 0, maxSt, 1, curSt);
                SidetoneValueText.Text = $"{curSt} / {maxSt}";
            }

            AncSection.IsVisible = caps.SupportsAncMode && caps.SupportedAncModes.Count > 0;
            if (AncSection.IsVisible)
            {
                AncModesPanel.Children.Clear();
                foreach (var opt in caps.SupportedAncModes)
                {
                    int code = opt.Code;
                    var btn = new Button { Content = opt.Label, Classes = { "pill" } };
                    if (code == caps.CurrentAncMode) SetActiveButton(btn, true);
                    btn.Click += (_, _) => _ = ApplyUpdateAsync(new DeviceTuningUpdate { AncMode = code });
                    AncModesPanel.Children.Add(btn);
                }
            }

            EqSection.IsVisible = caps.SupportsEqualizer;
            if (caps.SupportsEqualizer)
            {
                EqEnableSwitch.IsChecked = caps.EqualizerEnabled;
                EqPresetsPanel.Children.Clear();
                foreach (var opt in caps.SupportedEqPresets)
                {
                    int code = opt.Code;
                    var btn = new Button { Content = opt.Label, Classes = { "pill" } };
                    if (caps.EqualizerEnabled && code == caps.CurrentEqPreset) SetActiveButton(btn, true);
                    btn.Click += (_, _) => _ = ApplyUpdateAsync(new DeviceTuningUpdate { Equalizer = (true, code) });
                    EqPresetsPanel.Children.Add(btn);
                }
                EqPresetsPanel.IsVisible = caps.SupportedEqPresets.Count > 0;
            }

            VoicePromptSwitch.IsVisible = caps.SupportsVoicePrompt;
            if (caps.SupportsVoicePrompt)
                VoicePromptSwitch.IsChecked = caps.VoicePromptEnabled;
        }

        DeviceLightingCard.IsVisible = caps.SupportsLighting;
        if (caps.SupportsLighting)
        {
            LightingModesPanel.Children.Clear();
            LightingModesPanel.IsVisible = caps.SupportedLightingModes.Count > 0;
            foreach (var opt in caps.SupportedLightingModes)
            {
                int mode = opt.Code;
                var btn = new Button { Content = opt.Label, Classes = { "pill" } };
                if (mode == caps.CurrentLightingMode) SetActiveButton(btn, true);
                btn.Click += (_, _) => _ = ApplyUpdateAsync(new DeviceTuningUpdate
                {
                    Lighting = (mode, (int)Math.Round(LightingBrightnessSlider.Value)),
                });
                LightingModesPanel.Children.Add(btn);
            }

            int maxB = Math.Max(1, caps.MaxLightingBrightness);
            int curB = Math.Clamp(caps.CurrentLightingBrightness, 0, maxB);
            SafeSetSlider(LightingBrightnessSlider, 0, maxB, 1, curB);
            LightingBrightnessText.Text = maxB == 100 ? $"{curB}%" : $"{curB} / {maxB}";
        }

        bool hasExtOpts = caps.FeatureToggles.Count > 0 || caps.ChoiceGroups.Count > 0;
        HardwareOptionsCard.IsVisible = hasExtOpts;
        if (hasExtOpts)
        {
            FeatureTogglesPanel.Children.Clear();
            FeatureTogglesPanel.IsVisible = caps.FeatureToggles.Count > 0;
            foreach (var t in caps.FeatureToggles)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                var left = new StackPanel { Spacing = 2, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                left.Children.Add(new TextBlock { Text = t.Label, FontWeight = Avalonia.Media.FontWeight.SemiBold });
                if (!string.IsNullOrWhiteSpace(t.Description))
                    left.Children.Add(new TextBlock { Text = t.Description, Classes = { "subtle" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 12 });
                var sw = new ToggleSwitch { IsChecked = t.Enabled, OnContent = "开", OffContent = "关", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                string key = t.Key;
                bool initial = t.Enabled;
                sw.IsCheckedChanged += (_, _) =>
                {
                    if (_binding || _caps == null || Environment.TickCount64 < _suppressPostBindUntilTick) return;
                    bool on = sw.IsChecked == true;
                    if (on == initial) return;
                    _ = ApplyUpdateAsync(new DeviceTuningUpdate { FeatureToggle = (key, on) });
                };
                Grid.SetColumn(left, 0);
                Grid.SetColumn(sw, 1);
                row.Children.Add(left);
                row.Children.Add(sw);
                FeatureTogglesPanel.Children.Add(row);
            }

            ChoiceGroupsPanel.Children.Clear();
            ChoiceGroupsPanel.IsVisible = caps.ChoiceGroups.Count > 0;
            foreach (var g in caps.ChoiceGroups)
            {
                var grp = new StackPanel { Spacing = 6 };
                grp.Children.Add(new TextBlock { Text = g.Label, Classes = { "subtle" } });
                if (!string.IsNullOrWhiteSpace(g.Description))
                    grp.Children.Add(new TextBlock { Text = g.Description, Classes = { "subtle" }, FontSize = 11, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
                var panel = new WrapPanel();
                string key = g.Key;
                foreach (var opt in g.Options)
                {
                    int code = opt.Code;
                    var btn = new Button { Content = opt.Label, Classes = { "pill" } };
                    if (code == g.CurrentCode) SetActiveButton(btn, true);
                    btn.Click += (_, _) => _ = ApplyUpdateAsync(new DeviceTuningUpdate { FeatureChoice = (key, code) });
                    panel.Children.Add(btn);
                }
                grp.Children.Add(panel);
                ChoiceGroupsPanel.Children.Add(grp);
            }
        }
    }

    private void OnSidetoneToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsSidetone || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        bool on = SidetoneSwitch.IsChecked == true;
        int lvl = (int)Math.Round(SidetoneSlider.Value);
        if (on && lvl == 0) lvl = Math.Max(1, _caps.MaxSidetoneLevel / 2);
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { Sidetone = (on, lvl) });
    }

    private void OnSidetoneSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_caps == null) return;
        int maxSt = Math.Max(1, _caps.MaxSidetoneLevel);
        SidetoneValueText.Text = $"{(int)Math.Round(e.NewValue)} / {maxSt}";
    }

    private void OnSidetoneSliderReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsSidetone) return;
        int lvl = (int)Math.Round(SidetoneSlider.Value);
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { Sidetone = (lvl > 0 && SidetoneSwitch.IsChecked != false, lvl) });
    }

    private void OnAncOrEqChanged() { }

    private void OnEqEnableToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsEqualizer || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        bool on = EqEnableSwitch.IsChecked == true;
        if (on == _caps.EqualizerEnabled) return;
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { Equalizer = (on, null) });
    }

    private void OnVoicePromptToggled(object? sender, RoutedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsVoicePrompt || Environment.TickCount64 < _suppressPostBindUntilTick) return;
        bool on = VoicePromptSwitch.IsChecked == true;
        if (on == _caps.VoicePromptEnabled) return;
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { VoicePromptEnabled = on });
    }

    private void OnLightingBrightnessChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        int maxB = _caps != null ? Math.Max(1, _caps.MaxLightingBrightness) : 100;
        int v = (int)Math.Round(e.NewValue);
        LightingBrightnessText.Text = maxB == 100 ? $"{v}%" : $"{v} / {maxB}";
    }

    private void OnLightingBrightnessReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (_binding || _caps == null || !_caps.SupportsLighting) return;
        int v = (int)Math.Round(LightingBrightnessSlider.Value);
        _ = ApplyUpdateAsync(new DeviceTuningUpdate { Lighting = (_caps.CurrentLightingMode, v) });
    }
}
