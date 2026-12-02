using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;

namespace GearDeck.Desktop.Services;

/// <summary>
/// 跨平台中英双语本地化服务：支持“跟随系统 / 简体中文 / English”免重启实时切换，
/// 内置静态词典、动态模板正则翻译及 Avalonia 可视化树无损还原机制。
/// </summary>
public static class Loc
{
    private static readonly Lazy<Dictionary<string, string>> EnDict = new(LoadEnglishDictionary);
    private static readonly Regex CjkRegex = new(@"[\u4e00-\u9fff]", RegexOptions.Compiled);

    private static readonly AttachedProperty<string?> OrigTextProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("OrigText", typeof(Loc));

    private static readonly AttachedProperty<string?> OrigContentProperty =
        AvaloniaProperty.RegisterAttached<ContentControl, string?>("OrigContent", typeof(Loc));

    private static readonly AttachedProperty<string?> OrigHeaderProperty =
        AvaloniaProperty.RegisterAttached<HeaderedContentControl, string?>("OrigHeader", typeof(Loc));

    private static readonly AttachedProperty<string?> OrigOnContentProperty =
        AvaloniaProperty.RegisterAttached<ToggleSwitch, string?>("OrigOnContent", typeof(Loc));

    private static readonly AttachedProperty<string?> OrigOffContentProperty =
        AvaloniaProperty.RegisterAttached<ToggleSwitch, string?>("OrigOffContent", typeof(Loc));

    private static readonly AttachedProperty<string?> OrigTextBoxWatermarkProperty =
        AvaloniaProperty.RegisterAttached<TextBox, string?>("OrigTextBoxWatermark", typeof(Loc));

    private static readonly AttachedProperty<string?> OrigAcbWatermarkProperty =
        AvaloniaProperty.RegisterAttached<AutoCompleteBox, string?>("OrigAcbWatermark", typeof(Loc));

    private static readonly AttachedProperty<string?> OrigToolTipProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("OrigToolTip", typeof(Loc));

    private static readonly AttachedProperty<string?> OrigWindowTitleProperty =
        AvaloniaProperty.RegisterAttached<Window, string?>("OrigWindowTitle", typeof(Loc));

    private static readonly Dictionary<string, string> BrandNameMap = new(StringComparer.Ordinal)
    {
        ["雷蛇"] = "Razer",
        ["罗技"] = "Logitech",
        ["狼蛛"] = "AULA",
        ["怒喵"] = "Angry Miao",
        ["迈从"] = "MCHOSE",
        ["飞智"] = "Flydigi",
        ["名龙星球"] = "MLOONG",
        ["万灵"] = "WLmouse",
        ["兰族"] = "Lamzu",
        ["红龙"] = "Redragon",
        ["索尼"] = "Sony",
        ["海盗船"] = "Corsair",
        ["雷柏"] = "Rapoo",
        ["达摩鲨"] = "Darmoshark",
        ["惊雷鲨"] = "Vancer",
        ["奥创"] = "Armoury Crate",
        ["雷云"] = "Razer Synapse",
        ["空间站"] = "Flydigi Space",
        ["网页驱动"] = "Web Driver",
        ["本地驱动"] = "Vendor App",
        ["菜单栏"] = "Menu Bar",
        ["任务栏贴片"] = "Taskbar Widget",
        ["鼠标"] = "Mice",
        ["键盘"] = "Keyboards",
        ["耳机"] = "Headsets",
        ["手柄"] = "Controllers",
        ["在线"] = "Online",
        ["离线"] = "Offline",
        ["休眠"] = "Sleep",
        ["未开启"] = "Disabled",
        ["已开启"] = "Enabled",
        ["未读到"] = "N/A",
        ["充电中 ⚡"] = "Charging ⚡",
    };

