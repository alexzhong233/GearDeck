using System.Globalization;
using System.Text;
using HidSharp;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;

namespace GearDeck.Core.Providers;

/// <summary>
/// Sinowealth (中颖 8051，VID `0x258A` 特定游戏鼠标 PID 白名单) 协议：
/// 参考 `libratbag/src/driver-sinowealth.c`，使用 520B Feature Report (`0x04`/`0x06`/`0x08`) 与 Command (`0x05`)，
/// 支持 Glorious Model O / O- / D / D- 有线版、Delux M800DB 等经典中颖鼠标的 DPI、回报率、防抖、板载档位与 0x30 板载硬件宏；
/// 0x08 双接口 (cmd `0x05` / cfg `0x08`) 额外支持 Vancer Gretxa 惊雷鲨、Delux M800 2.4G 的 DPI 档位与灯效。
/// 严格排除 LEOBOG (`0x010C`) 与 AULA (`0x0136`/`0x0138`)。
/// </summary>
public sealed class SinowealthProvider : ITunablePeripheralProvider
{
    public const string ProviderName = "Sinowealth";
    public const ushort VendorId = 0x258A;

    public const byte ReportIdConfig = 0x04;
    public const byte ReportIdCmd = 0x05;
    public const byte ReportIdConfigLong = 0x06;
    public const byte ReportIdConfigM800 = 0x08;
    public const byte CmdWirelessActivate = 0x80;
    public const byte CmdLedCommit = 0x90;
    public const byte SensorPmw3325 = 0x0B;
    public const byte SensorPaw3370 = 0x14;
    public const int ConfigReportSize = 520;
    public const int ConfigSize08 = 154;
    public const int ConfigWriteOffset = 8;

    private const byte CmdGetConfig1 = 0x11;
    private const byte CmdGetButtons1 = 0x12;
    private const byte CmdDebounce = 0x1A;
    private const byte CmdMacro = 0x30;
    private const byte CmdFirmwareVersion = 0x01;
    private const int ButtonReportPayloadSize = 88;
    private const int MaxMacroEvents = 168;

    internal const byte ConfigCmdOffset08 = 0x10;
    internal const int OffSensor = 9;
    internal const int OffRate = 10;
    internal const int OffDpiCtl = 11;
    internal const int OffDpi = 13;
    internal const int OffLedEffect = 69;
    internal const int OffLedBrightness = 72;
    internal const int OffLedColor = 73;

    private static readonly int[] SupportedPollingRates = [125, 250, 500, 1000];

    private static readonly LodOption[] LightingModes08 =
    [
        new(0, "关闭"),
        new(2, "常亮"),
        new(3, "呼吸"),
        new(5, "霓虹循环"),
    ];

    private static readonly Dictionary<ushort, string> SupportedMouseModels = new()
    {
        [0x0036] = "Glorious Model O / O- (Wired)",
        [0x0033] = "Glorious Model D / D- (Wired)",
        [0x002E] = "Delux M800DB (Wired/2.4G)",
        [0x002F] = "Delux M800 (Sinowealth)",
        [0x0027] = "Sinowealth 8051 Gaming Mouse (DM5 / Xenon)",
        [0x002A] = "Sinowealth 8051 Gaming Mouse (G-Wolves)",
    };

    public string Name => ProviderName;

    internal static bool IsSupportedPid(ushort pid) => SupportedMouseModels.ContainsKey(pid);

