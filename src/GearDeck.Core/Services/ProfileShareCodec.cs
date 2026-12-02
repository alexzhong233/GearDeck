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
}

public sealed class ShareEnvelope
{
    public int SchemaVersion { get; set; } = 1;
    public SharePayloadKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string? JsonPayload { get; set; }
}

/// <summary>
/// 跨设备配置分享码编解码器：将鼠标硬件预设、磁轴 RT 方案或灵敏度配置压缩编码为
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
