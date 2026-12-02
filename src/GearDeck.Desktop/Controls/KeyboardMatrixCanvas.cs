using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using GearDeck.Core.Models;

namespace GearDeck.Desktop.Controls;

public enum KeyboardMatrixDisplayMode
{
    Magnetic,
    Keymap,
    Nkro,
}

/// <summary>
/// 通用可复用键盘矩阵画布控件：
/// 支持多物理配列（60%/65%/75%/TKL/98%/100%）、点击/Ctrl 多选、拖拽框选、快捷选区、
/// 磁轴分组着色 + 单键/组 RT 角标、以及全键无冲实时按键高亮。
/// </summary>
public sealed class KeyboardMatrixCanvas : Viewbox
{
    private readonly Canvas _canvas;
    private readonly Rectangle _selectionBox;
    private readonly Dictionary<string, Border> _keyBorders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _keyLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _keyBadges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Border> _keyGroupBars = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _selectedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pressedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirtyKeys = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _keymapLabels = new(StringComparer.OrdinalIgnoreCase);
    private string _dirtyBadgeText = "待写";

    private KeyboardLayoutDescriptor _layout = KeyboardLayoutCatalog.Ansi75;
    private KeyboardMatrixDisplayMode _mode = KeyboardMatrixDisplayMode.Magnetic;
    private MagneticRtProfile? _magneticProfile;
    private bool _multiSelectEnabled = true;

    private bool _dragging;
    private Point _dragStart;

    public event Action<IReadOnlyList<string>>? SelectionChanged;

    public KeyboardLayoutDescriptor Layout => _layout;
    public IReadOnlyList<string> SelectedKeyIds => _selectedKeys.ToList();

    public bool MultiSelectEnabled
    {
        get => _multiSelectEnabled;
        set => _multiSelectEnabled = value;
    }

