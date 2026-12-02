using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GearDeck.Core.Models;

namespace GearDeck.Core.Services;

public enum SharePayloadKind
{
    MousePreset = 1,
    MagneticProfile = 2,
    SensitivityConfig = 3,
    UniversalDeviceProfile = 4,
}

public sealed class ShareEnvelope
{
    public int SchemaVersion { get; set; } = 1;
    public SharePayloadKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string? JsonPayload { get; set; }
}

/// <summary>
/// 全品类外设通用配置快照（鼠标 / 键盘 / 耳机 / 手柄均可导入导出，跨型号安全过滤不支持的参数）。
/// </summary>
public sealed class UniversalDeviceProfileSnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public string ProfileName { get; set; } = "我的外设配置";
    public DeviceKind Kind { get; set; }
    public string DeviceName { get; set; } = "";
    public string Provider { get; set; } = "";
    public DateTimeOffset ExportedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public MouseHardwarePreset? HardwarePreset { get; set; }
    public MagneticRtProfile? MagneticProfile { get; set; }

    public int? OnboardProfileSlot { get; set; }
    public int? LowBatteryWarningPercent { get; set; }

    public bool? SidetoneEnabled { get; set; }
    public int? SidetoneLevel { get; set; }
    public int? AncMode { get; set; }
    public bool? VoicePromptEnabled { get; set; }
    public bool? EqualizerEnabled { get; set; }
    public int? EqPreset { get; set; }

    public int? LightingMode { get; set; }
    public int? LightingBrightness { get; set; }

    public Dictionary<string, bool>? FeatureToggles { get; set; }
    public Dictionary<string, int>? FeatureChoices { get; set; }

    public bool? AutoPowerSaveEnabled { get; set; }
    public int? PowerSavePollingHz { get; set; }
    public bool? DimLightingOnLowBattery { get; set; }

    public static UniversalDeviceProfileSnapshot CaptureFrom(
        string profileName,
        PeripheralDevice? device,
        DeviceTuningCapabilities? caps,
        MagneticRtProfile? magneticProfile = null,
        bool? autoPowerSaveEnabled = null,
        int? powerSavePollingHz = null,
        bool? dimLightingOnLowBattery = null)
    {
        var snap = new UniversalDeviceProfileSnapshot
        {
            ProfileName = string.IsNullOrWhiteSpace(profileName) ? (device?.Name ?? "我的外设配置") : profileName.Trim(),
            Kind = device?.Kind ?? DeviceKind.Mouse,
            DeviceName = device?.Name ?? "",
            Provider = device?.Provider ?? "",
            ExportedAtUtc = DateTimeOffset.UtcNow,
            MagneticProfile = magneticProfile?.Clone(),
            AutoPowerSaveEnabled = autoPowerSaveEnabled,
            PowerSavePollingHz = powerSavePollingHz,
            DimLightingOnLowBattery = dimLightingOnLowBattery,
        };

        if (caps != null)
        {
            snap.HardwarePreset = MouseHardwarePreset.CaptureFrom(snap.ProfileName, caps.DeviceId, snap.DeviceName, caps);
            if (caps.OnboardProfileCount > 0)
                snap.OnboardProfileSlot = caps.ActiveOnboardProfile;
            if (caps.SupportsLowBatteryWarning)
                snap.LowBatteryWarningPercent = caps.CurrentLowBatteryWarningPercent;
            if (caps.SupportsSidetone)
            {
                snap.SidetoneEnabled = caps.SidetoneEnabled;
                snap.SidetoneLevel = caps.CurrentSidetoneLevel;
            }
            if (caps.SupportsAncMode)
                snap.AncMode = caps.CurrentAncMode;
            if (caps.SupportsVoicePrompt)
                snap.VoicePromptEnabled = caps.VoicePromptEnabled;
            if (caps.SupportsEqualizer)
            {
                snap.EqualizerEnabled = caps.EqualizerEnabled;
                snap.EqPreset = caps.CurrentEqPreset;
            }
            if (caps.SupportsLighting)
            {
                snap.LightingMode = caps.CurrentLightingMode;
                snap.LightingBrightness = caps.CurrentLightingBrightness;
            }
            if (caps.FeatureToggles.Count > 0)
            {
                snap.FeatureToggles = caps.FeatureToggles.ToDictionary(t => t.Key, t => t.Enabled, StringComparer.OrdinalIgnoreCase);
            }
            if (caps.ChoiceGroups.Count > 0)
            {
                snap.FeatureChoices = caps.ChoiceGroups.ToDictionary(c => c.Key, c => c.CurrentCode, StringComparer.OrdinalIgnoreCase);
            }
        }

        return snap;
    }

    /// <summary>生成可安全写入目标设备的参数更新对象（仅写入目标设备支持的字段）。</summary>
    public DeviceTuningUpdate? ToTuningUpdate(DeviceTuningCapabilities? targetCaps)
    {
        var update = HardwarePreset?.ToUpdate() ?? new DeviceTuningUpdate();

        if (targetCaps == null)
            return update;

        if (!targetCaps.SupportsDpi)
        {
            update.Dpi = null;
            update.DpiStages = null;
            update.ActiveDpiStage = null;
        }
        if (targetCaps.SupportedPollingRates.Count == 0)
            update.PollingRateHz = null;
        else if (update.PollingRateHz is { } hz && !targetCaps.SupportedPollingRates.Contains(hz))
            update.PollingRateHz = targetCaps.SupportedPollingRates.OrderBy(r => Math.Abs(r - hz)).First();

        if (targetCaps.SupportedPerformanceModes.Count == 0)
            update.PerformanceMode = null;
        if (targetCaps.SupportedLodOptions.Count == 0)
            update.LodCode = null;
        if (!targetCaps.SupportsAsymmetricLod)
            update.AsymmetricLod = null;
        if (!targetCaps.SupportsMotionSync)
            update.MotionSync = null;
        if (!targetCaps.SupportsAngleSnapping)
            update.AngleSnapping = null;
        if (!targetCaps.SupportsRippleControl)
            update.RippleControl = null;
        if (!targetCaps.SupportsLongRangeMode)
            update.LongRangeMode = null;
        if (!targetCaps.SupportsAngleTuning)
            update.AngleTuningDeg = null;
        if (!targetCaps.SupportsDebounce)
            update.DebounceMs = null;
        if (!targetCaps.SupportsSleepTimeout)
            update.SleepSeconds = null;
        if (!targetCaps.SupportsAnalogSwitchTuning)
            update.AnalogSwitches = null;

        if (targetCaps.OnboardProfileCount > 0 && OnboardProfileSlot is { } slot && slot >= 0 && slot < targetCaps.OnboardProfileCount)
            update.ActiveOnboardProfile = slot;
        if (targetCaps.SupportsLowBatteryWarning && LowBatteryWarningPercent is { } lb)
            update.LowBatteryWarningPercent = lb;
        if (targetCaps.SupportsSidetone && SidetoneEnabled is { } stEn)
            update.Sidetone = (stEn, SidetoneLevel ?? targetCaps.CurrentSidetoneLevel);
        if (targetCaps.SupportsAncMode && AncMode is { } anc)
            update.AncMode = anc;
        if (targetCaps.SupportsVoicePrompt && VoicePromptEnabled is { } vp)
            update.VoicePromptEnabled = vp;
        if (targetCaps.SupportsEqualizer && EqualizerEnabled is { } eqEn)
            update.Equalizer = (eqEn, EqPreset ?? targetCaps.CurrentEqPreset);
        if (targetCaps.SupportsLighting && LightingBrightness is { } bright)
            update.Lighting = (LightingMode ?? targetCaps.CurrentLightingMode, Math.Clamp(bright, 0, Math.Max(1, targetCaps.MaxLightingBrightness)));

        return update;
    }
}

