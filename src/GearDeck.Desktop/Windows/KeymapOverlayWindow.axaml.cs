using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using GearDeck.Core.Models;
using GearDeck.Desktop.Controls;
using GearDeck.Desktop.Services;

namespace GearDeck.Desktop.Windows;

/// <summary>半透明置顶键位与磁轴 RT 速查浮层窗口。</summary>
public partial class KeymapOverlayWindow : Window
{
    private static KeymapOverlayWindow? _instance;
    private readonly string _deviceId;
    private bool _showKeymapMode;

    public KeymapOverlayWindow() : this(string.Empty) { }

    public KeymapOverlayWindow(string deviceId)
    {
        _deviceId = deviceId;
        InitializeComponent();

        CloseOverlayBtn.Click += (_, _) => Close();
        ToggleModeBtn.Click += (_, _) =>
        {
            _showKeymapMode = !_showKeymapMode;
            ApplyContent();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source == this)
                BeginMoveDrag(e);
        };
        Closed += (_, _) =>
        {
            if (ReferenceEquals(_instance, this))
                _instance = null;
        };

        OverlayCanvas.MultiSelectEnabled = false;
        ApplyContent();
        if (Loc.IsEnglish)
            Loc.ApplyToTree(this);
    }

    public static void ShowFor(string? deviceId = null)
    {
        App.UiPost(() =>
        {
            if (_instance != null)
            {
                try { _instance.Close(); } catch { }
            }
            string resolvedId = !string.IsNullOrWhiteSpace(deviceId)
                ? deviceId
                : App.LastDevices.FirstOrDefault(d => d.Kind == DeviceKind.Keyboard)?.Id ?? string.Empty;
            _instance = new KeymapOverlayWindow(resolvedId);
            _instance.Show();
            _instance.Activate();
        });
    }

    private void ApplyContent()
    {
        var dev = string.IsNullOrWhiteSpace(_deviceId)
            ? App.LastDevices.FirstOrDefault(d => d.Kind == DeviceKind.Keyboard)
            : App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));

        var settings = App.Settings.Current;
        string? layoutId = !string.IsNullOrWhiteSpace(_deviceId) &&
            settings.PreferredKeyboardLayoutByDevice.TryGetValue(_deviceId, out string? savedLayout)
                ? savedLayout
                : null;

        var layout = !string.IsNullOrWhiteSpace(layoutId)
            ? KeyboardLayoutCatalog.GetById(layoutId)
            : KeyboardLayoutCatalog.ResolveDefaultLayout(dev);

        MagneticRtProfile? profile = null;
        if (!string.IsNullOrWhiteSpace(_deviceId) &&
            settings.ActiveMagneticProfileByDevice.TryGetValue(_deviceId, out string? profId))
        {
            profile = settings.MagneticProfiles.FirstOrDefault(p => string.Equals(p.Id, profId, StringComparison.OrdinalIgnoreCase));
        }
        profile ??= settings.MagneticProfiles.FirstOrDefault(p =>
            string.IsNullOrWhiteSpace(p.TargetDeviceId) ||
            string.Equals(p.TargetDeviceId, _deviceId, StringComparison.OrdinalIgnoreCase));
        profile ??= MagneticRtCompiler.BuildPresetProfile("fps_strafe", _deviceId, layout);

        OverlayCanvas.SetLayout(layout);
        OverlayCanvas.SetMagneticProfile(profile);
        OverlayCanvas.SetDisplayMode(_showKeymapMode ? KeyboardMatrixDisplayMode.Keymap : KeyboardMatrixDisplayMode.Magnetic);

        string devLabel = dev?.Name ?? "默认键盘配列";
        OverlayTitleText.Text = $"{devLabel} · {(_showKeymapMode ? "物理键位分布" : $"磁轴方案：{profile.Name}")}";
        ToggleModeBtn.Content = _showKeymapMode ? "切换磁轴 RT 视图" : "切换键位视图";

        OverlayLegendPanel.Children.Clear();
        if (!_showKeymapMode)
        {
            AddLegendPill("全局默认", "#64748B", MagneticRtCompiler.FormatTuningShort(profile.GlobalDefault));
            foreach (var grp in profile.Groups)
                AddLegendPill(grp.Name, grp.ColorHex, MagneticRtCompiler.FormatTuningShort(grp.Tuning));
            if (profile.PerKeyOverrides.Count > 0)
                AddLegendPill("单键覆写", "#F59E0B", $"已覆写 {profile.PerKeyOverrides.Count} 键");
        }
        else
        {
            AddLegendPill(layout.DisplayName, "#38BDF8", $"{layout.Keys.Count} 键");
        }
    }

    private void AddLegendPill(string title, string hex, string detail)
    {
        Color col = Color.TryParse(hex, out var parsed) ? parsed : Color.FromRgb(0x38, 0xBD, 0xF8);
        var pill = new Border
        {
            Margin = new Thickness(0, 0, 8, 4),
            Padding = new Thickness(8, 4),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(40, col.R, col.G, col.B)),
            BorderBrush = new SolidColorBrush(col),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = $"{title}: {detail}",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
            },
        };
        OverlayLegendPanel.Children.Add(pill);
    }
}
