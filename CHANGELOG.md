# Changelog

All notable changes to GearDeck are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [v2.8.0] - 2026-12-07

- **雷柏 Rapoo A-Hub 2.0 & VT2 RT MASTER V2 原生适配**：新增 `RapooAhubProtocol`（`Report 0x06`/`0x08`/`0x07` 跨平台协议，自动兼容旧款 VT9 Pro），完整支持 **VT2 RT MASTER V2**（有线 `24AE:4B21` / Nano `1B21` / **VPR8 RT MASTER 8K 无线接收器 `145A`**）、`VT2 RT V2` 及 V2 MAX 系列；无线接收器通过 `0xA5 0xA3` 自动识别已配对鼠标真实型号并双模归一，通过 `0xA5 0xAA` 毫秒级读取真实电量。
- **LM20RT 磁感微动与全参数调校**：支持左右主键独立/联动 `1–10` 档触发行程、Rapid Trigger 开关与 `1–10` 档灵敏度、`0–10` 档按压/释放振动触感及 3 种触感类型；支持 8 组板载配置、7 档 X/Y 独立 DPI（最高 `60000` 步进 `10`）、`125–8000 Hz` 回报率、6 档传感器性能模式、11 档 LOD（`0.7–1.7 mm`）、玻璃追踪、按键扫描率（`1000–8000 Hz`）、RF 模式/信号增强、低电提示灯与板载按键重映射，并接入 `hub.rapoo.cn` 网页驱动与官方产品图。
- **设备卡片品牌展示与 RT 提示优化**：将 OpenMouse 多品牌设备卡片副标题由固定 `OpenMouse` 改为实际品牌名（如 `Rapoo · 在线`），并将「按键 & RT」卡片的 RT 与触感范围提示改为随设备上限动态显示。

## [v2.7.0] - 2026-12-05

- **渴创 Keychron G6 HE 8K & TurboLink 8K 底座原生适配**：新增 `KeychronMouseProvider`（`0xFFC1` 私有 64B 协议），支持 `3434:D09D`（USB）与 `3434:D05A`（TurboLink 8K 底座）双模自动归一、真实电量读取、MagOptic 光磁微动切换（全局/左键/右键光学或磁轴）、12 档触发行程与 11 档对称 RT、5 档独立 X/Y DPI（最高 50000）、分离式 `125–8000 Hz` 回报率、11 档 LOD（`0.7–1.7 mm`）、20000 FPS 竞技模式、防抖/休眠/板载配置槽位，以及有线/无线均可跨接口控制的底座灯效与充电指示灯开关，并接入 `launcher.keychron.com` 官网驱动与产品图库。
- **罗技 GPW3（PRO X SUPERLIGHT 2 / DEX）与 GPW2 支持完善**：补全 `046D:C09B/C0A0 ↔ C54D`（GPW3 / 鹰眼 DEX）与 `046D:C094 ↔ C547`（GPW2）双模归一注册及设备目录/外观图规则，增强接收器休眠识别并优化 `0x8061` 按有线/无线连接类型读取高回报率位图（`125–8000 Hz`）。
- **社区交流入口**：在设置页「在线更新」卡片与中英文 README 新增 QQ 交流群 `1138847780` 及一键复制群号按钮。

## [v2.6.1] - 2026-12-04

- **Windows 任务栏贴片全屏检测加固**：兼容带 `WS_CAPTION` / `WS_THICKFRAME` / 最大化标志及 1～2px 边界误差的无边框全屏游戏，接入 `SHQueryUserNotificationState` 覆盖独占 D3D 与拉伸分辨率全屏，支持多屏焦点切至副屏与游戏内叠加层时的 Z-Order 穿透检测，并为桌面悬浮模式同步补齐全屏隐藏与 `WM_DISPLAYCHANGE` 响应。
- **键盘工作台、通用分享与场景交互重构**：将 LEOBOG Hi98C Pro 与各类键盘统一收敛至单层 `KeyboardStudioView`（融合硬件、休眠、低电提醒与官方驱动入口），将低电自动节能下沉至单设备面板，扩展全外设 `GD1:` 通用配置分享，在游戏页整合紧凑场景卡片与启用开关，并通用化 98% 配列与置顶键位速查浮层。

## [v2.6.0] - 2026-12-02