    private static readonly (Regex Pattern, Func<Match, string> Formatter)[] DynamicRules =
    [
        (new(@"^共检测到\s*(\d+)\s*台设备\s*·\s*最近更新\s*(.+)$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} devices detected · Updated {m.Groups[2].Value}"),
        (new(@"^(\d+)\s*个动作\s*·\s*共\s*(\d+)\s*ms$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} steps · {m.Groups[2].Value} ms total"),
        (new(@"^GearDeck v([^\s·]+)\s*·\s*(\d+)\s*台设备$", RegexOptions.Compiled),
            m => $"GearDeck v{m.Groups[1].Value} · {m.Groups[2].Value} devices"),
        (new(@"^(.+?)\s*·\s*接收器已连接\s*·\s*休眠$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} · Receiver Connected · Asleep"),
        (new(@"^(.+?)\s*\(休眠\)$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} (Sleep)"),
        (new(@"^(.+?)\s*·\s*(在线|离线)$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} · {(m.Groups[2].Value == "在线" ? "Online" : "Offline")}"),
        (new(@"^(.+?):\s*(休眠 · 上次电量|上次电量)\s*(\d+%)$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value}: {(m.Groups[2].Value.StartsWith("休眠") ? "Sleep · Last" : "Last")} {m.Groups[3].Value}"),
        (new(@"^(.+?):\s*(休眠 · 上次|上次)\s*(.+)$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value}: {(m.Groups[2].Value.StartsWith("休眠") ? "Sleep · Last" : "Last")} {m.Groups[3].Value}"),
        (new(@"^(.+?):\s*未读到$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value}: N/A"),
        (new(@"^备电?\s*(.+)$", RegexOptions.Compiled),
            m => $"Dock {m.Groups[1].Value}"),
        (new(@"^盒\s*(.+)$", RegexOptions.Compiled),
            m => $"Case {m.Groups[1].Value}"),
        (new(@"^鼠标\s*(.+)$", RegexOptions.Compiled),
            m => $"Mouse {m.Groups[1].Value}"),
        (new(@"^电量\s*(\d+%)$", RegexOptions.Compiled),
            m => $"Battery {m.Groups[1].Value}"),
        (new(@"^无线电量读取：(.+)$", RegexOptions.Compiled),
            m => $"Wireless Battery: {m.Groups[1].Value}"),
        (new(@"^已自动保存\s*\(([^)]+)\)$", RegexOptions.Compiled),
            m => $"Auto-saved ({m.Groups[1].Value})"),
        (new(@"^已保存\s*\(([^)]+)\)：轮询\s*(\d+)\s*秒\s*·\s*低电阈值\s*(\d+)%$", RegexOptions.Compiled),
            m => $"Saved ({m.Groups[1].Value}): Poll {m.Groups[2].Value}s · Low Bat {m.Groups[3].Value}%"),
        (new(@"^当前版本\s+v(.+)$", RegexOptions.Compiled),
            m => $"Current version v{m.Groups[1].Value}"),
        (new(@"^当前运行\s+v([^；]+)；仓库：(.+)$", RegexOptions.Compiled),
            m => $"Running v{m.Groups[1].Value} · Repo: {m.Groups[2].Value}"),
        (new(@"^当前\s+v(.+?)\s+已是最新版本（远端最新：v(.+?)\s*·\s*检测通道：(.+?)）(.*)$", RegexOptions.Compiled),
            m => $"Up to date on v{m.Groups[1].Value} (Latest: v{m.Groups[2].Value} · Channel: {Translate(m.Groups[3].Value)}){Translate(m.Groups[4].Value)}"),
        (new(@"^发现新版本\s+v([^！]+)！来源：(.+)$", RegexOptions.Compiled),
            m => $"Update v{m.Groups[1].Value} available! Source: {Translate(m.Groups[2].Value)}"),
        (new(@"^立即下载\s+v(.+?)\s+并重启更新$", RegexOptions.Compiled),
            m => $"Download v{m.Groups[1].Value} & Restart"),
        (new(@"^即将退出并升级到\s+v(.+)$", RegexOptions.Compiled),
            m => $"Closing to install v{m.Groups[1].Value}"),
        (new(@"^正在下载更新包\.\.\.\s*(.+)$", RegexOptions.Compiled),
            m => $"Downloading update... {m.Groups[1].Value}"),
        (new(@"^正在下载更新包：(.+)$", RegexOptions.Compiled),
            m => $"Downloading update: {m.Groups[1].Value}"),
        (new(@"^GearDeck\s+(.+?)\s+更新说明$", RegexOptions.Compiled),
            m => $"GearDeck {m.Groups[1].Value} Release Notes"),
        (new(@"^已自动更新至最新\s+v(.+?)。点击「立即检查更新」可随时再次向 GitHub 查询。$", RegexOptions.Compiled),
            m => $"Auto-updated to v{m.Groups[1].Value}. Click 'Check for Updates' anytime to query GitHub."),
        (new(@"^(\d+)\s*天\s*(\d+)\s*小时$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value}d {m.Groups[2].Value}h"),
        (new(@"^(\d+)\s*时\s*(\d+)\s*分$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value}h {m.Groups[2].Value}m"),
        (new(@"^(\d+%)\s*\(余\s*(.+)\)$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} ({m.Groups[2].Value} free)"),
        (new(@"^HWiNFO 桥接：已连接\s*·\s*(.+)$", RegexOptions.Compiled),
            m => $"HWiNFO Bridge: Connected · {m.Groups[1].Value}"),
        (new(@"^系统原生采集\s*·\s*(.+?)（开启 HWiNFO Shared Memory 可补充 CPU/GPU 温度）$", RegexOptions.Compiled),
            m => $"Native Telemetry · {m.Groups[1].Value} (Run HWiNFO Shared Memory to add CPU/GPU temps)"),
        (new(@"^HWiNFO 桥接已关闭，当前主显卡：(.+)$", RegexOptions.Compiled),
            m => $"HWiNFO bridge disabled; active GPU: {m.Groups[1].Value}"),
        (new(@"^已启用：(菜单栏|任务栏)显示「(.+?)\s*/\s*(.+?)」。?.*$", RegexOptions.Compiled),
            m => $"Enabled: {(m.Groups[1].Value == "菜单栏" ? "Menu Bar" : "Taskbar")} shows \"{m.Groups[2].Value} / {m.Groups[3].Value}\"."),
        (new(@"^已启用：(菜单栏|任务栏)显示「(.+?)\s*/\s*(.+?)」，(.+)$", RegexOptions.Compiled),
            m => $"Enabled: {(m.Groups[1].Value == "菜单栏" ? "Menu Bar" : "Taskbar")} shows \"{m.Groups[2].Value} / {m.Groups[3].Value}\"."),
        (new(@"^仅在本页与桌面悬浮条采集查看；(.+?)未显示系统监控分组。$", RegexOptions.Compiled),
            m => $"Live on this page & floating bar only; hidden on {Translate(m.Groups[1].Value)}."),
        (new(@"^监控采集已关闭（零采样开销）；(.+?)只显示外设电量。$", RegexOptions.Compiled),
            m => $"Telemetry collection off (zero overhead); {Translate(m.Groups[1].Value)} shows device batteries only."),
        (new(@"^(已开启|已关闭)开机自启\s*·\s*(.+)$", RegexOptions.Compiled),
            m => $"{(m.Groups[1].Value == "已开启" ? "Enabled" : "Disabled")} Launch on Startup · {Translate(m.Groups[2].Value)}"),
        (new(@"^已切换更新通道：(.+)$", RegexOptions.Compiled),
            m => $"Update channel switched to: {Translate(m.Groups[1].Value)}"),
        (new(@"^已应用位置预设：(靠左|靠右)（偏移\s*(-?\d+)）$", RegexOptions.Compiled),
            m => $"Applied position preset: {(m.Groups[1].Value == "靠左" ? "Left" : "Right")} (Offset {m.Groups[2].Value})"),
        (new(@"^已创建自定义组「(.+)」。$", RegexOptions.Compiled),
            m => $"Created custom group \"{m.Groups[1].Value}\"."),
        (new(@"^已为「(.+)」更新图标。$", RegexOptions.Compiled),
            m => $"Updated icon for \"{Translate(m.Groups[1].Value)}\"."),
        (new(@"^共收录\s*(\d+)\s*款游戏（扫描\s*(\d+)\s*款\s*·\s*已开启\s*(\d+)\s*款\s*·\s*已配方案\s*(\d+)\s*款）；开启后将优先于「全屏策略」生效$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} games ({m.Groups[2].Value} scanned · {m.Groups[3].Value} enabled · {m.Groups[4].Value} configured); overrides Fullscreen Policy when active"),
        (new(@"^扫描完成，共在本机游戏库汇总\s*(\d+)\s*款已安装游戏。$", RegexOptions.Compiled),
            m => $"Scan complete: {m.Groups[1].Value} installed games found."),
        (new(@"^共\s*(\d+)\s*项（已优先推荐\s*(\d+)\s*项）$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} total ({m.Groups[2].Value} recommended)"),
        (new(@"^匹配\s*(\d+)\s*/\s*(\d+)\s*项$", RegexOptions.Compiled),
            m => $"Matched {m.Groups[1].Value} / {m.Groups[2].Value}"),
        (new(@"^(\d+)\s*分钟后休眠$", RegexOptions.Compiled),
            m => $"Sleep after {m.Groups[1].Value} min"),
        (new(@"^(\d+)\s*分钟（(\d+)\s*秒）$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} min ({m.Groups[2].Value}s)"),
        (new(@"^(\d+)\s*分钟$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} min"),
        (new(@"^(\d+)\s*秒$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value}s"),
        (new(@"^档位\s*(\d+)\s*·\s*(.+)$", RegexOptions.Compiled),
            m => $"Stage {m.Groups[1].Value} · {m.Groups[2].Value}"),
        (new(@"^板载配置\s*(\d+)$", RegexOptions.Compiled),
            m => $"Onboard Profile {m.Groups[1].Value}"),
        (new(@"^槽位\s*(\d+)$", RegexOptions.Compiled),
            m => $"Slot {m.Groups[1].Value}"),
        (new(@"^模式#(\d+)$", RegexOptions.Compiled),
            m => $"Profile #{m.Groups[1].Value}"),
        (new(@"^写入改键\s*\((\d+)\)$", RegexOptions.Compiled),
            m => $"Write Keymap ({m.Groups[1].Value})"),
        (new(@"^当前层\s*(\d+)\s*处\s*·\s*全层共待写入\s*(\d+)\s*处$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} pending on layer · {m.Groups[2].Value} total"),
        (new(@"^待写入\s*(\d+)\s*处$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} pending write(s)"),
        (new(@"^亮度：(\d+)\s*/\s*(\d+)$", RegexOptions.Compiled),
            m => $"Brightness: {m.Groups[1].Value} / {m.Groups[2].Value}"),
        (new(@"^背光亮度：(\d+)(?:\s*/\s*(\d+))?$", RegexOptions.Compiled),
            m => m.Groups[2].Success ? $"Backlight: {m.Groups[1].Value} / {m.Groups[2].Value}" : $"Backlight: {m.Groups[1].Value}"),
        (new(@"^触发行程 AP：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Actuation (AP): {m.Groups[1].Value} mm"),
        (new(@"^按下灵敏度：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Press RT: {m.Groups[1].Value} mm"),
        (new(@"^抬起复位灵敏度：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Release RT: {m.Groups[1].Value} mm"),
        (new(@"^单键触发行程：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Key AP: {m.Groups[1].Value} mm"),
        (new(@"^单键按下 RT：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Key Press RT: {m.Groups[1].Value} mm"),
        (new(@"^单键抬起 RT：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Key Release RT: {m.Groups[1].Value} mm"),
        (new(@"^全局默认触发：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Global AP: {m.Groups[1].Value} mm"),
        (new(@"^全局默认按下 RT：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Global Press RT: {m.Groups[1].Value} mm"),
        (new(@"^全局默认抬起 RT：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Global Release RT: {m.Groups[1].Value} mm"),
        (new(@"^顶部防抖死区：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Top Deadzone: {m.Groups[1].Value} mm"),
        (new(@"^触底防断触死区：([\d.]+)\s*mm$", RegexOptions.Compiled),
            m => $"Bottom Deadzone: {m.Groups[1].Value} mm"),
        (new(@"^组成员：(\d+)\s*键(.*)$", RegexOptions.Compiled),
            m => $"Members: {m.Groups[1].Value} keys{m.Groups[2].Value}"),
        (new(@"^(\d+)\s*键$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} keys"),
        (new(@"^场景：(.+)$", RegexOptions.Compiled),
            m => $"Scenario: {Translate(m.Groups[1].Value)}"),
        (new(@"^已记忆离线设备\s*\((\d+)\)$", RegexOptions.Compiled),
            m => $"Remembered Offline Devices ({m.Groups[1].Value})"),
        (new(@"^约\s*([\d.]+)h$", RegexOptions.Compiled),
            m => $"~{m.Groups[1].Value}h"),
        (new(@"^速度：(\d+)\s*/\s*(\d+)$", RegexOptions.Compiled),
            m => $"Speed: {m.Groups[1].Value} / {m.Groups[2].Value}"),
        (new(@"^循环\s*(\d+)\s*次$", RegexOptions.Compiled),
            m => $"Repeat {m.Groups[1].Value}x"),
        (new(@"^(.+?)\s+副本$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} Copy"),
        (new(@"^自定义宏\s*(\d+)$", RegexOptions.Compiled),
            m => $"Custom Macro {m.Groups[1].Value}"),
        (new(@"^硬件范围\s*(\d+)\s*-\s*(\d+)（步进\s*(\d+)）$", RegexOptions.Compiled),
            m => $"Hardware Range {m.Groups[1].Value} - {m.Groups[2].Value} (Step {m.Groups[3].Value})"),
        (new(@"^当前生效：X\s*(\d+)\s*/\s*Y\s*(\d+)\s*DPI$", RegexOptions.Compiled),
            m => $"Active: X {m.Groups[1].Value} / Y {m.Groups[2].Value} DPI"),
        (new(@"^当前生效：(\d+)\s*DPI$", RegexOptions.Compiled),
            m => $"Active: {m.Groups[1].Value} DPI"),
        (new(@"^已读取\s*(.+?)\s*的当前\s*DPI：(\d+)。?$", RegexOptions.Compiled),
            m => $"Read {m.Groups[1].Value} active DPI: {m.Groups[2].Value}."),
        (new(@"^基准：(.+?)\s+→\s+目标：(.+)$", RegexOptions.Compiled),
            m => $"Source: {m.Groups[1].Value}  →  Target: {m.Groups[2].Value}"),
        (new(@"^→\s*实际\s*HFOV\s*(.+)$", RegexOptions.Compiled),
            m => $"→ Actual HFOV {m.Groups[1].Value}"),
        (new(@"^物理转身：(.+)$", RegexOptions.Compiled),
            m => $"Turn Distance: {m.Groups[1].Value}"),
        (new(@"^回报率跑满手速：(.+)$", RegexOptions.Compiled),
            m => $"Saturation Speed: {m.Groups[1].Value}"),
        (new(@"^像素步进：(.+)$", RegexOptions.Compiled),
            m => $"Pixel Step: {m.Groups[1].Value}"),
        (new(@"^\n?公式备注：(.+)$", RegexOptions.Compiled),
            m => $"\nFormula Note: {m.Groups[1].Value}"),
        (new(@"^开镜与注意：(.+)$", RegexOptions.Compiled),
            m => $"ADS & Tips: {m.Groups[1].Value}"),
        (new(@"^配置提示：(.+)$", RegexOptions.Compiled),
            m => $"Config Tip: {m.Groups[1].Value}"),
        (new(@"^设置路径：(.+)$", RegexOptions.Compiled),
            m => $"Config Path: {m.Groups[1].Value}"),
        (new(@"^已复制灵敏度\s*(.+)。$", RegexOptions.Compiled),
            m => $"Copied sensitivity {m.Groups[1].Value}."),
        (new(@"^\[厂家板载\]\s*(.+)$", RegexOptions.Compiled),
            m => $"[Onboard] {m.Groups[1].Value}"),
        (new(@"^\[本设备预设\]\s*(.+)$", RegexOptions.Compiled),
            m => $"[Device Preset] {m.Groups[1].Value}"),
        (new(@"^\[通用预设\]\s*(.+)$", RegexOptions.Compiled),
            m => $"[Shared Preset] {m.Groups[1].Value}"),
        (new(@"^○ 已关闭 · 已存 (\d+) 台$", RegexOptions.Compiled),
            m => $"○ Off · {m.Groups[1].Value} saved"),
        (new(@"^● 已开启 · (\d+) 台设备$", RegexOptions.Compiled),
            m => $"● On · {m.Groups[1].Value} devices"),
        (new(@"^已配置\s*(\d+)\s*台设备\s*·\s*(.+)$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} configured · {Translate(m.Groups[2].Value)}"),
        (new(@"^尚未指派专属预设\s*·\s*(.+)$", RegexOptions.Compiled),
            m => $"No assigned presets · {Translate(m.Groups[1].Value)}"),
        (new(@"^宏「(.+?)」已保存并同步触发配置。$", RegexOptions.Compiled),
            m => $"Macro \"{m.Groups[1].Value}\" saved & bindings synced."),
        (new(@"^已删除宏「(.+?)」及其绑定。$", RegexOptions.Compiled),
            m => $"Deleted macro \"{m.Groups[1].Value}\" and its bindings."),
        (new(@"^已导入\s*(\d+)\s*个宏。$", RegexOptions.Compiled),
            m => $"Imported {m.Groups[1].Value} macro(s)."),
        (new(@"^已导出宏「(.+?)」。$", RegexOptions.Compiled),
            m => $"Exported macro \"{m.Groups[1].Value}\"."),
        (new(@"^导出宏\s*·\s*(.+)$", RegexOptions.Compiled),
            m => $"Export Macro · {m.Groups[1].Value}"),
        (new(@"^编辑宏\s*·\s*(.+)$", RegexOptions.Compiled),
            m => $"Edit Macro · {m.Groups[1].Value}"),
        (new(@"^侧键绑定：(.+)$", RegexOptions.Compiled),
            m => $"Side-Button Bind: {m.Groups[1].Value}"),
        (new(@"^已绑：(.+?)\s*→\s*宏「(.+?)」$", RegexOptions.Compiled),
            m => $"Bound: {Translate(m.Groups[1].Value)} → \"{m.Groups[2].Value}\""),
        (new(@"^(.+?)（启动后自动暂停\s*(?:GearDeck\s*)?后台轮询.*?）$", RegexOptions.Compiled),
            m => $"{Translate(m.Groups[1].Value)} (auto-pauses background polling for 180s)"),
        (new(@"^共\s*(\d+)\s*台\s*·\s*(.+)$", RegexOptions.Compiled),
            m => $"{m.Groups[1].Value} devices · {Translate(m.Groups[2].Value)}"),
        (new(@"^识别 ID:\s*([^\s·]+)\s*·\s*自动规则\s*\[([^\]]+)\].*$", RegexOptions.Compiled),
            m => $"ID: {m.Groups[1].Value} · Auto-rule [{m.Groups[2].Value}]. Supports cloud search, local upload & direct URL."),
        (new(@"^选择「(.+?)」的展示图片$", RegexOptions.Compiled),
            m => $"Choose Artwork for \"{m.Groups[1].Value}\""),
        (new(@"^(.+?)失败[：:](.+)$", RegexOptions.Compiled),
            m => $"{Translate(m.Groups[1].Value)} failed: {m.Groups[2].Value}"),
    ];

    private static bool _hooksInstalled;
    [ThreadStatic] private static bool _inApply;

    public static string SettingValue { get; private set; } = "auto";
    public static string CurrentLanguage { get; private set; } = "zh-CN";
    public static bool IsEnglish => string.Equals(CurrentLanguage, "en-US", StringComparison.Ordinal);

    public static event Action? LanguageChanged;

    public static void Initialize(string? settingValue)
    {
        _ = EnDict.Value;
        SettingValue = NormalizeSetting(settingValue);
        CurrentLanguage = ResolveEffectiveLanguage(SettingValue);
    }

    public static void SetLanguage(string? settingValue)
    {
        _ = EnDict.Value;
        string normalized = NormalizeSetting(settingValue);
        string resolved = ResolveEffectiveLanguage(normalized);
        bool changed = !string.Equals(SettingValue, normalized, StringComparison.Ordinal)
                       || !string.Equals(CurrentLanguage, resolved, StringComparison.Ordinal);
        SettingValue = normalized;
        CurrentLanguage = resolved;
        if (changed)
            LanguageChanged?.Invoke();
    }

    public static string NormalizeSetting(string? settingValue)
    {
        if (string.IsNullOrWhiteSpace(settingValue))
            return "auto";
        string v = settingValue.Trim();
        if (v.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            return "en-US";
        if (v.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return "zh-CN";
        return "auto";
    }

    public static string ResolveEffectiveLanguage(string? settingValue)
    {
        string norm = NormalizeSetting(settingValue);
        if (norm is "en-US" or "zh-CN")
            return norm;

        try
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
                ? "zh-CN"
                : "en-US";
        }
        catch
        {
            return "zh-CN";
        }
    }

    public static bool ContainsCjk(string? text)
        => !string.IsNullOrEmpty(text) && CjkRegex.IsMatch(text);

    public static string T(string? text) => Translate(text);

    public static string Translate(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        if (!IsEnglish || !ContainsCjk(text))
            return text;

        var dict = EnDict.Value;
        if (dict.TryGetValue(text, out string? exact))
            return exact;

        string trimmed = text.Trim();
        if (trimmed.Length != text.Length && dict.TryGetValue(trimmed, out string? trimHit))
        {
            int lead = text.IndexOf(trimmed, StringComparison.Ordinal);
            string prefix = lead > 0 ? text[..lead] : "";
            string suffix = lead >= 0 && lead + trimmed.Length < text.Length ? text[(lead + trimmed.Length)..] : "";
            return $"{prefix}{trimHit}{suffix}";
        }

        if (text.Contains('\n'))
        {
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                bool hasCr = lines[i].EndsWith('\r');
                string core = hasCr ? lines[i][..^1] : lines[i];
                string tr = TranslateSingleLine(core, dict);
                lines[i] = hasCr ? tr + "\r" : tr;
            }
            return string.Join('\n', lines);
        }

        return TranslateSingleLine(text, dict);
    }

    private static string TranslateSingleLine(string line, Dictionary<string, string> dict)
    {
        if (string.IsNullOrEmpty(line) || !ContainsCjk(line))
            return line;

        if (dict.TryGetValue(line, out string? exact))
            return exact;

        string trimmed = line.Trim();
        if (trimmed.Length != line.Length && dict.TryGetValue(trimmed, out string? trimHit))
            return trimHit;

        foreach (var (rx, formatter) in DynamicRules)
        {
            var m = rx.Match(trimmed);
            if (m.Success)
                return formatter(m);
        }

        if (trimmed.Contains(" · ", StringComparison.Ordinal))
        {
            var parts = trimmed.Split(" · ");
            return string.Join(" · ", parts.Select(p => TranslateSegment(p, dict)));
        }

        if (trimmed.Contains(" / ", StringComparison.Ordinal))
        {
            var parts = trimmed.Split(" / ");
            return string.Join(" / ", parts.Select(p => TranslateSegment(p, dict)));
        }

        if (trimmed.Contains('：'))
        {
            int idx = trimmed.IndexOf('：');
            string left = TranslateSegment(trimmed[..idx], dict);
            string right = TranslateSegment(trimmed[(idx + 1)..], dict);
            return $"{left}: {right}";
        }

        string replaced = ReplaceKnownTokens(trimmed, dict);
        return replaced;
    }

    private static string TranslateSegment(string seg, Dictionary<string, string> dict)
    {
        string t = seg.Trim();
        if (string.IsNullOrEmpty(t) || !ContainsCjk(t))
            return seg;
        if (dict.TryGetValue(t, out string? hit))
            return hit;
        foreach (var (rx, formatter) in DynamicRules)
        {
            var m = rx.Match(t);
            if (m.Success)
                return formatter(m);
        }
        return ReplaceKnownTokens(t, dict);
    }

    private static string ReplaceKnownTokens(string text, Dictionary<string, string> dict)
    {
        if (dict.TryGetValue(text, out string? direct))
            return direct;
        string result = text;
        foreach (var (k, v) in BrandNameMap)
        {
            if (result.Contains(k, StringComparison.Ordinal))
                result = result.Replace(k, v, StringComparison.Ordinal);
        }
        return result;
    }

    public static void InstallAvaloniaHooks()
    {
        if (_hooksInstalled) return;
        _hooksInstalled = true;

        Control.LoadedEvent.AddClassHandler<Control>((c, _) =>
        {
            if (_inApply) return;
            if (IsSkippedControl(c)) return;
            ApplyToSingleControl(c);
            if (c is ContentDialog dlg)
                ApplyToDialog(dlg);
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);

        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((tb, e) =>
        {
            if (_inApply || IsSkippedControl(tb)) return;
            OnStringPropChanged(tb, OrigTextProperty, e.NewValue as string, s => tb.Text = s);
        });

        ContentControl.ContentProperty.Changed.AddClassHandler<ContentControl>((cc, e) =>
        {
            if (_inApply || IsSkippedControl(cc)) return;
            if (e.NewValue is string s)
                OnStringPropChanged(cc, OrigContentProperty, s, str => cc.Content = str);
        });

        HeaderedContentControl.HeaderProperty.Changed.AddClassHandler<HeaderedContentControl>((hc, e) =>
        {
            if (_inApply || IsSkippedControl(hc)) return;
            if (e.NewValue is string s)
                OnStringPropChanged(hc, OrigHeaderProperty, s, str => hc.Header = str);
        });

        ToggleSwitch.OnContentProperty.Changed.AddClassHandler<ToggleSwitch>((ts, e) =>
        {
            if (_inApply) return;
            if (e.NewValue is string s)
                OnStringPropChanged(ts, OrigOnContentProperty, s, str => ts.OnContent = str);
        });

        ToggleSwitch.OffContentProperty.Changed.AddClassHandler<ToggleSwitch>((ts, e) =>
        {
            if (_inApply) return;
            if (e.NewValue is string s)
                OnStringPropChanged(ts, OrigOffContentProperty, s, str => ts.OffContent = str);
        });

        TextBox.WatermarkProperty.Changed.AddClassHandler<TextBox>((tb, e) =>
        {
            if (_inApply) return;
            OnStringPropChanged(tb, OrigTextBoxWatermarkProperty, e.NewValue as string, s => tb.Watermark = s);
        });

        AutoCompleteBox.WatermarkProperty.Changed.AddClassHandler<AutoCompleteBox>((acb, e) =>
        {
            if (_inApply) return;
            OnStringPropChanged(acb, OrigAcbWatermarkProperty, e.NewValue as string, s => acb.Watermark = s);
        });

        ToolTip.TipProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            if (_inApply) return;
            if (e.NewValue is string s)
                OnStringPropChanged(c, OrigToolTipProperty, s, str => ToolTip.SetTip(c, str));
        });

        Window.TitleProperty.Changed.AddClassHandler<Window>((w, e) =>
        {
            if (_inApply) return;
            OnStringPropChanged(w, OrigWindowTitleProperty, e.NewValue as string, s => w.Title = s);
        });
    }

    public static void ApplyToTree(AvaloniaObject? root)
    {
        if (root == null) return;
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        ApplyRecursive(root, visited);
    }

    public static void ApplyToDialog(ContentDialog dlg)
    {
        if (dlg == null) return;
        _inApply = true;
        try
        {
            if (dlg.Title is string title)
                dlg.Title = IsEnglish ? Translate(title) : title;
            if (dlg.PrimaryButtonText is string p)
                dlg.PrimaryButtonText = IsEnglish ? Translate(p) : p;
            if (dlg.SecondaryButtonText is string s)
                dlg.SecondaryButtonText = IsEnglish ? Translate(s) : s;
            if (dlg.CloseButtonText is string c)
                dlg.CloseButtonText = IsEnglish ? Translate(c) : c;
        }
        finally
        {
            _inApply = false;
        }

        if (dlg.Content is AvaloniaObject ao)
            ApplyToTree(ao);
    }

    private static void ApplyRecursive(object node, HashSet<object> visited)
    {
        if (!visited.Add(node)) return;

        if (node is Control ctrl && !IsSkippedControl(ctrl))
        {
            ApplyToSingleControl(ctrl);
            if (ctrl is ContentDialog dlg)
                ApplyToDialog(dlg);
        }

        if (node is Visual v)
        {
            foreach (var child in v.GetVisualChildren())
                ApplyRecursive(child, visited);
        }

        if (node is ILogical logical)
        {
            foreach (var child in logical.LogicalChildren)
                ApplyRecursive(child, visited);
        }

        if (node is ContentControl { Content: { } contentObj } && contentObj is not string)
            ApplyRecursive(contentObj, visited);

        if (node is ItemsControl { Items: IEnumerable items })
        {
            foreach (var item in items)
            {
                if (item != null && item is not string)
                    ApplyRecursive(item, visited);
            }
        }

        if (node is NavigationView nav)
        {
            foreach (var item in nav.MenuItems)
                if (item != null) ApplyRecursive(item, visited);
            foreach (var item in nav.FooterMenuItems)
                if (item != null) ApplyRecursive(item, visited);
        }
    }

    private static void ApplyToSingleControl(Control c)
    {
        if (c is TextBlock tb)
            RefreshProp(tb, OrigTextProperty, tb.Text, s => tb.Text = s);

        if (c is ContentControl cc && cc.Content is string ccText)
            RefreshProp(cc, OrigContentProperty, ccText, s => cc.Content = s);

        if (c is HeaderedContentControl hc && hc.Header is string hcText)
            RefreshProp(hc, OrigHeaderProperty, hcText, s => hc.Header = s);

        if (c is ToggleSwitch ts)
        {
            if (ts.OnContent is string onStr)
                RefreshProp(ts, OrigOnContentProperty, onStr, s => ts.OnContent = s);
            if (ts.OffContent is string offStr)
                RefreshProp(ts, OrigOffContentProperty, offStr, s => ts.OffContent = s);
        }

        if (c is TextBox tbox && tbox.Watermark is string wm1)
            RefreshProp(tbox, OrigTextBoxWatermarkProperty, wm1, s => tbox.Watermark = s);

        if (c is AutoCompleteBox acb && acb.Watermark is string wm2)
            RefreshProp(acb, OrigAcbWatermarkProperty, wm2, s => acb.Watermark = s);

        if (ToolTip.GetTip(c) is string tip)
            RefreshProp(c, OrigToolTipProperty, tip, s => ToolTip.SetTip(c, s));

        if (c is Window win && win.Title is string wTitle)
            RefreshProp(win, OrigWindowTitleProperty, wTitle, s => win.Title = s);
    }

    private static void OnStringPropChanged<TControl>(
        TControl ctrl,
        AttachedProperty<string?> origProp,
        string? newVal,
        Action<string> setter)
        where TControl : AvaloniaObject
    {
        if (string.IsNullOrEmpty(newVal))
        {
            ctrl.SetValue(origProp, newVal);
            return;
        }

        ctrl.SetValue(origProp, newVal);
        if (!IsEnglish) return;

        string translated = Translate(newVal);
        if (!string.Equals(translated, newVal, StringComparison.Ordinal))
        {
            _inApply = true;
            try { setter(translated); }
            finally { _inApply = false; }
        }
    }

    private static void RefreshProp<TControl>(
        TControl ctrl,
        AttachedProperty<string?> origProp,
        string? current,
        Action<string> setter)
        where TControl : AvaloniaObject
    {
        string? orig = ctrl.GetValue(origProp);
        if (string.IsNullOrEmpty(orig))
        {
            if (string.IsNullOrEmpty(current))
                return;
            orig = current;
            ctrl.SetValue(origProp, orig);
        }

        string desired = IsEnglish ? Translate(orig) : orig;
        if (!string.Equals(current, desired, StringComparison.Ordinal))
        {
            _inApply = true;
            try { setter(desired); }
            finally { _inApply = false; }
        }
    }

    private static bool IsSkippedControl(Control c)
        => c is SelectableTextBlock stb && string.Equals(stb.Name, "LogText", StringComparison.Ordinal);

    private static Dictionary<string, string> LoadEnglishDictionary()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            string? resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("en-US.json", StringComparison.OrdinalIgnoreCase));
            if (resName == null)
                return new(StringComparer.Ordinal);

            using var stream = asm.GetManifestResourceStream(resName);
            if (stream == null)
                return new(StringComparer.Ordinal);

            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                   ?? new(StringComparer.Ordinal);
        }
        catch
        {
            return new(StringComparer.Ordinal);
        }
    }
}
