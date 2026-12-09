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
                : KeyboardLayoutCatalog.SelectActiveKeyboard(App.LastDevices)?.Id ?? string.Empty;
            _instance = new KeymapOverlayWindow(resolvedId);
            _instance.Show();
            _instance.Activate();
        });
    }

    private void ApplyContent()
    {
        var dev = string.IsNullOrWhiteSpace(_deviceId)
            ? KeyboardLayoutCatalog.SelectActiveKeyboard(App.LastDevices)
            : App.LastDevices.FirstOrDefault(d => string.Equals(d.Id, _deviceId, StringComparison.OrdinalIgnoreCase));

        string targetId = dev?.Id ?? _deviceId;
        var settings = App.Settings.Current;
        string? layoutId = !string.IsNullOrWhiteSpace(targetId) &&
            settings.PreferredKeyboardLayoutByDevice.TryGetValue(targetId, out string? savedLayout)
                ? savedLayout
                : null;

        var layout = !string.IsNullOrWhiteSpace(layoutId)
            ? KeyboardLayoutCatalog.GetById(layoutId)
            : KeyboardLayoutCatalog.ResolveDefaultLayout(dev);

        bool isMagnetic = KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(dev);
        ToggleModeBtn.IsVisible = isMagnetic;
        if (!isMagnetic)
            _showKeymapMode = true;

        MagneticRtProfile? profile = null;
        if (isMagnetic)
        {
            if (!string.IsNullOrWhiteSpace(targetId) &&
                settings.ActiveMagneticProfileByDevice.TryGetValue(targetId, out string? profId))
            {
                profile = settings.MagneticProfiles.FirstOrDefault(p => string.Equals(p.Id, profId, StringComparison.OrdinalIgnoreCase));
            }
            profile ??= settings.MagneticProfiles.FirstOrDefault(p =>
                string.IsNullOrWhiteSpace(p.TargetDeviceId) ||
                string.Equals(p.TargetDeviceId, targetId, StringComparison.OrdinalIgnoreCase));
            profile ??= MagneticRtCompiler.BuildPresetProfile("fps_strafe", targetId, layout);
        }

        Views.LeobogHi98View.TryGetKeymapOverlaySnapshot(targetId, out var leobogSnap);
        string? overlayLayerName = leobogSnap?.LayerName;
        IReadOnlyDictionary<string, string>? overlayLabels = leobogSnap?.Labels;
        IReadOnlyCollection<string>? overlayCustomized = leobogSnap?.CustomizedKeyIds;

        if (overlayLabels == null && GearDeck.Core.Providers.MelGeekMade90Provider.TryGetCachedSnapshot(targetId, out var mgSnap) && mgSnap != null)
        {
            byte layerIdx = mgSnap.ActiveLayer;
            if (mgSnap.Layers.TryGetValue(layerIdx, out var mgKeys))
            {
                var lbls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var cust = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var k in layout.Keys)
                {
                    if (k.MatrixIndex is { } mIdx && mIdx >= 0 && mIdx < mgKeys.Length)
                    {
                        var b = mgKeys[mIdx];
                        lbls[k.Id] = b.FormatLabel();
                        if (b.IsCodexKey || b.IsMediaKey || (layerIdx == 0 && b.IsStandardHidKey && b.Code != k.HidUsage))
                            cust.Add(k.Id);
                    }
                }
                overlayLabels = lbls;
                overlayCustomized = cust;
                overlayLayerName = layerIdx < GearDeck.Core.Providers.MelGeekMade90Protocol.LayerNames.Length
                    ? GearDeck.Core.Providers.MelGeekMade90Protocol.LayerNames[layerIdx]
                    : $"Layer {layerIdx}";
            }
        }

        OverlayCanvas.SetLayout(layout);
        if (overlayLabels != null)
            OverlayCanvas.SetKeymapOverlay(overlayLabels, overlayCustomized, dirtyBadge: "改键");
        else
            OverlayCanvas.SetKeymapOverlay(null);
        OverlayCanvas.SetMagneticProfile(profile);
        OverlayCanvas.SetDisplayMode(_showKeymapMode ? KeyboardMatrixDisplayMode.Keymap : KeyboardMatrixDisplayMode.Magnetic);

        string devLabel = dev?.Name ?? "默认键盘配列";
        OverlayTitleText.Text = $"{devLabel} · {(_showKeymapMode ? "键位速查" : $"磁轴方案：{profile!.Name}")}";
        OverlaySubtitleText.Text = isMagnetic && !_showKeymapMode
            ? "展示当前磁轴成组 RT 分区与单键触发行程（拖动空白区可移动 · 按 Esc 关闭）"
            : overlayLabels != null
                ? $"展示当前层（{overlayLayerName}）实际生效键位与已自定义改键（拖动空白区可移动 · 按 Esc 关闭）"
                : "展示当前键盘物理配列与键位分布（拖动空白区可移动 · 按 Esc 关闭）";
        ToggleModeBtn.Content = _showKeymapMode ? "切换磁轴 RT 视图" : "切换键位视图";

        OverlayLegendPanel.Children.Clear();
        if (!_showKeymapMode && profile != null)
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
            if (leobogSnap != null)
            {
                AddLegendPill("当前映射层", "#A78BFA", leobogSnap.LayerName);
                if (leobogSnap.CustomizedKeyIds.Count > 0)
                    AddLegendPill("自定义改键", "#10B981", $"已改 {leobogSnap.CustomizedKeyIds.Count} 键");
            }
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
