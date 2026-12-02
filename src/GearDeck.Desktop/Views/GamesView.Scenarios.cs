using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using GearDeck.Core.Models;
using GearDeck.Desktop.Services;

namespace GearDeck.Desktop.Views;

public partial class GamesView
{
    private void RebuildScenarioCards()
    {
        if (ScenariosHost == null)
            return;

        var settings = App.Settings.Current;
        bool enabled = settings.ScenariosEnabled;
        string activeId = settings.ActiveScenarioId ?? string.Empty;
        bool wasBinding = _binding;
        _binding = true;
        try
        {
            NewScenarioBtn.IsEnabled = enabled;
            ScenariosHost.Opacity = enabled ? 1.0 : 0.45;
            ScenariosHost.IsHitTestVisible = enabled;
            ScenariosHost.Children.Clear();
            _scenariosGrid = null;

            var activeSc = enabled && !string.IsNullOrWhiteSpace(activeId)
                ? settings.Scenarios.FirstOrDefault(x => string.Equals(x.Id, activeId, StringComparison.OrdinalIgnoreCase))
                : null;
            ClearScenarioBtn.IsVisible = activeSc != null;
            ScenarioActiveStatusText.Text = !enabled
                ? "场景功能已关闭（已从菜单栏 / 托盘隐藏）"
                : activeSc != null
                    ? $"当前生效：{activeSc.Name}"
                    : "当前状态：默认（不应用任何手动场景）";

            var scenarios = settings.Scenarios;
            if (scenarios.Count == 0)
            {
                ScenariosHost.Children.Add(new TextBlock
                {
                    Text = "暂无场景模式，请点击右上角「+ 新建场景」创建。",
                    Classes = { "meta" },
                });
                return;
            }

            var magneticKeyboards = App.LastDevices
                .Where(d => d.Kind == DeviceKind.Keyboard && KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(d))
                .ToList();

            Panel container;
            if (_isCardMode)
            {
                _scenariosGrid = new UniformGrid
                {
                    Columns = ComputeRightPaneColumns(ScenariosHost),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                container = _scenariosGrid;
            }
            else
            {
                container = new StackPanel { Spacing = 8 };
            }

            foreach (var sc in scenarios)
            {
                sc.PerDeviceTargets ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                sc.PerKeyboardMagneticTargets ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bool isActive = enabled && string.Equals(sc.Id, activeId, StringComparison.OrdinalIgnoreCase);
                container.Children.Add(BuildCompactScenarioCard(sc, isActive, magneticKeyboards, scenarios.Count));
            }

            ScenariosHost.Children.Add(container);
        }
        finally
        {
            _binding = wasBinding;
        }
    }

    private Border BuildCompactScenarioCard(
        ScenarioPreset sc,
        bool isActive,
        List<PeripheralDevice> magneticKeyboards,
        int totalScenarioCount)
    {
        var stack = new StackPanel { Spacing = 6 };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleRow.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(sc.Name) ? "未命名场景" : sc.Name,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (isActive)
        {
            titleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1.5),
                Background = new SolidColorBrush(Color.FromArgb(40, 16, 185, 129)),
                Child = new TextBlock
                {
                    Text = "● 生效",
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153)),
                },
            });
        }
        header.Children.Add(titleRow);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (isActive)
        {
            var cancelBtn = new Button
            {
                Content = "取消",
                Padding = new Thickness(8, 4),
                FontSize = 11.5,
            };
            cancelBtn.Click += (_, _) => App.Scenarios.ClearActiveScenario();
            actions.Children.Add(cancelBtn);
        }
        else
        {
            var applyBtn = new Button
            {
                Content = "应用",
                Padding = new Thickness(8, 4),
                FontSize = 11.5,
                Classes = { "accent" },
            };
            applyBtn.Click += async (_, _) => await App.Scenarios.ApplyScenarioAsync(sc.Id);
            actions.Children.Add(applyBtn);
        }

        var configBtn = new Button
        {
            Content = "配置",
            Padding = new Thickness(8, 4),
            FontSize = 11.5,
        };
        configBtn.Click += async (_, _) => await OpenScenarioEditorDialogAsync(sc);
        actions.Children.Add(configBtn);

        var deleteBtn = new Button
        {
            Content = "×",
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            FontSize = 13,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsEnabled = totalScenarioCount > 1,
        };
        ToolTip.SetTip(deleteBtn, "删除场景");
        deleteBtn.Click += (_, _) =>
        {
            var settings = App.Settings.Current;
            if (settings.Scenarios.Count <= 1)
                return;
            settings.Scenarios.RemoveAll(x => string.Equals(x.Id, sc.Id, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(settings.ActiveScenarioId, sc.Id, StringComparison.OrdinalIgnoreCase))
                settings.ActiveScenarioId = string.Empty;
            App.Settings.Save();
            RebuildScenarioCards();
            App.RefreshWidget();
            MainWindow.ShowToast($"已删除场景「{sc.Name}」", InfoBarSeverity.Informational);
        };
        actions.Children.Add(deleteBtn);

        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        stack.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(sc.Description))
        {
            stack.Children.Add(new TextBlock
            {
                Text = sc.Description,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                Foreground = BrushRes("TextFillColorSecondaryBrush"),
            });
        }

        var pills = new WrapPanel { Margin = new Thickness(0, 1, 0, 0) };
        string pollSummary = sc.PreferredMousePollingHz is { } hz and > 0 ? $"{hz} Hz" : "鼠标不改";
        AddSummaryPill(pills, pollSummary, sc.PreferredMousePollingHz is > 0 ? "#38BDF8" : "#94A3B8");
        if (sc.ReduceLighting)
            AddSummaryPill(pills, "降背光 25%", "#F59E0B");
        if (magneticKeyboards.Count > 0 && !string.IsNullOrWhiteSpace(sc.PreferredMagneticPresetKind))
            AddSummaryPill(pills, FormatMagneticKindLabel(sc.PreferredMagneticPresetKind), "#A78BFA");

        int boundDevices = sc.PerDeviceTargets.Values.Count(v => !GameProfileRuleMatcher.ParseTarget(v).IsEmpty)
            + sc.PerKeyboardMagneticTargets.Values.Count(v => !string.IsNullOrWhiteSpace(v));
        if (boundDevices > 0)
            AddSummaryPill(pills, $"已绑 {boundDevices} 台预设", "#10B981");
        stack.Children.Add(pills);

        return new Border
        {
            Margin = _isCardMode ? new Thickness(0, 0, 8, 8) : new Thickness(0),
            Background = BrushRes("SubtleFillColorSecondaryBrush"),
            BorderBrush = isActive
                ? new SolidColorBrush(Color.FromRgb(16, 185, 129))
                : BrushRes("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(isActive ? 1.5 : 1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            Child = stack,
        };
    }

    private async Task OpenScenarioEditorDialogAsync(ScenarioPreset? existing)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;

        var nameBox = new TextBox
        {
            Text = existing?.Name ?? string.Empty,
            Watermark = "例如：FPS 电竞 / 静音办公",
        };
        var descBox = new TextBox
        {
            Text = existing?.Description ?? string.Empty,
            Watermark = "简述用途（同步显示在托盘菜单）",
        };

        var pollingCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var pollingOpts = new (int? Hz, string Label)[]
        {
            (null, "不限制（仅按下方每台设备绑定的预设）"),
            (125, "125 Hz（极致省电）"),
            (250, "250 Hz（轻量办公）"),
            (500, "500 Hz（省电续航）"),
            (1000, "1000 Hz（标准均衡）"),
            (2000, "2000 Hz（高频竞技）"),
            (4000, "4000 Hz（电竞低延迟）"),
            (8000, "8000 Hz（极速采样）"),
        };
        foreach (var opt in pollingOpts)
            pollingCombo.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt.Hz });
        int pollIdx = Array.FindIndex(pollingOpts, o => o.Hz == existing?.PreferredMousePollingHz);
        pollingCombo.SelectedIndex = pollIdx >= 0 ? pollIdx : 0;

        var reduceLightChk = new CheckBox
        {
            Content = "切换该场景时将兼容键盘背光调暗至约 25% 节能",
            IsChecked = existing?.ReduceLighting == true,
            MinWidth = 0,
        };

        var magneticKeyboards = App.LastDevices
            .Where(d => d.Kind == DeviceKind.Keyboard && KeyboardLayoutCatalog.IsMagneticSwitchKeyboard(d))
            .ToList();
        bool hasMagnetic = magneticKeyboards.Count > 0;
        ComboBox? magCombo = null;
        if (hasMagnetic)
        {
            magCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var magOpts = new (string? Kind, string Label)[]
            {
                (null, "不自动覆盖磁轴方案"),
                ("fps_strafe", "FPS 急停（WASD 极限 RT + SOCD）"),
                ("apex_movement", "身法连跳（快速回弹）"),
                ("rhythm_tap", "音游高频连打"),
                ("office_safe", "日常办公防误触（高触发行程）"),
            };
            foreach (var opt in magOpts)
                magCombo.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt.Kind });
            int mIdx = Array.FindIndex(magOpts, o => string.Equals(o.Kind, existing?.PreferredMagneticPresetKind, StringComparison.OrdinalIgnoreCase));
            magCombo.SelectedIndex = mIdx >= 0 ? mIdx : 0;
        }

        var draftDeviceTargets = existing?.PerDeviceTargets != null
            ? new Dictionary<string, string>(existing.PerDeviceTargets, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var draftMagTargets = existing?.PerKeyboardMagneticTargets != null
            ? new Dictionary<string, string>(existing.PerKeyboardMagneticTargets, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var content = new StackPanel
        {
            Spacing = 9,
            MinWidth = 420,
            Children =
            {
                new TextBlock { Text = "场景名称", FontSize = 12, FontWeight = FontWeight.SemiBold },
                nameBox,
                new TextBlock { Text = "场景说明", FontSize = 12, FontWeight = FontWeight.SemiBold },
                descBox,
                new TextBlock { Text = "通用鼠标回报率", FontSize = 12, FontWeight = FontWeight.SemiBold },
                pollingCombo,
                reduceLightChk,
            },
        };
        if (magCombo != null)
        {
            content.Children.Add(new TextBlock { Text = "通用磁轴 RT 预设模板", FontSize = 12, FontWeight = FontWeight.SemiBold });
            content.Children.Add(magCombo);
        }

        var entries = CollectTunableEntries(draftDeviceTargets);
        if (entries.Count > 0 || hasMagnetic)
        {
            content.Children.Add(new Border { Height = 1, Background = BrushRes("CardStrokeColorDefaultBrush"), Margin = new Thickness(0, 2) });
            content.Children.Add(new TextBlock { Text = "按设备绑定独立预设 / 槽位", FontSize = 12, FontWeight = FontWeight.SemiBold });

            var devicesStack = new StackPanel { Spacing = 8 };
            foreach (var (deviceId, dev, displayName, _) in entries)
            {
                var options = BuildTargetOptionsForDevice(deviceId, dev, isExitRestore: false, isGameExclusive: false);
                var combo = new ComboBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    ItemsSource = options,
                };
                draftDeviceTargets.TryGetValue(deviceId, out string? currentTarget);
                int sel = options.FindIndex(o => string.Equals(o.Value, currentTarget ?? "", StringComparison.OrdinalIgnoreCase));
                combo.SelectedIndex = sel >= 0 ? sel : 0;
                string capturedId = deviceId;
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is not TargetOption opt) return;
                    if (string.IsNullOrEmpty(opt.Value)) draftDeviceTargets.Remove(capturedId);
                    else draftDeviceTargets[capturedId] = opt.Value;
                };
                devicesStack.Children.Add(new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,1.25*"),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = displayName,
                            FontSize = 12,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Margin = new Thickness(0, 0, 8, 0),
                        },
                        new ContentControl { [Grid.ColumnProperty] = 1, Content = combo },
                    },
                });
            }

            foreach (var kb in magneticKeyboards)
            {
                var magProfiles = App.Settings.Current.MagneticProfiles;
                var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                var items = new List<ComboBoxItem> { new() { Content = "跟随上方场景磁轴模板 / 不改", Tag = "" } };
                foreach (var prof in magProfiles)
                    items.Add(new ComboBoxItem { Content = $"磁轴方案：{prof.Name}", Tag = prof.Id });
                combo.ItemsSource = items;

                draftMagTargets.TryGetValue(kb.Id, out string? curProfId);
                int selIdx = items.FindIndex(c => string.Equals(c.Tag as string, curProfId ?? "", StringComparison.OrdinalIgnoreCase));
                combo.SelectedIndex = selIdx >= 0 ? selIdx : 0;
                string kbId = kb.Id;
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is not ComboBoxItem chosen) return;
                    string pidVal = chosen.Tag as string ?? "";
                    if (string.IsNullOrEmpty(pidVal)) draftMagTargets.Remove(kbId);
                    else draftMagTargets[kbId] = pidVal;
                };
                devicesStack.Children.Add(new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,1.25*"),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{kb.Name}（磁轴 RT）",
                            FontSize = 12,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Margin = new Thickness(0, 0, 8, 0),
                        },
                        new ContentControl { [Grid.ColumnProperty] = 1, Content = combo },
                    },
                });
            }
            content.Children.Add(devicesStack);
        }

        var scroller = new ScrollViewer
        {
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = content,
        };

        var dialog = new ContentDialog
        {
            Title = existing == null ? "新建场景模式" : $"配置场景 · {existing.Name}",
            Content = scroller,
            PrimaryButtonText = "保存场景",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };

        if (await dialog.ShowAsync(owner) != ContentDialogResult.Primary)
            return;

        string finalName = nameBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(finalName))
            finalName = "自定义场景";

        int? selHz = (pollingCombo.SelectedItem as ComboBoxItem)?.Tag as int?;
        string? selMag = (magCombo?.SelectedItem as ComboBoxItem)?.Tag as string;

        if (existing == null)
        {
            App.Settings.Current.Scenarios.Add(new ScenarioPreset
            {
                Id = $"custom_{Guid.NewGuid().ToString("N")[..6]}",
                Name = finalName,
                Description = descBox.Text?.Trim() ?? "",
                PreferredMousePollingHz = selHz,
                ReduceLighting = reduceLightChk.IsChecked == true,
                PreferredMagneticPresetKind = selMag,
                PerDeviceTargets = draftDeviceTargets,
                PerKeyboardMagneticTargets = draftMagTargets,
            });
        }
        else
        {
            existing.Name = finalName;
            existing.Description = descBox.Text?.Trim() ?? "";
            existing.PreferredMousePollingHz = selHz;
            existing.ReduceLighting = reduceLightChk.IsChecked == true;
            if (hasMagnetic)
                existing.PreferredMagneticPresetKind = selMag;
            existing.PerDeviceTargets = draftDeviceTargets;
            existing.PerKeyboardMagneticTargets = draftMagTargets;
        }

        App.Settings.Save();
        RebuildScenarioCards();
        App.RefreshWidget();
    }

    private static void AddSummaryPill(WrapPanel panel, string text, string hex)
    {
        Color col = Color.TryParse(hex, out var parsed) ? parsed : Color.FromRgb(0x38, 0xBD, 0xF8);
        panel.Children.Add(new Border
        {
            Margin = new Thickness(0, 0, 5, 3),
            Padding = new Thickness(6, 1.5),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(28, col.R, col.G, col.B)),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(col),
            },
        });
    }

    private static string FormatMagneticKindLabel(string kind) => kind.ToLowerInvariant() switch
    {
        "fps_strafe" => "FPS 急停",
        "apex_movement" => "身法连跳",
        "rhythm_tap" => "音游连打",
        "office_safe" => "日常防误触",
        _ => kind,
    };
}