/// <summary>
/// 跨设备配置分享码编解码器：将全品类设备配置、鼠标预设、磁轴 RT 方案或灵敏度配置压缩编码为
/// `GD1:...` 短分享串（GZip + Base64Url），便于玩家社群分享或跨机迁移。
/// </summary>
public static class ProfileShareCodec
{
    public const string Prefix = "GD1:";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string EncodeMousePreset(MouseHardwarePreset preset)
        => EncodeObject(SharePayloadKind.MousePreset, preset.Name, preset);

    public static string EncodeMagneticProfile(MagneticRtProfile profile)
        => EncodeObject(SharePayloadKind.MagneticProfile, profile.Name, profile);

    public static string EncodeUniversalDeviceProfile(UniversalDeviceProfileSnapshot snapshot)
        => EncodeObject(SharePayloadKind.UniversalDeviceProfile, snapshot.ProfileName, snapshot);

    public static string EncodeSensitivityJson(string title, string sensitivityJson)
        => EncodeRaw(new ShareEnvelope
        {
            SchemaVersion = 1,
            Kind = SharePayloadKind.SensitivityConfig,
            Title = title,
            JsonPayload = sensitivityJson,
        });

    public static bool TryDecode(
        string? shareCode,
        out ShareEnvelope? envelope,
        out string? error)
    {
        envelope = null;
        error = null;
        if (string.IsNullOrWhiteSpace(shareCode))
        {
            error = "分享码不能为空。";
            return false;
        }

        string trimmed = shareCode.Trim();
        if (!trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"无效的分享码格式（应以 {Prefix} 开头）。";
            return false;
        }

        string b64Url = trimmed[Prefix.Length..].Trim();
        if (b64Url.Length == 0)
        {
            error = "分享码内容为空。";
            return false;
        }

        try
        {
            byte[] compressed = FromBase64Url(b64Url);
            using var input = new MemoryStream(compressed);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            string json = Encoding.UTF8.GetString(output.ToArray());
            var decoded = JsonSerializer.Deserialize<ShareEnvelope>(json, JsonOpts);
            if (decoded == null || string.IsNullOrWhiteSpace(decoded.JsonPayload))
            {
                error = "分享码载荷缺失或已损坏。";
                return false;
            }
            envelope = decoded;
            return true;
        }
        catch (Exception ex)
        {
            error = $"解析分享码失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryDecodeMousePreset(string? shareCode, out MouseHardwarePreset? preset, out string? error)
    {
        preset = null;
        if (!TryDecode(shareCode, out var env, out error) || env == null)
            return false;
        if (env.Kind != SharePayloadKind.MousePreset)
        {
            error = "该分享码不是鼠标硬件预设。";
            return false;
        }
        try
        {
            preset = JsonSerializer.Deserialize<MouseHardwarePreset>(env.JsonPayload!, JsonOpts);
            if (preset == null)
            {
                error = "鼠标预设数据为空。";
                return false;
            }
            preset.Id = Guid.NewGuid().ToString("N")[..10];
            return true;
        }
        catch (Exception ex)
        {
            error = $"反序列化鼠标预设失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryDecodeMagneticProfile(string? shareCode, out MagneticRtProfile? profile, out string? error)
    {
        profile = null;
        if (!TryDecode(shareCode, out var env, out error) || env == null)
            return false;
        if (env.Kind != SharePayloadKind.MagneticProfile)
        {
            error = "该分享码不是磁轴 RT 方案。";
            return false;
        }
        try
        {
            profile = JsonSerializer.Deserialize<MagneticRtProfile>(env.JsonPayload!, JsonOpts);
            if (profile == null)
            {
                error = "磁轴方案数据为空。";
                return false;
            }
            profile.Id = Guid.NewGuid().ToString("N")[..10];
            return true;
        }
        catch (Exception ex)
        {
            error = $"反序列化磁轴方案失败：{ex.Message}";
            return false;
        }
    }

    public static bool TryDecodeUniversalDeviceProfile(
        string? shareCode,
        out UniversalDeviceProfileSnapshot? snapshot,
        out string? error)
    {
        snapshot = null;
        if (!TryDecode(shareCode, out var env, out error) || env == null)
            return false;

        try
        {
            switch (env.Kind)
            {
                case SharePayloadKind.UniversalDeviceProfile:
                    snapshot = JsonSerializer.Deserialize<UniversalDeviceProfileSnapshot>(env.JsonPayload!, JsonOpts);
                    break;
                case SharePayloadKind.MousePreset:
                {
                    var preset = JsonSerializer.Deserialize<MouseHardwarePreset>(env.JsonPayload!, JsonOpts);
                    if (preset != null)
                    {
                        preset.Id = Guid.NewGuid().ToString("N")[..10];
                        snapshot = new UniversalDeviceProfileSnapshot
                        {
                            ProfileName = preset.Name,
                            Kind = DeviceKind.Mouse,
                            DeviceName = preset.SourceDeviceName,
                            HardwarePreset = preset,
                        };
                    }
                    break;
                }
                case SharePayloadKind.MagneticProfile:
                {
                    var mag = JsonSerializer.Deserialize<MagneticRtProfile>(env.JsonPayload!, JsonOpts);
                    if (mag != null)
                    {
                        mag.Id = Guid.NewGuid().ToString("N")[..10];
                        snapshot = new UniversalDeviceProfileSnapshot
                        {
                            ProfileName = mag.Name,
                            Kind = DeviceKind.Keyboard,
                            MagneticProfile = mag,
                        };
                    }
                    break;
                }
                default:
                    error = "该分享码不是外设设备配置。";
                    return false;
            }

            if (snapshot == null)
            {
                error = "设备配置内容为空。";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"反序列化设备配置失败：{ex.Message}";
            return false;
        }
    }

    private static string EncodeObject<T>(SharePayloadKind kind, string title, T payload)
        => EncodeRaw(new ShareEnvelope
        {
            SchemaVersion = 1,
            Kind = kind,
            Title = title,
            JsonPayload = JsonSerializer.Serialize(payload, JsonOpts),
        });

    private static string EncodeRaw(ShareEnvelope envelope)
    {
        byte[] raw = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, JsonOpts));
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(raw, 0, raw.Length);
        return Prefix + ToBase64Url(ms.ToArray());
    }

    private static string ToBase64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');
        int mod = padded.Length % 4;
        if (mod > 0)
            padded += new string('=', 4 - mod);
        return Convert.FromBase64String(padded);
    }
}
