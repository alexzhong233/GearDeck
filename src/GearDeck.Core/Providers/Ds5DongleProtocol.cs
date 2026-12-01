using System.Buffers.Binary;
using System.Text;

namespace GearDeck.Core.Providers;

/// <summary>DS5Dongle 固件、连接状态与硬件配置 Feature Report 协议。</summary>
internal static class Ds5DongleProtocol
{
    internal const int ReportLength = 128;

    internal sealed record DongleStatus(int Rssi, byte AudioFlags)
    {
        internal bool ControllerConnected => Rssi is >= -127 and <= 0;
    }

    internal sealed record DongleConfig(
        byte ConfigVersion,
        float HapticsGain,
        byte SpeakerGain,
        byte InactiveMinutes,
        bool DisablePicoLed,
        byte PollingRateMode,
        byte ControllerMode);

    internal static string? ParseFirmware(ReadOnlySpan<byte> report)
    {
        if (report.Length < 2 || report[0] != 0xF8) return null;

        var payload = report[1..];
        int length = payload.IndexOf((byte)0);
        if (length < 0) length = payload.Length;
        while (length > 0 && payload[length - 1] is (byte)' ' or (byte)'\t') length--;
        if (length == 0 || payload[..length].ContainsAnyExceptInRange((byte)0x20, (byte)0x7E))
            return null;

        return Encoding.ASCII.GetString(payload[..length]);
    }

    internal static DongleStatus? ParseStatus(ReadOnlySpan<byte> report)
    {
        if (report.Length < 3 || report[0] != 0xF9) return null;
        return new DongleStatus((sbyte)report[1], report[2]);
    }

    internal static DongleConfig? ParseConfig(ReadOnlySpan<byte> report)
    {
        if (report.Length < 14 || report[0] != 0xF7) return null;
        float gain = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(report.Slice(2, 4)));
        return new DongleConfig(
            report[1], gain, report[8], report[9], report[10] != 0, report[11], report[13]);
    }

    internal static byte[] BuildUpdateConfigReport(
        byte[] f7Raw,
        float? hapticsGain = null,
        int? speakerGain = null,
        int? inactiveMinutes = null,
        bool? disablePicoLed = null,
        int? pollingRateMode = null,
        int? controllerMode = null)
    {
        ArgumentNullException.ThrowIfNull(f7Raw);
        if (f7Raw.Length < 64 || f7Raw[0] != 0xF7)
            throw new ArgumentException("A complete 0xF7 configuration report is required.", nameof(f7Raw));

        var body = f7Raw.AsSpan(1, 63).ToArray();
        if (hapticsGain is { } gain)
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1, 4), BitConverter.SingleToInt32Bits(gain));
        if (speakerGain is { } speaker) body[7] = checked((byte)speaker);
        if (inactiveMinutes is { } inactive) body[8] = checked((byte)inactive);
        if (disablePicoLed is { } disabled) body[9] = (byte)(disabled ? 1 : 0);
        if (pollingRateMode is { } polling) body[10] = checked((byte)polling);
        if (controllerMode is { } controller) body[12] = checked((byte)controller);

        var report = new byte[ReportLength];
        report[0] = 0xF6;
        report[1] = 0x01;
        body.AsSpan(0, 62).CopyTo(report.AsSpan(2));
        return report;
    }

    internal static byte[] BuildSaveFlashReport()
    {
        var report = new byte[ReportLength];
        report[0] = 0xF6;
        report[1] = 0x02;
        return report;
    }
}