    public KeyboardMatrixCanvas()
    {
        Stretch = Stretch.Uniform;
        MaxHeight = 250;

        _canvas = new Canvas
        {
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x18, 0x21)),
            ClipToBounds = true,
        };
        _selectionBox = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            StrokeThickness = 1.2,
            Fill = new SolidColorBrush(Color.FromArgb(45, 0x38, 0xBD, 0xF8)),
            IsVisible = false,
            IsHitTestVisible = false,
        };

        _canvas.PointerPressed += OnCanvasPointerPressed;
        _canvas.PointerMoved += OnCanvasPointerMoved;
        _canvas.PointerReleased += OnCanvasPointerReleased;

        Child = new Border
        {
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Background = _canvas.Background,
            Child = _canvas,
        };
        RebuildVisualTree();
    }

    public void SetLayout(KeyboardLayoutDescriptor layout)
    {
        _layout = layout;
        _selectedKeys.RemoveWhere(id => layout.FindKey(id) == null);
        RebuildVisualTree();
        RefreshStyles();
    }

    public void SetDisplayMode(KeyboardMatrixDisplayMode mode)
    {
        _mode = mode;
        RefreshStyles();
    }

    public void SetMagneticProfile(MagneticRtProfile? profile)
    {
        _magneticProfile = profile;
        RefreshStyles();
    }

    public void SetKeymapOverlay(IReadOnlyDictionary<string, string>? labels, IEnumerable<string>? dirtyKeyIds = null, string dirtyBadge = "待写")
    {
        _keymapLabels = labels != null
            ? new Dictionary<string, string>(labels, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _dirtyBadgeText = string.IsNullOrWhiteSpace(dirtyBadge) ? "待写" : dirtyBadge;
        _dirtyKeys.Clear();
        if (dirtyKeyIds != null)
        {
            foreach (string id in dirtyKeyIds)
                _dirtyKeys.Add(id);
        }
        RefreshStyles();
    }

    public void SetPressedKeys(IEnumerable<string> keyIds)
    {
        _pressedKeys.Clear();
        foreach (string id in keyIds)
            _pressedKeys.Add(id);
        RefreshStyles();
    }

    public void SetSelectedKeys(IEnumerable<string> keyIds, bool raiseEvent = false)
    {
        _selectedKeys.Clear();
        foreach (string id in keyIds)
        {
            if (_layout.FindKey(id) != null)
                _selectedKeys.Add(id);
        }
        RefreshStyles();
        if (raiseEvent)
            SelectionChanged?.Invoke(SelectedKeyIds);
    }

    public void SelectQuickZone(string zoneKey)
    {
        _selectedKeys.Clear();
        IEnumerable<string> targets = zoneKey.ToLowerInvariant() switch
        {
            "wasd" => ["w", "a", "s", "d"],
            "numbers" => ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"],
            "skills" => ["q", "e", "r", "f", "c", "g", "tab"],
            "modifiers" => ["lshift", "lctrl", "lalt", "space"],
            "arrows" => ["up", "down", "left", "right"],
            "all" => _layout.Keys.Select(k => k.Id),
            _ => Array.Empty<string>(),
        };

        foreach (string id in targets)
        {
            if (_layout.FindKey(id) != null)
                _selectedKeys.Add(id);
        }

        RefreshStyles();
        SelectionChanged?.Invoke(SelectedKeyIds);
    }

    private void RebuildVisualTree()
    {
        _canvas.Children.Clear();
        _keyBorders.Clear();
        _keyLabels.Clear();
        _keyBadges.Clear();
        _keyGroupBars.Clear();

        double maxRight = _layout.Keys.Count > 0 ? _layout.Keys.Max(k => k.X + k.Width) + 14.0 : 0;
        double maxBottom = _layout.Keys.Count > 0 ? _layout.Keys.Max(k => k.Y + k.Height) + 14.0 : 0;
        _canvas.Width = Math.Max(300, Math.Max(_layout.CanvasWidth, maxRight));
        _canvas.Height = Math.Max(140, Math.Max(_layout.CanvasHeight, maxBottom));

        foreach (var key in _layout.Keys)
        {
            var topGroupBar = new Border
            {
                Height = 2.5,
                CornerRadius = new CornerRadius(2),
                IsVisible = false,
                Margin = new Thickness(2, 1, 2, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };

            double fontSize = key.Label.Length >= 5 && key.Width < 40 ? 7.5
                : key.Label.Length > 3 ? 8.5
                : 10.5;
            var labelText = new TextBlock
            {
                Text = key.Label,
                FontSize = fontSize,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xEB, 0xF0, 0xF8)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(1, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var badgeText = new TextBlock
            {
                Text = "",
                FontSize = 7.2,
                Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1.5),
                IsVisible = false,
            };

            var contentGrid = new Grid();
            contentGrid.Children.Add(topGroupBar);
            contentGrid.Children.Add(labelText);
            contentGrid.Children.Add(badgeText);

            var border = new Border
            {
                Width = Math.Max(12, key.Width),
                Height = Math.Max(12, key.Height),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1.2),
                Child = contentGrid,
                Tag = key.Id,
            };
            ToolTip.SetTip(border, key.Label);

            Canvas.SetLeft(border, key.X);
            Canvas.SetTop(border, key.Y);
            _canvas.Children.Add(border);

            _keyBorders[key.Id] = border;
            _keyLabels[key.Id] = labelText;
            _keyBadges[key.Id] = badgeText;
            _keyGroupBars[key.Id] = topGroupBar;
        }

        _canvas.Children.Add(_selectionBox);
    }

    public void RefreshStyles()
    {
        foreach (var key in _layout.Keys)
        {
            if (!_keyBorders.TryGetValue(key.Id, out var border)) continue;
            var labelText = _keyLabels[key.Id];
            var badgeText = _keyBadges[key.Id];
            var groupBar = _keyGroupBars[key.Id];

            bool selected = _selectedKeys.Contains(key.Id);
            bool pressed = _pressedKeys.Contains(key.Id);

            Color fill = Color.FromRgb(0x23, 0x29, 0x36);
            Color stroke = Color.FromRgb(0x3B, 0x45, 0x59);
            string badge = "";
            bool showBar = false;
            Color barColor = Colors.Transparent;
            string tip = $"{key.Label} ({key.Id})";

            if (_mode == KeyboardMatrixDisplayMode.Magnetic && _magneticProfile != null)
            {
                var resolved = MagneticRtCompiler.ResolveKey(_magneticProfile, key);
                var t = resolved.Tuning;
                badge = t.RapidTriggerEnabled
                    ? string.Create(CultureInfo.InvariantCulture, $"{t.ActuationMm:0.0}·R{t.PressSensitivityMm:0.0}")
                    : string.Create(CultureInfo.InvariantCulture, $"{t.ActuationMm:0.0}");

                if (resolved.Scope == MagneticSettingScope.PerKey)
                {
                    fill = Color.FromRgb(0x3A, 0x2B, 0x16);
                    stroke = Color.FromRgb(0xF5, 0x9E, 0x0B);
                    showBar = true;
                    barColor = Color.FromRgb(0xF5, 0x9E, 0x0B);
                }
                else if (resolved.Scope == MagneticSettingScope.Group)
                {
                    Color grpCol = TryParseHexColor(resolved.GroupColorHex, Color.FromRgb(0x38, 0xBD, 0xF8));
                    fill = Color.FromRgb(
                        (byte)(0x1C + grpCol.R * 0.16),
                        (byte)(0x21 + grpCol.G * 0.16),
                        (byte)(0x2C + grpCol.B * 0.16));
                    stroke = grpCol;
                    showBar = true;
                    barColor = grpCol;
                }
                else if (t.RapidTriggerEnabled)
                {
                    fill = Color.FromRgb(0x1E, 0x2C, 0x3A);
                }

                string scopeLabel = resolved.Scope switch
                {
                    MagneticSettingScope.PerKey => "单键覆写",
                    MagneticSettingScope.Group => $"分组: {resolved.GroupName}",
                    _ => "全局默认",
                };
                tip = $"{key.Label} | {scopeLabel} | {MagneticRtCompiler.FormatTuningShort(t)}";
            }
            else if (_mode == KeyboardMatrixDisplayMode.Keymap)
            {
                if (_keymapLabels.TryGetValue(key.Id, out string? customLbl) && !string.IsNullOrWhiteSpace(customLbl))
                {
                    labelText.Text = customLbl;
                }
                else
                {
                    labelText.Text = key.Label;
                }
                if (_dirtyKeys.Contains(key.Id))
                {
                    fill = Color.FromRgb(0x1E, 0x33, 0x4A);
                    stroke = Color.FromRgb(0x38, 0xBD, 0xF8);
                    badge = _dirtyBadgeText;
                }
            }
            else if (_mode == KeyboardMatrixDisplayMode.Nkro)
            {
                labelText.Text = key.Label;
                badge = "";
            }

            if (pressed)
            {
                fill = Color.FromRgb(0x10, 0xB9, 0x81);
                stroke = Color.FromRgb(0x6E, 0xE7, 0xB7);
            }
            else if (selected)
            {
                stroke = Color.FromRgb(0xFF, 0xFF, 0xFF);
                border.BorderThickness = new Thickness(2.0);
            }
            else
            {
                border.BorderThickness = new Thickness(1.2);
            }

            if (_mode != KeyboardMatrixDisplayMode.Keymap)
                labelText.Text = key.Label;

            border.Background = new SolidColorBrush(fill);
            border.BorderBrush = new SolidColorBrush(stroke);
            badgeText.Text = badge;
            badgeText.IsVisible = !string.IsNullOrEmpty(badge);
            labelText.VerticalAlignment = badgeText.IsVisible ? VerticalAlignment.Top : VerticalAlignment.Center;
            labelText.Margin = badgeText.IsVisible ? new Thickness(1, 4, 1, 0) : new Thickness(1, 0);
            groupBar.IsVisible = showBar;
            groupBar.Background = new SolidColorBrush(barColor);
            ToolTip.SetTip(border, tip);
        }
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas);
        if (!pt.Properties.IsLeftButtonPressed)
            return;

        _dragStart = pt.Position;
        _dragging = true;
        e.Pointer.Capture(_canvas);
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging || !_multiSelectEnabled)
            return;

        var cur = e.GetPosition(_canvas);
        double dx = Math.Abs(cur.X - _dragStart.X);
        double dy = Math.Abs(cur.Y - _dragStart.Y);
        if (dx < 6 && dy < 6)
        {
            _selectionBox.IsVisible = false;
            return;
        }

        double x = Math.Min(_dragStart.X, cur.X);
        double y = Math.Min(_dragStart.Y, cur.Y);
        Canvas.SetLeft(_selectionBox, x);
        Canvas.SetTop(_selectionBox, y);
        _selectionBox.Width = dx;
        _selectionBox.Height = dy;
        _selectionBox.IsVisible = true;
    }

    private void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging)
            return;
        _dragging = false;
        e.Pointer.Capture(null);

        var end = e.GetPosition(_canvas);
        bool keepExisting = _multiSelectEnabled &&
            (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Shift));

        if (_selectionBox.IsVisible && _multiSelectEnabled)
        {
            double x1 = Math.Min(_dragStart.X, end.X);
            double y1 = Math.Min(_dragStart.Y, end.Y);
            double x2 = Math.Max(_dragStart.X, end.X);
            double y2 = Math.Max(_dragStart.Y, end.Y);
            var box = new Rect(x1, y1, x2 - x1, y2 - y1);

            if (!keepExisting)
                _selectedKeys.Clear();

            foreach (var key in _layout.Keys)
            {
                var keyRect = new Rect(key.X, key.Y, key.Width, key.Height);
                if (box.Intersects(keyRect))
                    _selectedKeys.Add(key.Id);
            }
        }
        else
        {
            var hitKey = _layout.Keys.FirstOrDefault(k =>
                end.X >= k.X && end.X <= k.X + k.Width &&
                end.Y >= k.Y && end.Y <= k.Y + k.Height);

            if (hitKey != null)
            {
                if (keepExisting)
                {
                    if (!_selectedKeys.Add(hitKey.Id))
                        _selectedKeys.Remove(hitKey.Id);
                }
                else
                {
                    _selectedKeys.Clear();
                    _selectedKeys.Add(hitKey.Id);
                }
            }
            else if (!keepExisting)
            {
                _selectedKeys.Clear();
            }
        }

        _selectionBox.IsVisible = false;
        RefreshStyles();
        SelectionChanged?.Invoke(SelectedKeyIds);
    }

    private static Color TryParseHexColor(string? hex, Color fallback)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var parsed))
            return parsed;
        return fallback;
    }
}
