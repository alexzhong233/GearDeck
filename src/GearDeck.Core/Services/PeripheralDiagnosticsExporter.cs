using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using GearDeck.Core.Hid;
using GearDeck.Core.Models;

namespace GearDeck.Core.Services;

/// <summary>
/// 生成不含用户本机路径、用户名、主机名与敏感序列号的一键脱敏诊断报告（Markdown），
/// 方便用户直接提交 Issue 请求适配新外设或排查 HID 通道问题。
/// </summary>
public static class PeripheralDiagnosticsExporter
{
    public static string BuildSanitizedMarkdown(
        string appVersion,
        IReadOnlyList<PeripheralDevice> devices,
        IReadOnlyList<UnknownHidFingerprint> unknownHid,
        IReadOnlyList<string>? recentDiagLines = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# GearDeck Hardware Compatibility Report (v{appVersion})");
        sb.AppendLine();
        sb.AppendLine($"- **Generated (UTC)**: `{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}Z`");
        sb.AppendLine($"- **OS**: `{SanitizeText(RuntimeInformation.OSDescription)}` ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"- **Framework**: `{RuntimeInformation.FrameworkDescription}`");
        sb.AppendLine();

        sb.AppendLine($"## 1. Recognized Devices ({devices.Count})");
        if (devices.Count == 0)
        {
            sb.AppendLine("- (none)");
        }
        else
        {
            sb.AppendLine("| Kind | Provider | Device Name | VID:PID | Transport | Battery | Sleeping |");
            sb.AppendLine("| :--- | :--- | :--- | :--- | :--- | :--- | :--- |");
            foreach (var d in devices)
            {
                string vidPid = d.VendorId is > 0 && d.ProductId is > 0
                    ? $"{d.VendorId:X4}:{d.ProductId:X4}"
                    : "-";
                string bat = d.BatteryPercent is { } p ? $"{p}%" : "--";
                sb.AppendLine($"| {d.Kind} | {SanitizeText(d.Provider)} | {SanitizeText(d.Name)} | `{vidPid}` | {SanitizeText(d.Transport)} | {bat} | {(d.IsSleeping ? "Yes" : "No")} |");
            }
        }
        sb.AppendLine();

        sb.AppendLine($"## 2. Unclaimed HID Vendor Interfaces ({unknownHid.Count})");
        if (unknownHid.Count == 0)
        {
            sb.AppendLine("- (none)");
        }
        else
        {
            sb.AppendLine("| VID:PID | Manufacturer | Product | UsagePages | MaxIn | MaxOut | MaxFeat | Ifaces |");
            sb.AppendLine("| :--- | :--- | :--- | :--- | :---: | :---: | :---: | :---: |");
            foreach (var u in unknownHid)
            {
                string pages = u.UsagePages.Length > 0 ? string.Join(", ", u.UsagePages) : "-";
                sb.AppendLine($"| `{u.VidHex}:{u.PidHex}` | {SanitizeText(u.Manufacturer)} | {SanitizeText(u.ProductName)} | `{pages}` | {u.MaxInput} | {u.MaxOutput} | {u.MaxFeature} | {u.InterfaceCount} |");
            }
        }

        if (recentDiagLines is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## 3. Sanitized Diagnostic Excerpt");
            sb.AppendLine("```text");
            foreach (string line in recentDiagLines.TakeLast(40))
                sb.AppendLine(SanitizeText(line));
            sb.AppendLine("```");
        }

        return sb.ToString();
    }

    public static string SanitizeText(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "";

        string s = raw;
        // Strip macOS / Linux home paths
        s = Regex.Replace(s, "/" + "(?:Users|home)/[^/\\s\"'`]+", "/<USER>", RegexOptions.IgnoreCase);
        // Strip Windows profile paths
        s = Regex.Replace(s, @"[A-Za-z]:\\Users\\[^\\\s""'`]+", @"<DRIVE>:\Users\<USER>", RegexOptions.IgnoreCase);
        // Escape Markdown table pipes
        s = s.Replace("|", "/").Replace("\r", " ").Replace("\n", " ");
        return s.Trim();
    }
}