    public bool CanHandleDevice(string deviceId)
        => deviceId.StartsWith("sinowealth:", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<PeripheralDevice> Enumerate()
    {
        var results = new List<PeripheralDevice>();
        var groups = HidSafe.EnumerateDevicesByVendor(VendorId)
            .Where(d => IsSupportedPid((ushort)d.ProductID))
            .GroupBy(d => (ushort)d.ProductID);

        foreach (var g in groups)
        {
            ushort pid = g.Key;
            string? rawName = g.Select(HidSafe.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            byte[]? firmware = null;
            bool wirelessOnline = true;
            int? batteryPercent = null;
            if (pid is 0x002E or 0x002F)
            {
                using (var cmdCh = OpenCommandChannel(pid))
                {
                    if (cmdCh != null)
                    {
                        firmware = QueryFirmware(cmdCh);
                        if (pid == 0x002F)
                        {
                            var linkRep = QueryWirelessLinkReport(cmdCh);
                            wirelessOnline = linkRep != null && IsWirelessOnlineResponse(linkRep);
                            if (linkRep != null && IsWirelessActiveLinkResponse(linkRep))
                                batteryPercent = QueryWirelessBattery(cmdCh);
                        }
                    }
                    else if (pid == 0x002F)
                    {
                        wirelessOnline = false;
                    }
                }

                if (pid == 0x002F && !wirelessOnline)
                {
                    using var m800 = OpenM800Session(pid);
                    if (m800 != null)
                    {
                        byte[]? cfg = Query08Config(m800, CmdGetConfig1, isWireless: true);
                        if (IsValid08Config(cfg))
                            wirelessOnline = true;
                    }
                }
            }

            string model = !string.IsNullOrWhiteSpace(rawName)
                ? rawName.Trim()
                : SupportedMouseModels.GetValueOrDefault(pid, $"Sinowealth {pid:X4}");
            if (firmware != null && FirmwareMentions1688(firmware))
                model = "Vancer Gretxa 惊雷鲨";

            bool offline = pid == 0x002F && !wirelessOnline;

            results.Add(new PeripheralDevice
            {
                Id = $"sinowealth:{VendorId:X4}-{pid:X4}",
                VendorId = VendorId,
                ProductId = pid,
                Name = model,
                Kind = DeviceKind.Mouse,
                Provider = ProviderName,
                Connected = true,
                IsSleeping = offline,
                BatteryPercent = batteryPercent,
                State = batteryPercent.HasValue ? BatteryState.Normal : BatteryState.Unknown,
                Transport = pid == 0x002F ? "2.4G" : "USB",
                Note = offline
                    ? "2.4G 接收器已连接（鼠标休眠或已切有线）"
                    : "Sinowealth 8051 协议（支持 DPI / 回报率 / 去抖 / 0x30 板载宏）",
                LastUpdated = DateTimeOffset.Now,
            });
        }
        return results;
    }

    public DeviceTuningCapabilities QueryCapabilities(string deviceId)
    {
        var caps = new DeviceTuningCapabilities { DeviceId = deviceId };
        if (!ProviderIdHelper.TryParseVidPid(deviceId, out ushort vid, out ushort pid) || vid != VendorId || !IsSupportedPid(pid))
        {
            caps.StatusMessage = "无效的 Sinowealth 设备标识。";
            return caps;
        }

        if (pid is 0x002E or 0x002F)
        {
            var opened = OpenM800SessionWithFallback(pid);
            if (opened is var (m800, effectivePid))
            {
                using (m800)
                {
                    bool isWireless = effectivePid == 0x002F;
                    if (isWireless)
                        _ = ProbeWirelessOnline(m800.Cmd);

                    byte[]? cfg08 = Query08Config(m800, CmdGetConfig1, isWireless);
                    if (!IsValid08Config(cfg08))
                    {
                        caps.IsOnline = false;
                        caps.StatusMessage = isWireless
                            ? "2.4G 接收器已连接，但鼠标未响应（可能休眠或已切有线）。"
                            : "读取 Sinowealth 0x08 板载配置失败。";
                        return caps;
                    }

                    caps.IsOnline = true;
                    ParseConfigCapabilities08(cfg08!, caps);
                    if (TryReadDebounceMs(m800.Cmd, out int debounceMs))
                    {
                        caps.SupportsDebounce = true;
                        caps.MaxDebounceMs = 16;
                        caps.CurrentDebounceMs = debounceMs;
                    }

                    caps.SupportsOnboardMacroUpload = true;
                    caps.OnboardMacroSlotCount = 8;
                    caps.MacroCapabilityNote = "Sinowealth 0x08：支持将键盘按键/鼠标点击与延迟写入板载宏并绑定到侧键。";
                    caps.StatusMessage = "已读取 Sinowealth 0x08 硬件配置。";
                    return caps;
                }
            }
        }

        var (cfgCh, isLong) = OpenConfigChannel(pid);
        if (cfgCh == null)
        {
            caps.StatusMessage = "未找到 Sinowealth 520B Feature 控制通道。";
            return caps;
        }

        using (cfgCh)
        {
            byte reportId = isLong ? ReportIdConfigLong : ReportIdConfig;
            byte[]? cfg = QueryConfig(cfgCh, reportId, CmdGetConfig1);
            if (cfg == null || cfg.Length < 48)
            {
                caps.StatusMessage = "读取 Sinowealth 板载配置失败。";
                return caps;
            }

            caps.IsOnline = true;
            ParseConfigCapabilities(cfg, caps);

            if (!isLong && cfg.Length >= 10 && TryReadDebounceMs(pid, out int debounceMs))
            {
                caps.SupportsDebounce = true;
                caps.MaxDebounceMs = 16;
                caps.CurrentDebounceMs = debounceMs;
            }

            caps.SupportsOnboardMacroUpload = true;
            caps.OnboardMacroSlotCount = 8;
            caps.MacroCapabilityNote = "Sinowealth 0x30 协议：支持将键盘按键/鼠标点击与延迟 (1~255ms) 写入板载宏并绑定到侧键。";
            caps.StatusMessage = "已读取 Sinowealth 硬件配置。";
            return caps;
        }
    }

    public DeviceTuningResult ApplySettings(string deviceId, DeviceTuningUpdate update)
    {
        if (!ProviderIdHelper.TryParseVidPid(deviceId, out ushort vid, out ushort pid) || vid != VendorId || !IsSupportedPid(pid))
            return new DeviceTuningResult(false, "无效的 Sinowealth 设备标识。");

        if (pid is 0x002E or 0x002F)
        {
            var opened = OpenM800SessionWithFallback(pid);
            if (opened is var (m800, effectivePid))
                return ApplySettings08(deviceId, effectivePid, m800, update);
        }

        var (cfgCh, isLong) = OpenConfigChannel(pid);
        if (cfgCh == null)
            return new DeviceTuningResult(false, "打开 Sinowealth 控制通道失败。");

        var notes = new List<string>();
        var errors = new List<string>();
        byte reportId = isLong ? ReportIdConfigLong : ReportIdConfig;

        using (cfgCh)
        {
            byte[]? cfg = QueryConfig(cfgCh, reportId, CmdGetConfig1);
            if (cfg == null || cfg.Length < ConfigReportSize)
            {
                return new DeviceTuningResult(false, "读取 Sinowealth 当前配置失败，无法安全回写。");
            }

            bool writeCfg = false;
            byte sensorType = cfg[9];
            if (update.PollingRateHz is { } hz && EncodePollingRate(hz) is { } rateCode)
            {
                cfg[10] = (byte)((cfg[10] & 0xF0) | (rateCode & 0x0F));
                writeCfg = true;
                notes.Add($"回报率 {hz} Hz");
            }

            if (update.Dpi is { } dpi)
            {
                int activeSlot = Math.Clamp(((cfg[11] >> 4) & 0x0F) - 1, 0, 7);
                int maxDpi = GetMaxDpiForSensor(sensorType);
                int clamped = Math.Clamp(dpi.X, 100, maxDpi);
                byte rawDpi = EncodeDpi(sensorType, clamped);
                bool xyIndependent = (cfg[10] & 0x80) != 0;
                if (xyIndependent)
                {
                    cfg[13 + activeSlot * 2] = rawDpi;
                    cfg[14 + activeSlot * 2] = EncodeDpi(sensorType, Math.Clamp(dpi.Y, 100, maxDpi));
                }
                else
                {
                    cfg[13 + activeSlot] = rawDpi;
                }
                writeCfg = true;
                notes.Add($"DPI {clamped}");
            }

            if (writeCfg)
            {
                cfg[0] = reportId;
                cfg[1] = CmdGetConfig1;
                // Preserve firmware config payload size if present; standard Sinowealth writes len-8 at byte[3].
                if (cfg[3] == 0) cfg[3] = (byte)((isLong ? 167 : 137) - ConfigWriteOffset);
                if (!cfgCh.WriteFeature(cfg))
                    errors.Add("写入 Sinowealth DPI/回报率配置失败");
            }

            if (update.DebounceMs is { } debMs)
            {
                if (WriteDebounceMs(pid, debMs))
                    notes.Add($"防抖 {Math.Clamp(debMs, 4, 16)} ms");
                else
                    errors.Add("写入防抖时间失败");
            }

            if (update.UploadMacro is { } macroUp)
            {
                byte macroIdx = (byte)(Math.Clamp(macroUp.MacroSlot, 0, 19) + 1);
                byte[] macroReport = EncodeMacroReport(reportId, macroIdx, macroUp.Macro);
                if (!cfgCh.WriteFeature(macroReport))
                {
                    errors.Add("写入 Sinowealth 0x30 硬件宏数据失败");
                }
                else
                {
                    byte[]? btnReport = QueryConfig(cfgCh, reportId, CmdGetButtons1);
                    if (btnReport == null || btnReport.Length < ConfigReportSize ||
                        !PatchButtonReportWithMacro(btnReport, macroUp.TargetButtonSlot, macroIdx, macroUp.Macro.LoopMode, macroUp.Macro.RepeatCount))
                    {
                        errors.Add("绑定宏到 Sinowealth 按键报表失败");
                    }
                    else
                    {
                        btnReport[0] = reportId;
                        btnReport[1] = CmdGetButtons1;
                        if (!cfgCh.WriteFeature(btnReport))
                            errors.Add("写回 Sinowealth 按键映射失败");
                        else
                            notes.Add($"已将宏「{macroUp.Macro.Name}」烧录并绑定到按钮 {macroUp.TargetButtonSlot + 1}");
                    }
                }
            }
        }

        var refreshed = QueryCapabilities(deviceId);
        return errors.Count == 0
            ? new DeviceTuningResult(true, notes.Count > 0 ? string.Join("，", notes) : "已更新 Sinowealth 配置。", refreshed)
            : new DeviceTuningResult(false, string.Join("；", errors), refreshed);
    }

    private DeviceTuningResult ApplySettings08(
        string deviceId,
        ushort pid,
        Sinowealth08Session session,
        DeviceTuningUpdate update)
    {
        var notes = new List<string>();
        var errors = new List<string>();

        using (session)
        {
            bool isWireless = pid == 0x002F;
            if (isWireless)
                _ = ProbeWirelessOnline(session.Cmd);

            byte[]? cfg = Query08Config(session, CmdGetConfig1, isWireless);
            if (!IsValid08Config(cfg) || cfg == null)
            {
                return new DeviceTuningResult(false, isWireless
                    ? "2.4G 接收器未检测到鼠标在线，无法写入配置。"
                    : "读取 Sinowealth 0x08 当前配置失败，无法安全回写。");
            }

            bool writeCfg = false;
            byte sensorType = cfg[OffSensor];
            int dpiCount = Math.Clamp(cfg[OffDpiCtl] & 0x0F, 1, 8);
            int activeSlot = Math.Clamp(((cfg[OffDpiCtl] >> 4) & 0x0F) - 1, 0, dpiCount - 1);

            if (update.PollingRateHz is { } hz && EncodePollingRate(hz) is { } rateCode)
            {
                cfg[OffRate] = (byte)((cfg[OffRate] & 0xF0) | (rateCode & 0x0F));
                writeCfg = true;
                notes.Add($"回报率 {hz} Hz");
            }

            if (update.DpiStages is { Count: > 0 } stages)
            {
                int count = Math.Clamp(stages.Count, 1, 8);
                int minDpi = GetMinDpi08(sensorType);
                int maxDpi = GetMaxDpiForSensor(sensorType);
                for (int i = 0; i < count; i++)
                {
                    int clamped = Math.Clamp(stages[i].X, minDpi, maxDpi);
                    ushort raw = EncodeDpi08(sensorType, clamped);
                    int at = OffDpi + i * 2;
                    cfg[at] = (byte)(raw & 0xFF);
                    cfg[at + 1] = (byte)(raw >> 8);
                }
                dpiCount = count;
                activeSlot = Math.Clamp(activeSlot, 0, dpiCount - 1);
                cfg[OffDpiCtl] = (byte)((((activeSlot + 1) & 0x0F) << 4) | (dpiCount & 0x0F));
                writeCfg = true;
                notes.Add("DPI 档位已更新");
            }

            if (update.ActiveDpiStage is { } reqStage)
            {
                activeSlot = Math.Clamp(reqStage, 0, dpiCount - 1);
                cfg[OffDpiCtl] = (byte)((((activeSlot + 1) & 0x0F) << 4) | (dpiCount & 0x0F));
                writeCfg = true;
                notes.Add($"DPI 档位 {activeSlot + 1}");
            }

            if (update.Dpi is { } dpi)
            {
                int clamped = Math.Clamp(dpi.X, GetMinDpi08(sensorType), GetMaxDpiForSensor(sensorType));
                ushort rawDpi = EncodeDpi08(sensorType, clamped);
                int at = OffDpi + activeSlot * 2;
                cfg[at] = (byte)(rawDpi & 0xFF);
                cfg[at + 1] = (byte)(rawDpi >> 8);
                writeCfg = true;
                notes.Add($"DPI {clamped}");
            }

            if (update.Lighting is { } lighting)
            {
                ApplyLighting08(cfg, lighting.Mode, lighting.Brightness);
                writeCfg = true;
                notes.Add($"灯效 {lighting.Mode}，亮度 {Math.Clamp(lighting.Brightness, 0, 100)}%");
            }

            if (writeCfg)
            {
                PrepareConfigWriteHeader08(cfg, CmdGetConfig1, isWireless);
                if (isWireless)
                {
                    _ = ProbeWirelessOnline(session.Cmd);
                    Thread.Sleep(30);
                }

                if (!session.Cfg.WriteFeature(cfg))
                {
                    errors.Add("写入 Sinowealth 0x08 DPI/回报率/灯效配置失败");
                }
                else
                {
                    Thread.Sleep(isWireless ? 35 : 15);
                    if (session.Cmd.WriteFeature(BuildCmdPacket(CmdLedCommit)))
                    {
                        Thread.Sleep(20);
                        _ = session.Cmd.ReadFeature(ReportIdCmd);
                    }
                }
            }

            if (update.DebounceMs is { } debMs)
            {
                if (WriteDebounceMs(session.Cmd, debMs))
                    notes.Add($"防抖 {Math.Clamp(debMs, 4, 16)} ms");
                else
                    errors.Add("写入防抖时间失败");
            }

            if (update.UploadMacro is { } macroUp)
            {
                byte macroIdx = (byte)(Math.Clamp(macroUp.MacroSlot, 0, 19) + 1);
                byte[] macroReport = EncodeMacroReport(ReportIdConfigM800, macroIdx, macroUp.Macro);
                if (!session.Cfg.WriteFeature(macroReport))
                {
                    errors.Add("写入 Sinowealth 0x30 硬件宏数据失败");
                }
                else
                {
                    byte[]? btnReport = Query08Config(session, CmdGetButtons1, isWireless);
                    if (btnReport == null || btnReport.Length < ConfigReportSize ||
                        !PatchButtonReportWithMacro(btnReport, macroUp.TargetButtonSlot, macroIdx, macroUp.Macro.LoopMode, macroUp.Macro.RepeatCount))
                    {
                        errors.Add("绑定宏到 Sinowealth 按键报表失败");
                    }
                    else
                    {
                        btnReport[0] = ReportIdConfigM800;
                        btnReport[1] = ResolveCommand08(CmdGetButtons1, isWireless);
                        if (isWireless)
                        {
                            _ = ProbeWirelessOnline(session.Cmd);
                            Thread.Sleep(30);
                        }
                        if (!session.Cfg.WriteFeature(btnReport))
                            errors.Add("写回 Sinowealth 按键映射失败");
                        else
                            notes.Add($"已将宏「{macroUp.Macro.Name}」烧录并绑定到按钮 {macroUp.TargetButtonSlot + 1}");
                    }
                }
            }
        }

        var refreshed = QueryCapabilities(deviceId);
        return errors.Count == 0
            ? new DeviceTuningResult(true, notes.Count > 0 ? string.Join("，", notes) : "已更新 Sinowealth 配置。", refreshed)
            : new DeviceTuningResult(false, string.Join("；", errors), refreshed);
    }

    internal static void ParseConfigCapabilities(ReadOnlySpan<byte> cfg, DeviceTuningCapabilities caps)
    {
        byte sensor = cfg[9];
        int maxDpi = GetMaxDpiForSensor(sensor);
        caps.SupportsDpi = true;
        caps.MinDpi = 100;
        caps.MaxDpi = maxDpi;
        caps.DpiStep = 100;

        byte rateRaw = (byte)(cfg[10] & 0x0F);
        caps.SupportedPollingRates = [.. SupportedPollingRates];
        caps.CurrentPollingRate = DecodePollingRate(rateRaw);

        bool xyIndep = (cfg[10] & 0x80) != 0;
        caps.SupportsIndependentXY = xyIndep;
        int dpiCount = Math.Clamp(cfg[11] & 0x0F, 1, 8);
        int activeSlot = Math.Clamp(((cfg[11] >> 4) & 0x0F) - 1, 0, dpiCount - 1);
        caps.DpiStages.Clear();
        for (int i = 0; i < dpiCount; i++)
        {
            if (xyIndep)
                caps.DpiStages.Add((DecodeDpi(sensor, cfg[13 + i * 2]), DecodeDpi(sensor, cfg[14 + i * 2])));
            else
            {
                int d = DecodeDpi(sensor, cfg[13 + i]);
                caps.DpiStages.Add((d, d));
            }
        }
        caps.ActiveDpiStage = activeSlot;
        caps.CurrentDpiX = caps.DpiStages[activeSlot].X;
        caps.CurrentDpiY = caps.DpiStages[activeSlot].Y;
    }

    internal static int GetMaxDpiForSensor(byte sensorType) => sensorType switch
    {
        0x06 => 12000, // PMW3360
        0x08 => 7200,  // PMW3212
        SensorPmw3325 => 10000, // PMW3325
        0x0E => 10200, // PMW3327
        0x0F => 16000, // PMW3389
        SensorPaw3370 => 19000, // PAW3370
        _ => 12000,
    };

    internal static byte EncodeDpi(byte sensorType, int dpi)
    {
        int raw = Math.Max(1, dpi / 100);
        if (sensorType is 0x06 or 0x0E)
            raw = Math.Max(0, raw - 1);
        return (byte)Math.Clamp(raw, 0, 255);
    }

    internal static int DecodeDpi(byte sensorType, byte raw)
    {
        int units = sensorType is 0x06 or 0x0E ? raw + 1 : raw;
        return Math.Max(100, units * 100);
    }

    internal static byte? EncodePollingRate(int hz) => hz switch
    {
        125 => 0x01,
        250 => 0x02,
        500 => 0x03,
        1000 => 0x04,
        _ => null,
    };

    internal static int DecodePollingRate(byte raw) => raw switch
    {
        0x01 => 125,
        0x02 => 250,
        0x03 => 500,
        _ => 1000,
    };

    internal static void ParseConfigCapabilities08(ReadOnlySpan<byte> cfg, DeviceTuningCapabilities caps)
    {
        if (cfg.Length < OffLedColor + 3)
            return;

        byte sensor = cfg[OffSensor];
        caps.SupportsDpi = true;
        caps.MinDpi = GetMinDpi08(sensor);
        caps.MaxDpi = GetMaxDpiForSensor(sensor);
        caps.DpiStep = sensor == SensorPaw3370 ? 50 : 100;

        caps.SupportedPollingRates = [.. SupportedPollingRates];
        caps.CurrentPollingRate = DecodePollingRate((byte)(cfg[OffRate] & 0x0F));
        caps.SupportsIndependentXY = false;
        caps.SupportsDpiStagesWrite = true;

        int dpiCount = Math.Clamp(cfg[OffDpiCtl] & 0x0F, 1, 8);
        int activeSlot = Math.Clamp(((cfg[OffDpiCtl] >> 4) & 0x0F) - 1, 0, dpiCount - 1);
        caps.DpiStages.Clear();
        for (int i = 0; i < dpiCount; i++)
        {
            int at = OffDpi + i * 2;
            if (at + 1 >= cfg.Length)
                break;
            ushort raw = (ushort)(cfg[at] | (cfg[at + 1] << 8));
            int dpi = DecodeDpi08(sensor, raw);
            caps.DpiStages.Add((dpi, dpi));
        }

        caps.ActiveDpiStage = Math.Min(activeSlot, Math.Max(0, caps.DpiStages.Count - 1));
        if (caps.DpiStages.Count > 0)
        {
            caps.CurrentDpiX = caps.DpiStages[caps.ActiveDpiStage].X;
            caps.CurrentDpiY = caps.DpiStages[caps.ActiveDpiStage].Y;
        }

        caps.SupportsLighting = true;
        caps.MaxLightingBrightness = 100;
        caps.CurrentLightingBrightness = cfg[OffLedBrightness];
        caps.CurrentLightingMode = cfg[OffLedEffect];
        caps.SupportedLightingModes = [.. LightingModes08];
    }

    internal static void ApplyLighting08(Span<byte> cfg, int mode, int brightness)
    {
        if (cfg.Length < OffLedColor + 3)
            return;
        cfg[OffLedEffect] = (byte)mode;
        cfg[OffLedBrightness] = (byte)Math.Clamp(brightness, 0, 100);
    }

    internal static int DecodeDpi08(byte sensorType, ushort raw) => sensorType switch
    {
        SensorPaw3370 => (raw + 1) * 50,
        SensorPmw3325 => raw <= 50 ? raw * 100 : (raw - 39) * 500,
        _ => Math.Max(100, raw * 100),
    };

    internal static ushort EncodeDpi08(byte sensorType, int dpi)
    {
        switch (sensorType)
        {
            case SensorPaw3370:
                return (ushort)Math.Clamp(dpi / 50 - 1, 0, 379);
            case SensorPmw3325:
                int value = Math.Clamp(dpi, 100, 10000);
                int raw = value <= 5000 ? value / 100 : value / 500 + 39;
                return (ushort)Math.Clamp(raw, 1, 59);
            default:
                return (ushort)Math.Clamp(dpi / 100, 0, ushort.MaxValue);
        }
    }

    internal static int GetMinDpi08(byte sensorType) => sensorType == SensorPaw3370 ? 50 : 100;

    internal static byte OffsetCommand08(byte cmd) => (byte)(cmd + ConfigCmdOffset08);

    internal static byte ResolveCommand08(byte cmd, bool isWireless)
        => isWireless ? OffsetCommand08(cmd) : cmd;

    internal static void PrepareConfigWriteHeader08(Span<byte> cfg, byte cmd, bool isWireless)
    {
        if (cfg.Length < 4)
            return;
        cfg[0] = ReportIdConfigM800;
        cfg[1] = ResolveCommand08(cmd, isWireless);
        cfg[3] = (byte)(ConfigSize08 - ConfigWriteOffset);
    }

    internal static bool TryParseDebounce05(ReadOnlySpan<byte> resp, out int ms)
    {
        ms = 0;
        if (resp.Length < 3 || resp[0] != ReportIdCmd || resp[1] != CmdDebounce)
            return false;
        if (resp[2] is < 2 or > 8)
            return false;
        ms = resp[2] * 2;
        return true;
    }

    internal static bool FirmwareMentions1688(ReadOnlySpan<byte> resp)
        => !resp.IsEmpty && Encoding.ASCII.GetString(resp).Contains("1688", StringComparison.Ordinal);

    /// <summary>按 `struct sinowealth_macro_report` 构建 520B 宏写入数据包（Report ID + Cmd 0x30 + 0x02 + 事件组）。</summary>
    internal static byte[] EncodeMacroReport(byte reportId, byte macroIndex, OnboardMacroDefinition macro)
    {
        var report = new byte[ConfigReportSize];
        report[0] = reportId;
        report[1] = CmdMacro;
        report[2] = 0x02; // unknown1 = 0x2 when writing
        report[8] = macroIndex;

        int eventCount = 0;
        foreach (var step in macro.Steps)
        {
            if (step.KeyCode == 0)
            {
                if (step.DelayMs > 0 && eventCount > 0)
                    report[11 + (eventCount - 1) * 3 + 1] = (byte)Math.Clamp(step.DelayMs, 1, 255);
                continue;
            }

            if (eventCount >= MaxMacroEvents)
                break;

            byte cmd;
            byte payload;
            if (step.KeyCode is >= HidKeyCatalog.MouseLeftCode and <= HidKeyCatalog.MouseMiddleCode)
            {
                cmd = step.IsPress ? (byte)0x10 : (byte)0x90;
                payload = (byte)(1 << (step.KeyCode - HidKeyCatalog.MouseLeftCode));
            }
            else if (step.KeyCode is >= 0x04 and < 0xF0)
            {
                cmd = step.IsPress ? (byte)0x50 : (byte)0xD0;
                payload = step.KeyCode;
            }
            else
            {
                continue;
            }

            int off = 11 + eventCount * 3;
            report[off] = cmd;
            report[off + 1] = (byte)Math.Clamp(step.DelayMs > 0 ? step.DelayMs : 1, 1, 255);
            report[off + 2] = payload;
            eventCount++;
        }

        report[10] = (byte)eventCount;
        return report;
    }

    internal static bool PatchButtonReportWithMacro(
        byte[] buttonReport,
        int buttonIndex,
        byte macroIndex,
        MacroLoopMode loopMode,
        int repeatCount)
    {
        if (buttonReport.Length < ConfigReportSize || (uint)buttonIndex >= 20)
            return false;

        buttonReport[3] = ButtonReportPayloadSize - ConfigWriteOffset;
        int at = 8 + buttonIndex * 4;
        buttonReport[at] = 0x70; // SINOWEALTH_BUTTON_TYPE_MACRO
        buttonReport[at + 1] = macroIndex;
        (buttonReport[at + 2], buttonReport[at + 3]) = loopMode switch
        {
            MacroLoopMode.WhileHeld => ((byte)0x04, (byte)0x00),
            MacroLoopMode.ToggleUntilKey => ((byte)0x02, (byte)0x00),
            MacroLoopMode.PlayOnce => ((byte)0x01, (byte)0x01),
            _ => ((byte)0x01, (byte)Math.Clamp(repeatCount, 1, 255)),
        };
        return true;
    }

    private static byte[] BuildCmdPacket(byte cmd)
        => [ReportIdCmd, cmd, 0, 0, 0, 0, 0, 0];

    private static HidDevice? FindCommandDevice(ushort pid)
        => HidSafe.EnumerateDevices(VendorId, pid)
            .Where(d => HidSafe.MaxFeatureLen(d) >= 8)
            .FirstOrDefault(d => HidReportInspector.GetReportIds(d).FeatureIds.Contains(ReportIdCmd));

    private static HidChannel? OpenCommandChannel(ushort pid)
    {
        var dev = FindCommandDevice(pid);
        return dev == null ? null : HidChannel.TryOpen(dev);
    }

    private static byte[]? QueryFirmware(HidChannel cmd)
    {
        if (!cmd.WriteFeature(BuildCmdPacket(CmdFirmwareVersion)))
            return null;
        Thread.Sleep(30);
        return cmd.ReadFeature(ReportIdCmd);
    }

    internal static bool IsWirelessOnlineResponse(ReadOnlySpan<byte> rep)
        => rep.Length >= 4 && rep[0] == ReportIdCmd && (rep[2] == 0x01 || rep[3] == 0x01);

    internal static bool IsWirelessActiveLinkResponse(ReadOnlySpan<byte> rep)
        => rep.Length >= 3 && rep[0] == ReportIdCmd && rep[1] == CmdWirelessActivate && rep[2] == 0x01;

    internal static bool TryParseBattery05(ReadOnlySpan<byte> resp, out int percent)
    {
        percent = 0;
        if (resp.Length < 4 || resp[0] != ReportIdCmd || resp[1] != CmdLedCommit || resp[2] != 0x11 || resp[3] > 100)
            return false;
        percent = resp[3];
        return true;
    }

    private static byte[]? QueryWirelessLinkReport(HidChannel cmd)
    {
        if (!cmd.WriteFeature(BuildCmdPacket(CmdWirelessActivate)))
            return null;
        Thread.Sleep(30);
        return cmd.ReadFeature(ReportIdCmd);
    }

    private static bool ProbeWirelessOnline(HidChannel cmd)
    {
        var rep = QueryWirelessLinkReport(cmd);
        return rep != null && IsWirelessOnlineResponse(rep);
    }

    private static int? QueryWirelessBattery(HidChannel cmd)
    {
        if (!cmd.WriteFeature(BuildCmdPacket(CmdLedCommit)))
            return null;
        Thread.Sleep(80);
        var resp = cmd.ReadFeature(ReportIdCmd);
        return resp != null && TryParseBattery05(resp, out int pct) ? pct : null;
    }

    private static bool IsValid08Config(byte[]? cfg)
        => cfg is { Length: >= ConfigReportSize }
        && cfg[0] == ReportIdConfigM800
        && cfg[OffSensor] != 0;

    private static (Sinowealth08Session Session, ushort EffectivePid)? OpenM800SessionWithFallback(ushort pid)
    {
        var primary = OpenM800Session(pid);
        if (primary != null)
            return (primary, pid);

        if (pid is 0x002E or 0x002F)
        {
            ushort alt = pid == 0x002E ? (ushort)0x002F : (ushort)0x002E;
            var fallback = OpenM800Session(alt);
            if (fallback != null)
                return (fallback, alt);
        }

        return null;
    }

    private static Sinowealth08Session? OpenM800Session(ushort pid)
    {
        HidDevice? cmdDev = null;
        HidDevice? cfgDev = null;
        foreach (var dev in HidSafe.EnumerateDevices(VendorId, pid))
        {
            var ids = HidReportInspector.GetReportIds(dev);
            int featureLen = HidSafe.MaxFeatureLen(dev);
            if (cmdDev == null && featureLen >= 8 && ids.FeatureIds.Contains(ReportIdCmd))
                cmdDev = dev;
            if (cfgDev == null && featureLen >= ConfigReportSize && ids.FeatureIds.Contains(ReportIdConfigM800))
                cfgDev = dev;
            if (cmdDev != null && cfgDev != null)
                break;
        }

        if (cmdDev == null || cfgDev == null)
            return null;

        var cmd = HidChannel.TryOpen(cmdDev);
        if (cmd == null)
            return null;
        if (string.Equals(cmdDev.DevicePath, cfgDev.DevicePath, StringComparison.OrdinalIgnoreCase))
            return new Sinowealth08Session(cmd, cmd, shared: true);

        var cfg = HidChannel.TryOpen(cfgDev);
        if (cfg == null)
        {
            cmd.Dispose();
            return null;
        }
        return new Sinowealth08Session(cmd, cfg, shared: false);
    }

    private static byte[]? Query08Config(Sinowealth08Session session, byte cmd, bool isWireless)
    {
        byte wireCmd = cmd is CmdGetConfig1 or CmdGetButtons1 ? ResolveCommand08(cmd, isWireless) : cmd;
        if (!session.Cmd.WriteFeature(BuildCmdPacket(wireCmd)))
            return null;
        Thread.Sleep(isWireless ? 30 : 15);
        return session.Cfg.ReadFeature(ReportIdConfigM800);
    }

    private sealed class Sinowealth08Session : IDisposable
    {
        private readonly bool _shared;

        public Sinowealth08Session(HidChannel cmd, HidChannel cfg, bool shared)
        {
            Cmd = cmd;
            Cfg = cfg;
            _shared = shared;
        }

        public HidChannel Cmd { get; }
        public HidChannel Cfg { get; }

        public void Dispose()
        {
            Cfg.Dispose();
            if (!_shared && !ReferenceEquals(Cmd, Cfg))
                Cmd.Dispose();
        }
    }

    private static (HidChannel? Channel, bool IsLong) OpenConfigChannel(ushort pid)
    {
        var candidates = HidSafe.EnumerateDevices(VendorId, pid)
            .OrderByDescending(d => HidSafe.MaxFeatureLen(d));
        foreach (var dev in candidates)
        {
            int flen = HidSafe.MaxFeatureLen(dev);
            if (flen < ConfigReportSize) continue;
            var ch = HidChannel.TryOpen(dev);
            if (ch == null) continue;
            // Probe REPORT_ID_CONFIG (0x04) vs REPORT_ID_CONFIG_LONG (0x06) via FirmwareVersion query
            if (ProbeHasConfigReport(ch, ReportIdConfig))
                return (ch, false);
            if (ProbeHasConfigReport(ch, ReportIdConfigLong))
                return (ch, true);
            ch.Dispose();
        }
        return (null, false);
    }

    private static bool ProbeHasConfigReport(HidChannel ch, byte reportId)
    {
        var req = new byte[ConfigReportSize];
        req[0] = reportId;
        req[1] = CmdGetConfig1;
        if (!ch.WriteFeature(req)) return false;
        Thread.Sleep(10);
        var resp = ch.ReadFeature(reportId);
        return resp is { Length: >= 16 } && resp[0] == reportId;
    }

    private static byte[]? QueryConfig(HidChannel ch, byte reportId, byte cmd)
    {
        var req = new byte[ConfigReportSize];
        req[0] = reportId;
        req[1] = cmd;
        if (!ch.WriteFeature(req)) return null;
        Thread.Sleep(15);
        return ch.ReadFeature(reportId);
    }

    private static bool TryReadDebounceMs(ushort pid, out int ms)
    {
        ms = 0;
        var dev = FindCommandDevice(pid);
        if (dev == null) return false;
        using var ch = HidChannel.TryOpen(dev);
        return ch != null && TryReadDebounceMs(ch, out ms);
    }

    private static bool TryReadDebounceMs(HidChannel ch, out int ms)
    {
        ms = 0;
        if (!ch.WriteFeature(BuildCmdPacket(CmdDebounce))) return false;
        Thread.Sleep(15);
        var resp = ch.ReadFeature(ReportIdCmd);
        return resp != null && TryParseDebounce05(resp, out ms);
    }

    private static bool WriteDebounceMs(ushort pid, int debounceMs)
    {
        var dev = FindCommandDevice(pid);
        if (dev == null) return false;
        using var ch = HidChannel.TryOpen(dev);
        return ch != null && WriteDebounceMs(ch, debounceMs);
    }

    private static bool WriteDebounceMs(HidChannel ch, int debounceMs)
    {
        byte half = (byte)(Math.Clamp(debounceMs, 4, 16) / 2);
        var req = BuildCmdPacket(CmdDebounce);
        req[2] = half;
        return ch.WriteFeature(req);
    }
}
