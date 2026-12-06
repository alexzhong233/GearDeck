<div align="center">

# GearDeck · 跨平台外设控制与监控中心

**一套轻量桌面端，统一掌控你的无线键鼠、耳机、手柄与系统性能**

![Release](https://img.shields.io/github/v/release/alexzhong233/GearDeck?style=flat-square&color=0078D4)
![Platforms](https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20macOS%2012%2B-2ea44f?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square)
![Avalonia](https://img.shields.io/badge/UI-Avalonia%2011%20%2B%20FluentAvaloniaUI-8B5CF6?style=flat-square)
![QQ Group](https://img.shields.io/badge/QQ%20%E4%BA%A4%E6%B5%81%E7%BE%A4-1138847780-12B7F5?style=flat-square)

**简体中文** | [English](README_EN.md)

[下载安装包 (Releases)](https://github.com/alexzhong233/GearDeck/releases) · [快速安装](#快速安装与使用) · [支持设备与协议矩阵](#已接入品牌与硬件宏矩阵) · [本地构建](#本地构建与验证) · **QQ 交流群：1138847780**

</div>

---

![GearDeck v2.4.0 设备总览与任务栏贴片](docs/images/geardeck-overview.png)

> 如上图所示：**GearDeck** 可在同一面板集中管理 **13+ 台多品牌外设**（展示鼠标双电/接收器备电、TWS 耳机左右耳与充电盒三段电量、键盘与手柄充电底座状态，并支持一键打开对应网页驱动/官方驱动）；左下角嵌入式 **纯 Win32 + SkiaSharp 任务栏贴片** 实时常驻显示分组电量与双行系统监控，几乎不占用系统资源。

---

## 为什么选择 GearDeck

基于 **C# / .NET 8 + Avalonia 11 + FluentAvaloniaUI** 原生打造，兼顾 **Windows 11 Mica** 与 **macOS AcrylicBlur** 视觉体验：

- **拒绝“全家桶”常驻**：一套界面覆盖 **24 个原生 HID Provider**，告别为每个外设同时挂四五个臃肿官方驱动。
- **真实电量守恒**：仅展示或回退保存真实观测过的电量（`LastKnownBatteries`），绝不凭空估算或伪造有线模式未上报的电量数字；分体式耳机防止瞬时轮询未返回误判休眠。
- **极致轻量化与 Zero-SSD 静默运行**：Windows 任务栏贴片（`GearDeck.Widget`）纯 Win32 + `SkiaSharp` + `PerMonitorV2` 渲染，非调试模式下不写日常磁盘日志；关闭系统监控或取消勾选单个指标即可停止对应底层采样。
- **反作弊安全优先**：系统监控坚持纯用户态原生 API（可选只读 **HWiNFO Shared Memory v2** 桥接，**不内置任何 Ring-0 内核驱动**）；软件宏支持一键关闭并真实卸载全局钩子，且界面清晰提示竞技游戏风险。

---

## 核心功能亮点

### 1. 多品牌外设原生参数与板载管理（24 个 Provider）
- **鼠标深度调参**：多档 DPI / X·Y 独立灵敏度、125–8000 Hz 回报率、性能/竞技模式、MotionSync、直线修正、波纹控制、移动唤醒、LOD 与非对称抬起高度、角度校准、防抖延迟、休眠时间、板载配置槽位及物理按键重映射（含 Razer 严格 `tid=0x10` 与底面按键）。
- **通用键盘工作台与磁轴单键 / 成组 RT**：内置 6 套常用物理配列（60% / 65% / 75% / 80% / 98% / 100%）与支持框选的键阵画布，覆盖全局基线 / 成组 RT（Group RT）/ 单键覆写（Per-Key RT）三层调校与 SOCD（A↔D / W↔S）配对，兼容游戏规则自动切换、`GD1:` 跨设备分享码及半透明速查浮层，并无损整合 LEOBOG Hi98C Pro 完整控制台、VIA/QMK、ROG 磁轴安全协议与耳机/手柄/底座设备。
- **统一双模注册表 & 设备体验增强**：通过 `DeviceRegistry` 自动归一化有线/2.4G 双模设备，支持设备置顶排序、自定义标签、已记忆离线设备卡、基于实测耗电速率的剩余续航估算、低电量自动降频节能与一键切换 FPS / 办公 / 夜航场景模式。

### 2. 外设测试工具箱、系统监控与状态栏常驻（13 项指标）
- **内置外设测试工具箱**：纯本地实时采样鼠标真实回报率（Hz）与时间抖动（ms）折线、微动双击故障排障（`< 80 ms` 判定），以及全键无冲（NKRO）+ FPS 急停重叠/空档分析。
- **13 项实时指标**：`CPU` 占用 / 频率 / 温度（`CPU_TEMP`）、`RAM` 内存占比 / 已用物理内存、独立或集显 `GPU` 占用 / 温度 / 显存占用、`NET_DOWN` / `NET_UP` 64 位网速、磁盘活动 / 系统盘空间、开机时长。
- **Windows 多卡隔离与可选 HWiNFO 桥接**：通过 DXGI 枚举硬件适配器并用 PDH **按 LUID 隔离统计**，解决集显 + 独显混杂与混合本切换问题；支持零 Ring-0 只读读取 **HWiNFO Shared Memory (`HWiNFO_SENS_SM2`)** 补充 AMD/Intel CPU 与显卡温度。
- **macOS 原生 Retina 菜单栏**：支持分组图标平铺、双行堆叠监控（`@2x` Skia 渲染并在设置页 1:1 实时预览）、Mach `host_statistics64` 零子进程内存采样，以及 Apple Silicon `IOReport` / `IOHID` 免 `sudo` 温度与频率采集。
- **灵活可控与按需采样**：支持监控总开关（关闭采集零开销，重开自动恢复原分组显示）、系统监控分组在任务栏 / 菜单栏与外设组**自由调换前后顺序**，以及逐卡勾选需要采集和显示的指标。

### 3. 灵敏度换算、游戏自动切配置与宏中心
- **19 款热门 FPS 灵敏度换算**：输出 `cm/360°`、FOV 比例缩放与 `MDH 100%`，附带手速与 1K/2K 回报率饱和度物理指标，覆盖 CS2、Valorant、Apex、Overwatch 2、PUBG、Delta Force、R6S 等，支持自定义 DPI、分辨率与 `4:3` 拉伸修正。
- **游戏 / 前台窗口自动切配置**：按需扫描 Steam / Epic / Riot / WeGame / HoYoPlay / Battle.net / Xbox / EA / Ubisoft / GOG（Windows）及 `/Applications` / Steam（macOS），按规则自动切换并在退出后恢复桌面默认配置。
- **鼠标宏中心（软件宏 + 板载硬件宏）**：支持键鼠与滚轮上下（`0xF5`/`0xF6`）录制、独立动作延时编排；对支持开源板载协议的设备（Incott `0x09`、VIA/QMK、Logitech `0x8100`/Format 8、CompX Page4、Angry Miao RACE、Sinowealth `0x30`、Redragon `0xF3`）开放写入硬件闪存。

### 4. 在线更新与低耗后台设置
- 内置 GitHub Releases 在线更新（支持国内加速镜像、SHA-256 校验与失败自动回退直连）。
- 设置页可独立调节 **HID 轮询间隔**（`5–300s`，默认 `15s`）、**全局低电量阈值**（`5–80%`）、macOS `⌘Q` 隐藏 Dock / `×` 保留 Dock 策略及 Debug 日志开关。

---

## 快速安装与使用

### Windows（x64 · 免装 .NET 运行时）
1. 前往 [Releases](https://github.com/alexzhong233/GearDeck/releases) 下载对应版本：
   - **安装版**：`GearDeck-Setup-vX.Y.Z-win-x64.exe`（支持平滑覆盖升级）
   - **绿色版**：`GearDeck-vX.Y.Z-win-x64.zip`（解压后运行 `GearDeck.Desktop.exe`）
2. 自动继承本地已有 `settings.json` 与历史电量缓存；可在「任务栏贴片」页开启左下/右下嵌入式或悬浮式任务栏贴片（`GearDeck.Widget.exe`）。

### macOS（Apple Silicon `osx-arm64` / Intel `osx-x64` · macOS 12+）
1. 前往 [Releases](https://github.com/alexzhong233/GearDeck/releases) 下载对应架构的 `.dmg` 或 `.zip`，将 `GearDeck.app` 拖入 `/Applications`。
2. **首次启动如遇未公证提示**（“已损坏”或“无法验证开发者”），在终端执行：
   ```bash
   xattr -cr /Applications/GearDeck.app
   ```
3. **系统权限**：如需读写 USB/蓝牙键鼠 HID 参数或自动识别前台窗口，请在「系统设置 → 隐私与安全性」授予 **输入监控（Input Monitoring）** 与 **辅助功能（Accessibility）**。

---

## 双端能力对比

| 功能模块 | Windows 10/11 | macOS 12+ |
| --- | --- | --- |
| 外设 HID 发现与调参（24 个 Provider） | ✅ 完整支持 | ✅ IOHID + `ioreg` 蓝牙电量 |
| 19 款 FPS 灵敏度换算 & 诊断日志 | ✅ 完整支持 | ✅ 完整支持 |
| 前台应用 / 游戏识别自动切配置 | ✅ Win32 + 全屏独占判定 | ✅ `NSWorkspace` 原生进程检测 + `/Applications` & Steam 扫描 |
| 状态栏驻留 & 实时电量展示 | ✅ Win32 托盘 + 纯 Win32 任务栏贴片（可排序） | ✅ Retina 双行菜单栏平铺 / 图标 + 1:1 实时预览 |
| 系统监控面板 & 独立透明悬浮条 | ✅ 13 项全支持（DXGI LUID 隔离 + HWiNFO 桥接） | ✅ Mach 原生内存 / `IOReport`·`IOHID` 温度与频率（12 项） |
| 开机自启 | ✅ `HKCU\...\Run`（含睡眠唤醒恢复） | ✅ `~/Library/LaunchAgents` plist |
| 全局软件宏与硬件宏管理 | ✅ `SetWindowsHookEx` + `SendInput` + 板载直写 | ⚠️ 宏编辑、导入导出与板载直写（全局钩子受系统权限边界限制） |

---

## 已接入品牌与硬件宏矩阵

| 品牌 / 品类 | 协议与支持特性 | 板载硬件宏写入 | 状态 |
| --- | --- | --- | --- |
| 狼蛛 AULA / Incott | `0xFFA8` SSHS 2.0 磁轴/微动与 `0x09`（含 DPI/回报率/LOD/映射） | ✅ `Incott 0x09`（10 组 320B） | ✅ 已验证 |
| VIA / QMK / Vial 设备 | `0xFF60:0x0061` Raw HID（键盘、磁轴键盘与 Ploopy 等 VIA 鼠标） | ✅ 标准动态宏（`0x0C`~`0x0F`） | ✅ 已验证 |
| 罗技 Logitech | HID++ 2.0（`0x1004/0x1000`、`0x2202` HERO 2 步进 5 DPI `100–44000`/X·Y 独立/3 档 LOD、`0x8061` `125–8000 Hz`、`0x8100` Format 8、HITS `0x1B0C`）与 G600 专有协议；支持 **G PRO X SUPERLIGHT 2（GPW3 / DEX，`046D:C09B/C0A0/C54D`）**、GPW2（`046D:C094/C547`）及 PRO X3 双模自动归一 | ✅ `0x8100` 经典布局 & Format 8（PRO X3 SUPERSTRIKE，CRC-CCITT 校验） | ✅ 已验证 |
| 渴创 Keychron | `0xFFC1` 私有 64B 协议（**G6 HE 8K `3434:D09D`** + **TurboLink 8K 底座 `3434:D05A`** 双模自动归一，MagOptic 光学/磁轴微动切换、12 档行程与 11 档 RT、分离式 8K 回报率、11 档 LOD、20K FPS 竞技模式、真实电量及底座充电指示灯与灯效，支持跳转 `launcher.keychron.com`）与 VIA/QMK 键盘 | ⚙️ 仅支持软件宏 | ✅ 已验证 |
| Sinowealth（中颖 8051） | `0x258A` 白名单游戏鼠（Glorious Model O/D 有线、Delux M800DB 等） | ✅ `0x30` 协议 + 按键宏绑定 | ✅ 已实现 |
| Redragon 红龙 | `0x04D9` 白名单（M908 Impact / M711 Cobra，5 档板载切换） | ✅ 15 组 256B `0xF3` 宏直写 | ✅ 已实现 |
| 雷蛇 Razer | 91B Feature（class `07`/`02`，Viper V3 Pro `35000 DPI`/步进 1、按键重映射严格 `tid=0x10` 含底面 DPI 键、非对称 LOD） | ⚙️ 仅支持软件宏 & 单键重映射 | ✅ 已验证 |
| 万灵 / 兰族 / Endgame / Ninjutso / Finalmouse / 雷柏 | CompX 65B（WLmouse Beast X V2/G `42000 DPI` / 国内网页驱动 `chn.wlmouse.com/gg`；Lamzu Orcus `PAW3955` `50000 DPI`/1-DPI/5 档 LOD 与 `T1 0x8B` 配对识别）/ EggWe / Ninjutso / Finalmouse / 雷柏 VT9 Pro & **A-Hub 2.0（`VT2 RT MASTER V2` `24AE:4B21/1B21/145A`、`VT2 RT V2` `24AE:4B20/1B20` 及 V2 MAX 系列：`Report 0x06`/`0x08`/`0x07`、`LM20RT` 磁感微动 RT/振动触感、8K 回报率、11 档 LOD、6 档性能模式、直线/波纹/玻璃追踪与 8 槽位板载配置，支持跳转 `hub.rapoo.cn`）** | ✅ CompX Page4（4 槽板载宏） | ✅ 已验证 |
| ATK / VXE / VGN | CompX `0x08` + BITMOUSE 64B `0x72`（接收器型号持久化） | ⚙️ 仅支持软件宏 | ✅ 已验证 |
| 迈从 MCHOSE / 怒喵 Angry Miao | MCHOSE V2/V3 与 Airoha RACE（AM Infinity `.97` 鼠标灯效 `NV 24586`/`12467` 与接收器备用电池仓显示） | ✅ Airoha RACE `type=8` 板载宏（AM Infinity `.97`） | ✅ 已验证 |
| 名龙星球 MLOONG / LEOBOG | MLOONG 64B & `0x08`；LEOBOG `Hi98C Pro` 有线/无线调参与改键（含 Mac → Win 一键映射） | ⚙️ 仅支持软件宏 | ✅ 已验证 |
| 达摩鲨 Darmoshark | `dms_v2` `0xFF0A` 协议（Air28 `1915:0814` / `8KPL Receiver 1915:0801` 双模自动归一与全参数调校） | ⚙️ 仅支持软件宏 & 按键重映射 | ✅ 已验证 |
| Teevolution / Vancer | Teevolution Terra Pro `3554:F522/F523`（RapidSync 8K 双模自动归一 + `0xFF08/0x0A` 屏幕时钟自动/手动同步）；Vancer Gretxa 惊雷鲨 `258A:002E/002F`（CompX `0x08` 520B / PAW3370 有线与纯 2.4G + `05 90` 真实电量） | ⚙️ 仅支持软件宏 | ✅ 已验证 |
| Pico 2 W DS5Dongle | DualSense Edge `054C:0DF2` / DS5Dongle `054C:0CE6` 手柄电量；Pico 2 W 固件 `0xF6–0xF9` 调参入口 | — | ✅ 已实现 |
| ROG / 索尼 Sony / Audeze / SteelSeries / 飞智 / 海盗船 / HyperX | Aura/OMNI & Gear Link（Falchion Ace 75 HE 全键 `0.1–3.5 mm`/RT/8K/SpeedTap，Scope II RX 98 SpeedTap/11 种 Aura/低电提醒，Delta II `40/60/80 ms`/EQ/语音提示）、INZONE Buds（三段电量与降噪控制）& PULSE 3D、飞智八爪鱼 5（力反馈扳机/1–4 号配置/屏幕摇杆参数）& CD2 底座（162-LED 灯效与 4 项充电联动）、Maxwell、Nova 5/7+、Bragi | — | ✅ 已验证 |
| 手柄与蓝牙通用设备 | Windows XInput / DualSense / Switch Pro + Win32 SetupAPI & macOS `ioreg` 电量 | — | ✅ 已实现 |

---

## 本地构建与验证

确保已安装 **.NET 8 SDK**（Windows 生成安装程序另需 Inno Setup 6）：

```powershell
# 1. 运行全量单元测试（Windows / macOS 通用）
dotnet restore GearDeck.slnx /p:NuGetAudit=false
dotnet test tests/GearDeck.Tests/GearDeck.Tests.csproj -c Release --no-restore

# 2. 构建跨平台主程序（Windows 构建时自动同步输出 GearDeck.Widget.exe 到同目录）
dotnet build src/GearDeck.Desktop/GearDeck.Desktop.csproj -c Release --no-restore

# 3. 发布自包含单目录成品（Windows x64）
dotnet publish src/GearDeck.Desktop/GearDeck.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish/win-x64
dotnet publish src/GearDeck.Widget/GearDeck.Widget.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish/win-x64
```

Windows 构建后可直接运行 `src/GearDeck.Desktop/bin/Release/net8.0/GearDeck.Desktop.exe`。

---

## 目录结构

```text
.github/workflows/     GitHub Actions 双端自动编译、测试、打包与 Release 工作流
docs/                  项目文档与 README 展示截图（docs/images/）
scripts/               Windows 打包（package-release.ps1）与 Inno Setup 安装脚本（installer.iss）
src/GearDeck.Core      核心模型、统一设备注册表（DeviceRegistry）、HID 安全通道、24 个 Provider 与更新客户端
src/GearDeck.Desktop   Avalonia 11 + FluentAvaloniaUI 跨平台主程序（Windows + macOS）
src/GearDeck.Widget    Windows 纯 Win32 + SkiaSharp 独立轻量任务栏贴片（PerMonitorV2）
src/Shared             Desktop 与 Widget 复用的跨平台系统指标引擎与 HWiNFO Shared Memory 只读桥接
tests/GearDeck.Tests   硬件协议、板载宏编码、灵敏度换算、系统监控与 AXAML 安全红线单元测试
```