- **通用键盘工作台与磁轴单键/成组 RT**：将 LEOBOG 键盘驱动抽象升级为通用 `KeyboardStudioView` + 可复用键阵画布 `KeyboardMatrixCanvas`（支持 60% / 65% / 75% / 80% / 98% / 100% 物理配列、左键拖拽框选与快捷选区），新增三层磁轴触发调校体系（全局基线 < 成组 RT < 单键覆写）、SOCD / SpeedTap 急停配对、4 套玩家预设、ROG 磁轴安全协议适配、游戏自动切换磁轴方案联动，以及无损保留 LEOBOG Hi98C Pro 完整控制台。
- **外设性能测试工具箱与快捷体验升级**：新增「外设测试箱」页面（鼠标真实回报率与抖动曲线、微动双击排障、全键无冲 NKRO 与 FPS 急停重叠分析），新增托盘/菜单栏「一键场景模式切换（FPS 电竞 / 日常办公 / 省电夜航）」、置顶键位/RT 速查浮层、低电量自动节能降频、`GD1:` 配置分享码、设备置顶/自定义标签/离线记忆卡/实测续航估算，以及诊断页一键导出脱敏硬件适配报告。
- **大型模块结构重构**：将 `GearDeck.Widget/Program.cs`（2,385 行）、`Shared/SystemMetricsEngine.cs`（1,605 行）与 `DeviceImageService.cs`（1,186 行）按职责无损拆分为聚焦模块与局部类文件，保持零警告全量编译与 260 项单测验证通过。

## [v2.5.0] - 2026-12-02

- **应用内多语言支持（简体中文 / English 实时切换）**：在「设置 → 窗口与托盘」新增「界面语言 / Language」选项（支持跟随系统、简体中文、English），无需重启即可即时刷新全部页面、提示弹窗、全局搜索、托盘菜单、macOS 状态栏与 Windows 任务栏挂件提示。
- **双语项目文档与主界面展示图**：新增英文版 `README_EN.md` 与中英文互跳链接，嵌入桌面主界面展示图（`docs/images/geardeck-overview.png`），并同步更新多品牌硬件矩阵、系统监控与跨平台说明。

## [v2.4.0] - 2026-12-02

- **核心架构优化与代码可维护性重构**：新增统一双模注册表 `DeviceRegistry`（集中管理双模 PID 聚合，替代散落硬编码），将 `DeviceDetailView` 拆分为 5 个职责清晰的局部类文件，并在 `MainWindow` 关闭时自动释放静态位图缓存以降低长驻内存占用。
- **Teevolution RapidSync 8K 与多品牌硬件支持完善**：新增 RapidSync 8K 接收器屏幕时间同步（支持自动校正与手动一键校准）、Vancer 惊雷鲨 Gretxa 纯 2.4G 在线识别 / 参数写入 / 电量读取及官方白色外观图更新，并补全 Terra Pro 与 DualSense 接收器外观图标。

## [v2.3.1] - 2026-12-01

- **Darmoshark Air28（dms_v2）完整支持**：完善设备识别、HID 协议参数读写与外观资源适配。
- **Windows 任务栏挂件稳定性修复**：优化任务栏挂件 Z-order 层级与全屏应用遮挡检测逻辑。

## [v2.3.0] - 2026-11-28

- **macOS 状态栏与原生系统指标**：新增 macOS 菜单栏 Retina 状态栏监控与原生 CPU/内存/网速等指标采集。
- **Windows HWiNFO 桥接与多 GPU 兼容**：新增 HWiNFO 共享内存桥接、DXGI LUID 多显卡（集显 + 独显 / Intel / AMD）识别与 AMD CPU 兼容。
- **系统监控精细化开关**：支持按单个监控项勾选开关，以及总开关禁用联动与样式统一。

## [v2.2.0] - 2026-11-28

- **开源硬件宏系统与新 HID 协议**：新增跨设备硬件宏录制/编辑/写入与多项新设备协议支持。
- **UI 体验与内存优化**：打磨交互细节并优化长时间运行内存占用。

## [v2.1.1] - 2026-11-28

- **Windows 任务栏挂件体积瘦身**：采用纯 Win32 + SkiaSharp（PerMonitorV2）架构，将 `GearDeck.Widget` 从约 160 MB 精简至不足 1 MB 并实现 co-located 打包发布。

## [v2.1.0] - 2026-11-28

- **Sony INZONE Buds 适配与零盘耗日志**：新增 Sony INZONE Buds 电量/控制支持与游戏 `.exe` 图标提取；非调试模式下禁用周期性写盘日志。

## [v2.0.1] - 2026-11-27

- **macOS 驻留优化**：修复 `Cmd+Q` / 关闭行为，保持 GearDeck 在 macOS 菜单栏平稳驻留。

## [v2.0.0] - 2026-11-27

- **Avalonia 11 跨平台重构（Windows + macOS 正式版）**：全新 FluentAvaloniaUI 桌面主程序，覆盖多品牌键鼠 HID 调校、LEOBOG Hi98C Pro 完整可视化驱动、灵敏度换算、游戏自动切配置与系统监控。
