<div align="center">

# GearDeck · Cross-Platform Peripheral Control & System Monitor

**One lightweight desktop hub for your wireless mice, keyboards, headsets, controllers, and live system telemetry**

![Release](https://img.shields.io/github/v/release/alexzhong233/GearDeck?style=flat-square&color=0078D4)
![Platforms](https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20macOS%2012%2B-2ea44f?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square)
![Avalonia](https://img.shields.io/badge/UI-Avalonia%2011%20%2B%20FluentAvaloniaUI-8B5CF6?style=flat-square)
![QQ Group](https://img.shields.io/badge/QQ%20Group-1138847780-12B7F5?style=flat-square)

[简体中文](README.md) | **English**

[Download (Releases)](https://github.com/alexzhong233/GearDeck/releases) · [Quick Start](#quick-start) · [Supported Devices & Macros](#supported-brands--onboard-macro-matrix) · [Build from Source](#build--verification) · **QQ Group: 1138847780**

</div>

---

![GearDeck v2.4.0 Device Overview & Taskbar Widget](docs/images/geardeck-overview.png)

> Shown above: **GearDeck** manages **13+ multi-brand peripherals** in a single overview (dual-battery / receiver spare-battery status, L/R earbuds + charging case telemetry, keyboards, controllers & charging docks, plus quick links to web/vendor drivers), paired with an ultra-light **pure Win32 + SkiaSharp taskbar widget** in the bottom-left corner displaying live group battery levels and stacked system metrics.

---

## Why GearDeck

Built with **C# / .NET 8 + Avalonia 11 + FluentAvaloniaUI**, delivering native **Windows 11 Mica** and **macOS AcrylicBlur** experiences:

- **No More Bloatware Suites**: One unified app covers **24 native HID providers**, replacing heavy always-running vendor suites across different brands.
- **Honest Battery Reporting**: Displays or falls back exclusively to real observed percentages (`LastKnownBatteries`) — never fabricates estimates when wired or sleeping, and avoids false sleep states on split TWS earbuds.
- **Ultra-Light & Zero-SSD Idle Footprint**: `GearDeck.Widget` renders via pure Win32 + `SkiaSharp` (`PerMonitorV2`) with no daily disk logging in non-debug mode; disabling system monitoring or unchecking individual metrics immediately stops their underlying sensor polls.
- **Anti-Cheat Safe by Design**: Uses pure user-mode native OS APIs (plus optional read-only **HWiNFO Shared Memory v2** bridging, **zero Ring-0 kernel drivers**). Software macros can be globally toggled off at any time to immediately unhook background listeners, with clear in-app anti-cheat warnings.

---

## Key Features

### 1. Native Multi-Brand HID Tuning & Onboard Profiles (24 Providers)
- **Mice**: Multi-stage DPI / independent X·Y sensitivity, 125–8000 Hz polling rate, performance/competitive modes, MotionSync, angle snapping, ripple control, motion wake, LOD & asymmetric lift-off distance, angle tuning, debounce latency, sleep timeout, onboard profile slots, and physical button remapping (including Razer strict `tid=0x10` & bottom DPI button).
- **Universal Keyboard Studio & Per-Key / Group Magnetic RT**: Includes 6 physical layouts (60% / 65% / 75% / 80% / 98% / 100%) and a drag-selectable key matrix canvas supporting 3-tier tuning (`Global < Group RT < Per-Key RT`), SOCD (`A↔D` / `W↔S`) pairing, per-game magnetic profile auto-switching, `GD1:` share codes, and an always-on-top quick overlay — alongside full embedded LEOBOG Hi98C Pro controls, VIA/QMK, ROG magnetic protocol, headsets, controllers, and charging docks.
- **Unified Registry & Device UX**: `DeviceRegistry` merges wired/2.4G modes cleanly, plus pinned device ordering, custom tags, remembered offline device cards, real-rate battery life estimates, automatic low-battery power saver, and 1-click scenario switching (FPS / Office / Eco).

### 2. Peripheral Toolbox, Telemetry & Status Bar (13 Metrics)
- **Built-In Peripheral Performance Toolbox**: Real-time local mouse polling-rate (Hz) & time-jitter (ms) charting, microswitch double-click fault detector (`< 80 ms`), and NKRO key matrix + FPS counter-strafe overlap/gap analyzer.
- **13 Live Metrics**: `CPU` usage / clock / temperature (`CPU_TEMP`), `RAM` usage / used physical memory, `GPU` usage / temperature / VRAM, `NET_DOWN` / `NET_UP` 64-bit speeds, disk activity / system drive free space, and uptime.
- **Multi-GPU LUID Isolation & Optional HWiNFO Bridge (Windows)**: Enumerates hardware adapters via DXGI and buckets PDH GPU/VRAM counters **by LUID** so iGPU + dGPU setups and Optimus laptops never double-count or mix cards. Optional **HWiNFO Shared Memory (`HWiNFO_SENS_SM2`)** bridge reads AMD/Intel CPU and GPU temperatures with zero Ring-0 drivers.
- **Native macOS Retina Menu Bar**: Tiled group icons, stacked dual-line metrics (`@2x` Skia rendering with 1:1 live preview adapting to Light/Dark themes), zero-subprocess Mach `host_statistics64` memory sampling, and `sudo`-free Apple Silicon `IOReport` / `IOHID` frequency & temperature readouts.
- **Reorderable & Scoped Polling**: System Monitor acts as a reorderable group alongside peripherals in the taskbar/menu bar; users can toggle collection globally (auto-restoring bar preferences on re-enable) and check/uncheck individual metric cards to skip unneeded sensor polling.

### 3. FPS Sensitivity Converter, Game Auto-Switch & Macro Hub
- **19-Game FPS Sensitivity Converter**: Computes `cm/360°`, Focal-Length FOV scaling, and `MDH 100%`, plus hand speed and 1K/2K polling saturation indicators across CS2, Valorant, Apex Legends, Overwatch 2, PUBG, Battlefield, COD, Delta Force, R6S, Marvel Rivals, Escape from Tarkov, etc., with `4:3` stretched aspect compensation.
- **Game & Foreground Window Auto-Switch**: Scans Steam, Epic, Riot, WeGame, HoYoPlay, Battle.net, Xbox, EA, Ubisoft, and GOG libraries on demand (no startup disk thrashing), switches hardware presets automatically on foreground match, and restores desktop defaults on exit.
- **Macro Hub (Software + Onboard Flash)**: Record keyboard/mouse actions and scroll up/down (`0xF5`/`0xF6`) with per-step delays; onboard hardware macro writing is enabled for verified open protocols (`Incott 0x09`, VIA/QMK, Logitech `0x8100` / Format 8, CompX Page4, Angry Miao RACE, Sinowealth `0x30`, Redragon `0xF3`).

### 4. Auto-Updater & Granular Controls
- Built-in GitHub Releases updater with mirror acceleration, SHA-256 verification, and automatic direct fallback.
- Configurable HID polling interval (`5–300s`, default `15s`), global low-battery threshold (`5–80%`), macOS `⌘Q` hide-Dock vs. `×` keep-Dock behavior, and an isolated Debug logging toggle.

---

## Quick Start

### Windows (x64 · Self-Contained, No Separate .NET Runtime Required)
1. Download from [Releases](https://github.com/alexzhong233/GearDeck/releases):
   - **Installer**: `GearDeck-Setup-vX.Y.Z-win-x64.exe` (supports smooth in-place upgrades)
   - **Portable ZIP**: `GearDeck-vX.Y.Z-win-x64.zip` (extract and run `GearDeck.Desktop.exe`)
2. Existing local `settings.json` and `LastKnownBatteries` caches are preserved automatically; enable the bottom-left/bottom-right embedded or floating taskbar strip (`GearDeck.Widget.exe`) from the Taskbar Widget page.

### macOS (Apple Silicon `osx-arm64` / Intel `osx-x64` · macOS 12+)
1. Download the matching `.dmg` or `.zip` from [Releases](https://github.com/alexzhong233/GearDeck/releases) and drag `GearDeck.app` to `/Applications`.
2. **First Launch Gatekeeper Notice** (for unsigned/unnotarized open-source builds reporting *"damaged"* or *"unverified developer"*):
   ```bash
   xattr -cr /Applications/GearDeck.app
   ```
3. **Permissions**: Grant **Input Monitoring** (for USB/Bluetooth HID read/write) and **Accessibility** (for foreground app auto-switching) in *System Settings → Privacy & Security*.

---

## Platform Capability Matrix

| Feature | Windows 10/11 | macOS 12+ |
| --- | --- | --- |
| Peripheral HID Discovery & Tuning (24 Providers) | ✅ Full support | ✅ IOHID + `ioreg` Bluetooth battery |
| 19-Game FPS Sensitivity Converter & Diagnostics | ✅ Full support | ✅ Full support |
| Foreground App / Game Auto-Profile Switching | ✅ Win32 + exclusive fullscreen detection | ✅ `NSWorkspace` native detection + `/Applications` & Steam scan |
| Tray & Always-On Status Bar | ✅ Win32 Tray + pure Win32 Taskbar Widget (reorderable) | ✅ Retina dual-line menu bar icons + 1:1 live preview |
| System Telemetry Panel & Floating Overlay | ✅ All 13 metrics (DXGI LUID isolation + HWiNFO bridge) | ✅ Mach memory / `IOReport`·`IOHID` CPU & GPU sensors (12 metrics) |
| Launch on Startup | ✅ `HKCU\...\Run` (with sleep/wake recovery) | ✅ `~/Library/LaunchAgents` plist |
| Software Hooks & Onboard Hardware Macros | ✅ `SetWindowsHookEx` + `SendInput` + onboard write | ⚠️ Macro editor, JSON import/export & onboard write (global hooks limited by macOS permissions) |

---

## Supported Brands & Onboard Macro Matrix

| Brand / Category | Protocol & Capabilities | Onboard Hardware Macro Write | Status |
| --- | --- | --- | --- |
| AULA / Incott | `0xFFA8` SSHS 2.0 Hall-effect/micro-switch & `0x09` (DPI/polling/LOD/remap) | ✅ `Incott 0x09` (10 slots, 320B) | ✅ Verified |
| VIA / QMK / Vial | `0xFF60:0x0061` Raw HID (keyboards, HE boards & VIA mice like Ploopy) | ✅ Dynamic macros (`0x0C`–`0x0F`) | ✅ Verified |
| Logitech | HID++ 2.0 (`0x1004/0x1000`, `0x2202` 5-step DPI `100–44000`/XY/3-level LOD, `0x8061` `125–8000 Hz`, `0x8100` Format 8, HITS `0x1B0C`) & G600 protocol; **PRO X SUPERLIGHT 2 (GPW3 / DEX, `046D:C09B/C0A0/C54D`)**, GPW2 (`046D:C094/C547`) & PRO X3 dual-mode unification | ✅ Classic `0x8100` & Format 8 (PRO X3 SUPERSTRIKE, CRC-CCITT) | ✅ Verified |
| Keychron | `0xFFC1` proprietary 64B protocol (**G6 HE 8K `3434:D09D`** + **TurboLink 8K Dock `3434:D05A`** dual-mode unification, MagOptic optical/magnetic switch mode, 12-level actuation + 11-level RT, separate 8K polling, 11-level LOD, 20K FPS mode, real battery %, dock charge LED & RGB, `launcher.keychron.com` link) + VIA/QMK boards | ⚙️ Software macros only | ✅ Verified |
| Sinowealth (8051) | `0x258A` allowlist gaming mice (Glorious Model O/D wired, Delux M800DB, etc.) | ✅ `0x30` protocol + key macro binding | ✅ Implemented |
| Redragon | `0x04D9` allowlist (M908 Impact / M711 Cobra, 5 onboard profiles) | ✅ 15 slots, 256B `0xF3` direct write | ✅ Implemented |
| Razer | 91B Feature (class `07`/`02`, Viper V3 Pro `35000 DPI`/1-DPI step, strict `tid=0x10` key remap incl. bottom DPI key, asymmetric LOD) | ⚙️ Software macros & single-key remap | ✅ Verified |
| WLmouse / Lamzu / Endgame / Ninjutso / Finalmouse / Rapoo | CompX 65B (WLmouse Beast X V2/G `42000 DPI` / web driver link; Lamzu Orcus `PAW3955` `50000 DPI`/1-DPI/5-level LOD & `T1 0x8B` pairing) / EggWe / Ninjutso / Finalmouse / Rapoo VT9 Pro & **A-Hub 2.0 (`VT2 RT MASTER V2` `24AE:4B21/1B21/145A`, `VT2 RT V2` `24AE:4B20/1B20` & V2 MAX series: `Report 0x06`/`0x08`/`0x07`, `LM20RT` optical-magnetic RT & haptics, 8K polling, 11-level LOD, 6 sensor performance modes, linear/ripple/glass tracking, 8 onboard profiles & `hub.rapoo.cn` link)** | ✅ CompX Page4 (4 onboard macro slots) | ✅ Verified |
| ATK / VXE / VGN | CompX `0x08` + BITMOUSE 64B `0x72` (persistent receiver model detection) | ⚙️ Software macros only | ✅ Verified |
| MCHOSE / Angry Miao | MCHOSE V2/V3 & Airoha RACE (AM Infinity `.97` lighting `NV 24586`/`12467` & receiver spare battery slot telemetry) | ✅ Airoha RACE `type=8` (AM Infinity `.97`) | ✅ Verified |
| MLOONG / LEOBOG | MLOONG 64B & `0x08`; LEOBOG `Hi98C Pro` wired/wireless tuning & remapping (incl. 1-click Mac → Win mapping) | ⚙️ Software macros only | ✅ Verified |
| Darmoshark | `dms_v2` `0xFF0A` protocol (Air28 `1915:0814` / `8KPL Receiver 1915:0801` wired+2.4G unification & full tuning) | ⚙️ Software macros & key remapping | ✅ Verified |
| Teevolution / Vancer | Teevolution Terra Pro `3554:F522/F523` (RapidSync 8K normalization + `0xFF08/0x0A` receiver clock sync); Vancer Gretxa `258A:002E/002F` (CompX `0x08` 520B / PAW3370 wired & 2.4G + `05 90` battery) | ⚙️ Software macros only | ✅ Verified |
| Pico 2 W DS5Dongle | DualSense Edge `054C:0DF2` / DS5Dongle `054C:0CE6` battery + Pico 2 W firmware `0xF6–0xF9` tuning entry | — | ✅ Implemented |
| ROG / Sony / Audeze / SteelSeries / Flydigi / Corsair / HyperX | Aura/OMNI & Gear Link (Falchion Ace 75 HE `0.1–3.5 mm`/RT/8K/SpeedTap, Scope II RX 98 SpeedTap/11 Aura modes, Delta II `40/60/80 ms`/EQ), INZONE Buds (3-part battery & ANC) & PULSE 3D, Flydigi Apex 5 (triggers/profiles/screen/sticks) & CD2 Dock (162-LED & dock switches), Maxwell, Nova 5/7+, Bragi | — | ✅ Verified |
| Controllers & Generic Bluetooth | Windows XInput / DualSense / Switch Pro + Win32 SetupAPI & macOS `ioreg` battery telemetry | — | ✅ Implemented |

---

## Build & Verification

Requires **.NET 8 SDK** (plus Inno Setup 6 on Windows for `.exe` installer packaging):

```powershell
# 1. Run full unit test suite (Windows & macOS)
dotnet restore GearDeck.slnx /p:NuGetAudit=false
dotnet test tests/GearDeck.Tests/GearDeck.Tests.csproj -c Release --no-restore

# 2. Build cross-platform desktop app (auto-copies GearDeck.Widget.exe alongside on Windows)
dotnet build src/GearDeck.Desktop/GearDeck.Desktop.csproj -c Release --no-restore

# 3. Publish self-contained single-folder bundle (Windows x64)
dotnet publish src/GearDeck.Desktop/GearDeck.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish/win-x64
dotnet publish src/GearDeck.Widget/GearDeck.Widget.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish/win-x64
```

After building on Windows, launch `src/GearDeck.Desktop/bin/Release/net8.0/GearDeck.Desktop.exe`.

---

## Repository Structure

```text
.github/workflows/     GitHub Actions dual-platform CI build, test, packaging, and release workflows
docs/                  Project documentation and README showcase screenshots (docs/images/)
scripts/               Windows packaging (package-release.ps1) and Inno Setup script (installer.iss)
src/GearDeck.Core      Core models, DeviceRegistry, safe HID channels, 24 providers, sensitivity & updater
src/GearDeck.Desktop   Avalonia 11 + FluentAvaloniaUI cross-platform desktop app (Windows + macOS)
src/GearDeck.Widget    Pure Win32 + SkiaSharp lightweight Windows taskbar widget (PerMonitorV2)
src/Shared             Cross-platform system metrics engine & HWiNFO Shared Memory read-only bridge
tests/GearDeck.Tests   Protocol, onboard macro, sensitivity, telemetry & AXAML safety unit tests
```
