## GearDeck {{TAG}} · 跨平台外设控制与监控中心 (Windows + macOS)

> 基于 **Avalonia 11 + FluentAvaloniaUI** 完成双端原生体验升级，覆盖多品牌键鼠 HID 调校、LEOBOG Hi98C Pro 完整可视化驱动、灵敏度换算、游戏自动切配置、鼠标宏与系统监控。

### 下载说明
- **Windows (x64 · 免安装运行库)**：
  - `GearDeck-Setup-*-win-x64.exe`：一键安装版（可平滑覆盖升级旧版）
  - `GearDeck-v*-win-x64.zip`：绿色免安装压缩包
- **macOS (Apple Silicon M 系列请选 `osx-arm64`，Intel 请选 `osx-x64`)**：
  - `GearDeck-v*-osx-*.dmg` / `.zip`（内置完整 `GearDeck.app`）
  - **macOS 首次打开提示“已损坏/无法验证开发者”时**（因开源个人包未经 Apple 公证），请先拖入 `/Applications` 后在终端执行：
    ```bash
    xattr -cr /Applications/GearDeck.app
    ```
  - 如需读取键盘/鼠标 HID 与监听前台应用，请在「系统设置 → 隐私与安全性」授予 **输入监控（Input Monitoring）** 与 **辅助功能（Accessibility）** 权限。

### 本版亮点
{{HIGHLIGHTS}}
