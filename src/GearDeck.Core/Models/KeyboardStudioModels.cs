using System.Globalization;
using System.Text.RegularExpressions;
using GearDeck.Core.Providers;

namespace GearDeck.Core.Models;

public enum KeyboardKeyZone
{
    FunctionRow,
    NumberRow,
    MainAlpha,
    Modifiers,
    Navigation,
    Numpad,
    Wasd,
}

public sealed record KeyboardKeyDef(
    string Id,
    string Label,
    string? SubLabel,
    int Row,
    double X,
    double Y,
    double Width,
    double Height,
    KeyboardKeyZone Zone,
    byte HidUsage,
    int? MatrixIndex = null);

public sealed record KeyboardLayoutDescriptor(
    string LayoutId,
    string DisplayName,
    string FormFactorLabel,
    double CanvasWidth,
    double CanvasHeight,
    IReadOnlyList<KeyboardKeyDef> Keys)
{
    public KeyboardKeyDef? FindKey(string keyId)
        => Keys.FirstOrDefault(k => string.Equals(k.Id, keyId, StringComparison.OrdinalIgnoreCase));

    public override string ToString() => DisplayName;
}

public static class KeyboardLayoutCatalog
{
    private const double Unit = 34.0;
    private const double Gap = 3.0;
    private const double KeyH = 31.0;
    private const double Pad = 14.0;

    public static KeyboardLayoutDescriptor Ansi98 { get; } = BuildAnsi98Layout();
    public static KeyboardLayoutDescriptor LeobogHi98 => Ansi98;
    public static KeyboardLayoutDescriptor MelGeekMade90 { get; } = BuildMelGeekMade90Layout();
    public static KeyboardLayoutDescriptor Ansi60 { get; } = BuildAnsi60Layout();
    public static KeyboardLayoutDescriptor Ansi65 { get; } = BuildAnsi65Layout();
    public static KeyboardLayoutDescriptor Ansi75 { get; } = BuildAnsi75Layout();
    public static KeyboardLayoutDescriptor Ansi80 { get; } = BuildAnsi80Layout();
    public static KeyboardLayoutDescriptor Ansi100 { get; } = BuildAnsi100Layout();

    public static IReadOnlyList<KeyboardLayoutDescriptor> All { get; } =
    [
        Ansi60,
        Ansi65,
        Ansi75,
        Ansi80,
        Ansi98,
        MelGeekMade90,
        Ansi100,
    ];

    private static readonly Regex MagneticNameRegex = new(
        @"(HFX|\bHE\b|磁轴|Hall|Magnetic|Rapid\s*Trigger|MAD60|MAD68|Venom|FUN60|Nano68|Ace\s*60|Ace\s*68)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsMagneticSwitchKeyboard(
        PeripheralDevice? device,
        KeyboardMagneticCapabilities? magneticCaps = null)
    {
        if (magneticCaps?.SupportsMagneticSwitches == true)
            return true;
        if (device == null || device.Kind != DeviceKind.Keyboard)
            return false;

        if (device.VendorId is 0x31E3 or 0x03EB or 0x352D) // Wooting / DrunkDeer
            return true;
        if (device.VendorId == 0x0B05 && device.ProductId is 0x1C7D or 0x1B7E) // ROG Falchion Ace HFX / Ace 75 HE
            return true;

        string id = device.Id ?? string.Empty;
        if (id.StartsWith("wooting:", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("drunkdeer:", StringComparison.OrdinalIgnoreCase))
            return true;

        return !string.IsNullOrWhiteSpace(device.Name) && MagneticNameRegex.IsMatch(device.Name);
    }

    public static KeyboardLayoutDescriptor GetById(string? layoutId)
    {
        if (string.Equals(layoutId, "leobog_hi98", StringComparison.OrdinalIgnoreCase))
            return Ansi98;
        return All.FirstOrDefault(l => string.Equals(l.LayoutId, layoutId, StringComparison.OrdinalIgnoreCase)) ?? Ansi75;
    }

    public static KeyboardLayoutDescriptor ResolveDefaultLayout(PeripheralDevice? device)
    {
        if (device == null) return Ansi75;
        if (device.Id.StartsWith("melgeek:", StringComparison.OrdinalIgnoreCase)
            || (device.Name?.Contains("MADE90", StringComparison.OrdinalIgnoreCase) == true))
            return MelGeekMade90;
        if (device.Id.StartsWith("leobog:", StringComparison.OrdinalIgnoreCase))
            return Ansi98;

        string name = device.Name ?? string.Empty;
        if (name.Contains("60", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Huntsman Mini", StringComparison.OrdinalIgnoreCase))
            return Ansi60;
        if (name.Contains("65", StringComparison.OrdinalIgnoreCase)
            || name.Contains("68", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Falchion", StringComparison.OrdinalIgnoreCase))
            return Ansi65;
        if (name.Contains("75", StringComparison.OrdinalIgnoreCase)
            || name.Contains("82", StringComparison.OrdinalIgnoreCase)
            || name.Contains("84", StringComparison.OrdinalIgnoreCase)
            || name.Contains("HFX", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Azoth", StringComparison.OrdinalIgnoreCase))
            return Ansi75;
        if (name.Contains("TKL", StringComparison.OrdinalIgnoreCase)
            || name.Contains("80", StringComparison.OrdinalIgnoreCase)
            || name.Contains("87", StringComparison.OrdinalIgnoreCase))
            return Ansi80;
        if (name.Contains("98", StringComparison.OrdinalIgnoreCase))
            return Ansi98;
        if (name.Contains("100", StringComparison.OrdinalIgnoreCase)
            || name.Contains("104", StringComparison.OrdinalIgnoreCase)
            || name.Contains("108", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Scope II", StringComparison.OrdinalIgnoreCase))
            return Ansi100;

        return Ansi75;
    }

    public static PeripheralDevice? SelectActiveKeyboard(IEnumerable<PeripheralDevice>? devices)
    {
        if (devices == null)
            return null;

        return devices
            .Where(d => d.Kind == DeviceKind.Keyboard)
            .OrderByDescending(d => d.Connected && !d.IsSleeping)
            .ThenByDescending(d => d.Connected)
            .ThenByDescending(d =>
                string.Equals(d.Transport, "usb", StringComparison.OrdinalIgnoreCase)
                || string.Equals(d.Transport, "wired", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    private static KeyboardLayoutDescriptor BuildAnsi98Layout()
    {
        double minX = Hi98CLayout.Keys.Min(k => k.X);
        double minY = Hi98CLayout.Keys.Min(k => k.Y);
        const double scale = 1.45;

        var keys = Hi98CLayout.Keys.Select(k => new KeyboardKeyDef(
            k.Id,
            k.Label,
            k.SubLabel,
            k.Row,
            Math.Round(Pad + (k.X - minX) * scale, 1),
            Math.Round(Pad + (k.Y - minY) * scale, 1),
            Math.Round(k.Width * scale, 1),
            Math.Round(k.Height * scale, 1),
            MapHi98Zone(k.Zone),
            k.DefaultHidUsage,
            k.DefaultMatrixIndex)).ToList();

        var (w, h) = MeasureCanvas(keys);
        return new KeyboardLayoutDescriptor(
            "ansi_98",
            "98% 配列 (101 键)",
            "98% 紧凑全能",
            w,
            h,
            keys);
    }

    private static KeyboardKeyZone MapHi98Zone(Hi98KeyZone zone)
    {
        if (ReferenceEquals(zone, Hi98KeyZone.FunctionRow)) return KeyboardKeyZone.FunctionRow;
        if (ReferenceEquals(zone, Hi98KeyZone.Modifiers)) return KeyboardKeyZone.Modifiers;
        if (ReferenceEquals(zone, Hi98KeyZone.Navigation)) return KeyboardKeyZone.Navigation;
        if (ReferenceEquals(zone, Hi98KeyZone.Numpad)) return KeyboardKeyZone.Numpad;
        if (ReferenceEquals(zone, Hi98KeyZone.Wasd)) return KeyboardKeyZone.Wasd;
        return KeyboardKeyZone.MainAlpha;
    }

    private static void AddRow(
        List<KeyboardKeyDef> target,
        int rowIndex,
        double startXUnits,
        double yUnits,
        IEnumerable<(string Id, string Label, double WUnits, KeyboardKeyZone Zone, byte Usage, double GapAfterUnits)> items)
    {
        double xU = startXUnits;
        double y = Pad + yUnits * (KeyH + Gap);
        foreach (var item in items)
        {
            if (!string.IsNullOrEmpty(item.Id))
            {
                double x = Pad + xU * (Unit + Gap);
                double w = item.WUnits * Unit + Math.Max(0, item.WUnits - 1.0) * Gap;
                target.Add(new KeyboardKeyDef(
                    item.Id,
                    item.Label,
                    null,
                    rowIndex,
                    Math.Round(x, 1),
                    Math.Round(y, 1),
                    Math.Round(w, 1),
                    KeyH,
                    item.Zone,
                    item.Usage));
            }
            xU += item.WUnits + item.GapAfterUnits;
        }
    }

    private static IReadOnlyList<(string Id, string Label, double WUnits, KeyboardKeyZone Zone, byte Usage, double GapAfterUnits)> NumberRowMain(bool includeEsc) =>
    [
        (includeEsc ? "esc" : "grave", includeEsc ? "Esc" : "`~", 1, KeyboardKeyZone.NumberRow, (byte)(includeEsc ? 0x29 : 0x35), 0),
        ("1", "1", 1, KeyboardKeyZone.NumberRow, 0x1E, 0),
        ("2", "2", 1, KeyboardKeyZone.NumberRow, 0x1F, 0),
        ("3", "3", 1, KeyboardKeyZone.NumberRow, 0x20, 0),
        ("4", "4", 1, KeyboardKeyZone.NumberRow, 0x21, 0),
        ("5", "5", 1, KeyboardKeyZone.NumberRow, 0x22, 0),
        ("6", "6", 1, KeyboardKeyZone.NumberRow, 0x23, 0),
        ("7", "7", 1, KeyboardKeyZone.NumberRow, 0x24, 0),
        ("8", "8", 1, KeyboardKeyZone.NumberRow, 0x25, 0),
        ("9", "9", 1, KeyboardKeyZone.NumberRow, 0x26, 0),
        ("0", "0", 1, KeyboardKeyZone.NumberRow, 0x27, 0),
        ("minus", "-", 1, KeyboardKeyZone.NumberRow, 0x2D, 0),
        ("equal", "=", 1, KeyboardKeyZone.NumberRow, 0x2E, 0),
        ("bsp", "Bksp", 2, KeyboardKeyZone.Modifiers, 0x2A, 0),
    ];

    private static IReadOnlyList<(string Id, string Label, double WUnits, KeyboardKeyZone Zone, byte Usage, double GapAfterUnits)> AlphaRow1() =>
    [
        ("tab", "Tab", 1.5, KeyboardKeyZone.Modifiers, 0x2B, 0),
        ("q", "Q", 1, KeyboardKeyZone.MainAlpha, 0x14, 0),
        ("w", "W", 1, KeyboardKeyZone.Wasd, 0x1A, 0),
        ("e", "E", 1, KeyboardKeyZone.MainAlpha, 0x08, 0),
        ("r", "R", 1, KeyboardKeyZone.MainAlpha, 0x15, 0),
        ("t", "T", 1, KeyboardKeyZone.MainAlpha, 0x17, 0),
        ("y", "Y", 1, KeyboardKeyZone.MainAlpha, 0x1C, 0),
        ("u", "U", 1, KeyboardKeyZone.MainAlpha, 0x18, 0),
        ("i", "I", 1, KeyboardKeyZone.MainAlpha, 0x0C, 0),
        ("o", "O", 1, KeyboardKeyZone.MainAlpha, 0x12, 0),
        ("p", "P", 1, KeyboardKeyZone.MainAlpha, 0x13, 0),
        ("lbracket", "[", 1, KeyboardKeyZone.MainAlpha, 0x2F, 0),
        ("rbracket", "]", 1, KeyboardKeyZone.MainAlpha, 0x30, 0),
        ("bslash", "\\", 1.5, KeyboardKeyZone.MainAlpha, 0x31, 0),
    ];

    private static IReadOnlyList<(string Id, string Label, double WUnits, KeyboardKeyZone Zone, byte Usage, double GapAfterUnits)> AlphaRow2() =>
    [
        ("caps", "Caps", 1.75, KeyboardKeyZone.Modifiers, 0x39, 0),
        ("a", "A", 1, KeyboardKeyZone.Wasd, 0x04, 0),
        ("s", "S", 1, KeyboardKeyZone.Wasd, 0x16, 0),
        ("d", "D", 1, KeyboardKeyZone.Wasd, 0x07, 0),
        ("f", "F", 1, KeyboardKeyZone.MainAlpha, 0x09, 0),
        ("g", "G", 1, KeyboardKeyZone.MainAlpha, 0x0A, 0),
        ("h", "H", 1, KeyboardKeyZone.MainAlpha, 0x0B, 0),
        ("j", "J", 1, KeyboardKeyZone.MainAlpha, 0x0D, 0),
        ("k", "K", 1, KeyboardKeyZone.MainAlpha, 0x0E, 0),
        ("l", "L", 1, KeyboardKeyZone.MainAlpha, 0x0F, 0),
        ("semicolon", ";", 1, KeyboardKeyZone.MainAlpha, 0x33, 0),
        ("quote", "'", 1, KeyboardKeyZone.MainAlpha, 0x34, 0),
        ("enter", "Enter", 2.25, KeyboardKeyZone.Modifiers, 0x28, 0),
    ];

    private static IReadOnlyList<(string Id, string Label, double WUnits, KeyboardKeyZone Zone, byte Usage, double GapAfterUnits)> AlphaRow3(double rShiftW) =>
    [
        ("lshift", "Shift", 2.25, KeyboardKeyZone.Modifiers, 0xE1, 0),
        ("z", "Z", 1, KeyboardKeyZone.MainAlpha, 0x1D, 0),
        ("x", "X", 1, KeyboardKeyZone.MainAlpha, 0x1B, 0),
        ("c", "C", 1, KeyboardKeyZone.MainAlpha, 0x06, 0),
        ("v", "V", 1, KeyboardKeyZone.MainAlpha, 0x19, 0),
        ("b", "B", 1, KeyboardKeyZone.MainAlpha, 0x05, 0),
        ("n", "N", 1, KeyboardKeyZone.MainAlpha, 0x11, 0),
        ("m", "M", 1, KeyboardKeyZone.MainAlpha, 0x10, 0),
        ("comma", ",", 1, KeyboardKeyZone.MainAlpha, 0x36, 0),
        ("period", ".", 1, KeyboardKeyZone.MainAlpha, 0x37, 0),
        ("slash", "/", 1, KeyboardKeyZone.MainAlpha, 0x38, 0),
        ("rshift", "Shift", rShiftW, KeyboardKeyZone.Modifiers, 0xE5, 0),
    ];

    private static (double W, double H) MeasureCanvas(IEnumerable<KeyboardKeyDef> keys)
    {
        double maxX = keys.Max(k => k.X + k.Width) + Pad;
        double maxY = keys.Max(k => k.Y + k.Height) + Pad;
        return (Math.Round(maxX, 1), Math.Round(maxY, 1));
    }

    private static KeyboardLayoutDescriptor BuildAnsi60Layout()
    {
        var keys = new List<KeyboardKeyDef>();
        AddRow(keys, 0, 0, 0, NumberRowMain(includeEsc: true));
        AddRow(keys, 1, 0, 1, AlphaRow1());
        AddRow(keys, 2, 0, 2, AlphaRow2());
        AddRow(keys, 3, 0, 3, AlphaRow3(2.75));
        AddRow(keys, 4, 0, 4,
        [
            ("lctrl", "Ctrl", 1.25, KeyboardKeyZone.Modifiers, 0xE0, 0),
            ("lwin", "Win", 1.25, KeyboardKeyZone.Modifiers, 0xE3, 0),
            ("lalt", "Alt", 1.25, KeyboardKeyZone.Modifiers, 0xE2, 0),
            ("space", "Space", 6.25, KeyboardKeyZone.Modifiers, 0x2C, 0),
            ("ralt", "Alt", 1.25, KeyboardKeyZone.Modifiers, 0xE6, 0),
            ("fn", "Fn", 1.25, KeyboardKeyZone.Modifiers, 0x00, 0),
            ("menu", "Menu", 1.25, KeyboardKeyZone.Modifiers, 0x65, 0),
            ("rctrl", "Ctrl", 1.25, KeyboardKeyZone.Modifiers, 0xE4, 0),
        ]);
        var (w, h) = MeasureCanvas(keys);
        return new KeyboardLayoutDescriptor("ansi_60", "60% 配列 (61 键)", "60% 紧凑", w, h, keys);
    }

    private static KeyboardLayoutDescriptor BuildAnsi65Layout()
    {
        var keys = new List<KeyboardKeyDef>();
        AddRow(keys, 0, 0, 0, [.. NumberRowMain(includeEsc: true), ("del", "Del", 1, KeyboardKeyZone.Navigation, 0x4C, 0)]);
        AddRow(keys, 1, 0, 1, [.. AlphaRow1(), ("pgup", "PgUp", 1, KeyboardKeyZone.Navigation, 0x4B, 0)]);
        AddRow(keys, 2, 0, 2, [.. AlphaRow2(), ("pgdn", "PgDn", 1, KeyboardKeyZone.Navigation, 0x4E, 0)]);
        AddRow(keys, 3, 0, 3, [.. AlphaRow3(1.75), ("up", "↑", 1, KeyboardKeyZone.Navigation, 0x52, 0), ("end", "End", 1, KeyboardKeyZone.Navigation, 0x4D, 0)]);
        AddRow(keys, 4, 0, 4,
        [
            ("lctrl", "Ctrl", 1.25, KeyboardKeyZone.Modifiers, 0xE0, 0),
            ("lwin", "Win", 1.25, KeyboardKeyZone.Modifiers, 0xE3, 0),
            ("lalt", "Alt", 1.25, KeyboardKeyZone.Modifiers, 0xE2, 0),
            ("space", "Space", 6.25, KeyboardKeyZone.Modifiers, 0x2C, 0),
            ("ralt", "Alt", 1, KeyboardKeyZone.Modifiers, 0xE6, 0),
            ("fn", "Fn", 1, KeyboardKeyZone.Modifiers, 0x00, 0),
            ("rctrl", "Ctrl", 1, KeyboardKeyZone.Modifiers, 0xE4, 0),
            ("left", "←", 1, KeyboardKeyZone.Navigation, 0x50, 0),
            ("down", "↓", 1, KeyboardKeyZone.Navigation, 0x51, 0),
            ("right", "→", 1, KeyboardKeyZone.Navigation, 0x4F, 0),
        ]);
        var (w, h) = MeasureCanvas(keys);
        return new KeyboardLayoutDescriptor("ansi_65", "65% 配列 (68 键)", "65% 独立方向", w, h, keys);
    }

    private static KeyboardLayoutDescriptor BuildAnsi75Layout()
    {
        var keys = new List<KeyboardKeyDef>();
        AddRow(keys, 0, 0, 0,
        [
            ("esc", "Esc", 1, KeyboardKeyZone.FunctionRow, 0x29, 0.25),
            ("f1", "F1", 1, KeyboardKeyZone.FunctionRow, 0x3A, 0),
            ("f2", "F2", 1, KeyboardKeyZone.FunctionRow, 0x3B, 0),
            ("f3", "F3", 1, KeyboardKeyZone.FunctionRow, 0x3C, 0),
            ("f4", "F4", 1, KeyboardKeyZone.FunctionRow, 0x3D, 0.25),
            ("f5", "F5", 1, KeyboardKeyZone.FunctionRow, 0x3E, 0),
            ("f6", "F6", 1, KeyboardKeyZone.FunctionRow, 0x3F, 0),
            ("f7", "F7", 1, KeyboardKeyZone.FunctionRow, 0x40, 0),
            ("f8", "F8", 1, KeyboardKeyZone.FunctionRow, 0x41, 0.25),
            ("f9", "F9", 1, KeyboardKeyZone.FunctionRow, 0x42, 0),
            ("f10", "F10", 1, KeyboardKeyZone.FunctionRow, 0x43, 0),
            ("f11", "F11", 1, KeyboardKeyZone.FunctionRow, 0x44, 0),
            ("f12", "F12", 1, KeyboardKeyZone.FunctionRow, 0x45, 0.25),
            ("del", "Del", 1, KeyboardKeyZone.Navigation, 0x4C, 0),
        ]);
        AddRow(keys, 1, 0, 1.15, [.. NumberRowMain(includeEsc: false), ("home", "Home", 1, KeyboardKeyZone.Navigation, 0x4A, 0)]);
        AddRow(keys, 2, 0, 2.15, [.. AlphaRow1(), ("pgup", "PgUp", 1, KeyboardKeyZone.Navigation, 0x4B, 0)]);
        AddRow(keys, 3, 0, 3.15, [.. AlphaRow2(), ("pgdn", "PgDn", 1, KeyboardKeyZone.Navigation, 0x4E, 0)]);
        AddRow(keys, 4, 0, 4.15, [.. AlphaRow3(1.75), ("up", "↑", 1, KeyboardKeyZone.Navigation, 0x52, 0), ("end", "End", 1, KeyboardKeyZone.Navigation, 0x4D, 0)]);
        AddRow(keys, 5, 0, 5.15,
        [
            ("lctrl", "Ctrl", 1.25, KeyboardKeyZone.Modifiers, 0xE0, 0),
            ("lwin", "Win", 1.25, KeyboardKeyZone.Modifiers, 0xE3, 0),
            ("lalt", "Alt", 1.25, KeyboardKeyZone.Modifiers, 0xE2, 0),
            ("space", "Space", 6.25, KeyboardKeyZone.Modifiers, 0x2C, 0),
            ("ralt", "Alt", 1, KeyboardKeyZone.Modifiers, 0xE6, 0),
            ("fn", "Fn", 1, KeyboardKeyZone.Modifiers, 0x00, 0),
            ("rctrl", "Ctrl", 1, KeyboardKeyZone.Modifiers, 0xE4, 0),
            ("left", "←", 1, KeyboardKeyZone.Navigation, 0x50, 0),
            ("down", "↓", 1, KeyboardKeyZone.Navigation, 0x51, 0),
            ("right", "→", 1, KeyboardKeyZone.Navigation, 0x4F, 0),
        ]);
        var (w, h) = MeasureCanvas(keys);
        return new KeyboardLayoutDescriptor("ansi_75", "75% 配列 (82 键)", "75% 配列", w, h, keys);
    }

    private static KeyboardLayoutDescriptor BuildAnsi80Layout()
    {
        var keys = new List<KeyboardKeyDef>();
        AddRow(keys, 0, 0, 0,
        [
            ("esc", "Esc", 1, KeyboardKeyZone.FunctionRow, 0x29, 1.0),
            ("f1", "F1", 1, KeyboardKeyZone.FunctionRow, 0x3A, 0),
            ("f2", "F2", 1, KeyboardKeyZone.FunctionRow, 0x3B, 0),
            ("f3", "F3", 1, KeyboardKeyZone.FunctionRow, 0x3C, 0),
            ("f4", "F4", 1, KeyboardKeyZone.FunctionRow, 0x3D, 0.5),
            ("f5", "F5", 1, KeyboardKeyZone.FunctionRow, 0x3E, 0),
            ("f6", "F6", 1, KeyboardKeyZone.FunctionRow, 0x3F, 0),
            ("f7", "F7", 1, KeyboardKeyZone.FunctionRow, 0x40, 0),
            ("f8", "F8", 1, KeyboardKeyZone.FunctionRow, 0x41, 0.5),
            ("f9", "F9", 1, KeyboardKeyZone.FunctionRow, 0x42, 0),
            ("f10", "F10", 1, KeyboardKeyZone.FunctionRow, 0x43, 0),
            ("f11", "F11", 1, KeyboardKeyZone.FunctionRow, 0x44, 0),
            ("f12", "F12", 1, KeyboardKeyZone.FunctionRow, 0x45, 0.4),
            ("prtsc", "PrtSc", 1, KeyboardKeyZone.Navigation, 0x46, 0),
            ("scrlk", "ScrLk", 1, KeyboardKeyZone.Navigation, 0x47, 0),
            ("pause", "Pause", 1, KeyboardKeyZone.Navigation, 0x48, 0),
        ]);
        AddRow(keys, 1, 0, 1.2,
        [
            .. NumberRowMain(includeEsc: false),
            ("", "", 0.4, KeyboardKeyZone.Navigation, 0, 0),
            ("ins", "Ins", 1, KeyboardKeyZone.Navigation, 0x49, 0),
            ("home", "Home", 1, KeyboardKeyZone.Navigation, 0x4A, 0),
            ("pgup", "PgUp", 1, KeyboardKeyZone.Navigation, 0x4B, 0),
        ]);
        AddRow(keys, 2, 0, 2.2,
        [
            .. AlphaRow1(),
            ("", "", 0.4, KeyboardKeyZone.Navigation, 0, 0),
            ("del", "Del", 1, KeyboardKeyZone.Navigation, 0x4C, 0),
            ("end", "End", 1, KeyboardKeyZone.Navigation, 0x4D, 0),
            ("pgdn", "PgDn", 1, KeyboardKeyZone.Navigation, 0x4E, 0),
        ]);
        AddRow(keys, 3, 0, 3.2, AlphaRow2());
        AddRow(keys, 4, 0, 4.2,
        [
            .. AlphaRow3(2.75),
            ("", "", 1.4, KeyboardKeyZone.Navigation, 0, 0),
            ("up", "↑", 1, KeyboardKeyZone.Navigation, 0x52, 0),
        ]);
        AddRow(keys, 5, 0, 5.2,
        [
            ("lctrl", "Ctrl", 1.25, KeyboardKeyZone.Modifiers, 0xE0, 0),
            ("lwin", "Win", 1.25, KeyboardKeyZone.Modifiers, 0xE3, 0),
            ("lalt", "Alt", 1.25, KeyboardKeyZone.Modifiers, 0xE2, 0),
            ("space", "Space", 6.25, KeyboardKeyZone.Modifiers, 0x2C, 0),
            ("ralt", "Alt", 1.25, KeyboardKeyZone.Modifiers, 0xE6, 0),
            ("fn", "Fn", 1.25, KeyboardKeyZone.Modifiers, 0x00, 0),
            ("menu", "Menu", 1.25, KeyboardKeyZone.Modifiers, 0x65, 0),
            ("rctrl", "Ctrl", 1.25, KeyboardKeyZone.Modifiers, 0xE4, 0.4),
            ("left", "←", 1, KeyboardKeyZone.Navigation, 0x50, 0),
            ("down", "↓", 1, KeyboardKeyZone.Navigation, 0x51, 0),
            ("right", "→", 1, KeyboardKeyZone.Navigation, 0x4F, 0),
        ]);
        var (w, h) = MeasureCanvas(keys);
        return new KeyboardLayoutDescriptor("ansi_80", "80% TKL 配列 (87 键)", "80% TKL", w, h, keys);
    }

    private static KeyboardLayoutDescriptor BuildAnsi100Layout()
    {
        var keys = new List<KeyboardKeyDef>(Ansi80.Keys);
        AddRow(keys, 1, 18.8, 1.2,
        [
            ("numlock", "Num", 1, KeyboardKeyZone.Numpad, 0x53, 0),
            ("numdiv", "/", 1, KeyboardKeyZone.Numpad, 0x54, 0),
            ("nummul", "*", 1, KeyboardKeyZone.Numpad, 0x55, 0),
            ("numsub", "-", 1, KeyboardKeyZone.Numpad, 0x56, 0),
        ]);
        AddRow(keys, 2, 18.8, 2.2,
        [
            ("num7", "7", 1, KeyboardKeyZone.Numpad, 0x5F, 0),
            ("num8", "8", 1, KeyboardKeyZone.Numpad, 0x60, 0),
            ("num9", "9", 1, KeyboardKeyZone.Numpad, 0x61, 0),
            ("numadd", "+", 1, KeyboardKeyZone.Numpad, 0x57, 0),
        ]);
        AddRow(keys, 3, 18.8, 3.2,
        [
            ("num4", "4", 1, KeyboardKeyZone.Numpad, 0x5C, 0),
            ("num5", "5", 1, KeyboardKeyZone.Numpad, 0x5D, 0),
            ("num6", "6", 1, KeyboardKeyZone.Numpad, 0x5E, 0),
        ]);
        AddRow(keys, 4, 18.8, 4.2,
        [
            ("num1", "1", 1, KeyboardKeyZone.Numpad, 0x59, 0),
            ("num2", "2", 1, KeyboardKeyZone.Numpad, 0x5A, 0),
            ("num3", "3", 1, KeyboardKeyZone.Numpad, 0x5B, 0),
            ("numenter", "Enter", 1, KeyboardKeyZone.Numpad, 0x58, 0),
        ]);
        AddRow(keys, 5, 18.8, 5.2,
        [
            ("num0", "0", 2, KeyboardKeyZone.Numpad, 0x62, 0),
            ("numdot", ".", 1, KeyboardKeyZone.Numpad, 0x63, 0),
        ]);
        var (w, h) = MeasureCanvas(keys);
        return new KeyboardLayoutDescriptor("ansi_100", "100% 全尺寸 (104 键)", "100% 全尺寸", w, h, keys);
    }

    private static KeyboardLayoutDescriptor BuildMelGeekMade90Layout()
    {
        var keys = new List<KeyboardKeyDef>(97);

        void AddKey(string id, string label, int row, double xUnits, double yUnits, double wUnits, double hUnits,
            KeyboardKeyZone zone, byte usage, int matrixIndex)
        {
            double x = Pad + xUnits * (Unit + Gap);
            double y = Pad + yUnits * (KeyH + Gap);
            double w = wUnits * Unit + Math.Max(0, wUnits - 1.0) * Gap;
            double h = hUnits * KeyH + Math.Max(0, hUnits - 1.0) * Gap;
            keys.Add(new KeyboardKeyDef(id, label, null, row, Math.Round(x, 1), Math.Round(y, 1),
                Math.Round(w, 1), Math.Round(h, 1), zone, usage, matrixIndex));
        }

        // Row 0 (0..12): Esc, F1..F12
        AddKey("esc", "Esc", 0, 0, 0, 1, 1, KeyboardKeyZone.FunctionRow, 0x29, 0);
        for (int i = 0; i < 4; i++)
            AddKey($"f{i + 1}", $"F{i + 1}", 0, 2.0 + i, 0, 1, 1, KeyboardKeyZone.FunctionRow, (byte)(0x3A + i), 1 + i);
        for (int i = 0; i < 4; i++)
            AddKey($"f{i + 5}", $"F{i + 5}", 0, 6.5 + i, 0, 1, 1, KeyboardKeyZone.FunctionRow, (byte)(0x3E + i), 5 + i);
        for (int i = 0; i < 4; i++)
            AddKey($"f{i + 9}", $"F{i + 9}", 0, 11.0 + i, 0, 1, 1, KeyboardKeyZone.FunctionRow, (byte)(0x42 + i), 9 + i);

        // Row 1 (13..31)
        (string Id, string Label, double W, KeyboardKeyZone Zone, byte Usage, int Idx)[] row1Main =
        [
            ("grave", "`~", 1, KeyboardKeyZone.NumberRow, 0x35, 13),
            ("1", "1", 1, KeyboardKeyZone.NumberRow, 0x1E, 14),
            ("2", "2", 1, KeyboardKeyZone.NumberRow, 0x1F, 15),
            ("3", "3", 1, KeyboardKeyZone.NumberRow, 0x20, 16),
            ("4", "4", 1, KeyboardKeyZone.NumberRow, 0x21, 17),
            ("5", "5", 1, KeyboardKeyZone.NumberRow, 0x22, 18),
            ("6", "6", 1, KeyboardKeyZone.NumberRow, 0x23, 19),
            ("7", "7", 1, KeyboardKeyZone.NumberRow, 0x24, 20),
            ("8", "8", 1, KeyboardKeyZone.NumberRow, 0x25, 21),
            ("9", "9", 1, KeyboardKeyZone.NumberRow, 0x26, 22),
            ("0", "0", 1, KeyboardKeyZone.NumberRow, 0x27, 23),
            ("minus", "-", 1, KeyboardKeyZone.NumberRow, 0x2D, 24),
            ("equal", "=", 1, KeyboardKeyZone.NumberRow, 0x2E, 25),
            ("bsp", "Bksp", 2, KeyboardKeyZone.Modifiers, 0x2A, 26),
        ];
        double rx = 0;
        foreach (var k in row1Main)
        {
            AddKey(k.Id, k.Label, 1, rx, 1.2, k.W, 1, k.Zone, k.Usage, k.Idx);
            rx += k.W;
        }
        AddKey("home", "Home", 1, 15.25, 1.2, 1, 1, KeyboardKeyZone.Navigation, 0x4A, 27);
        AddKey("numlock", "Num", 1, 16.5, 1.2, 1, 1, KeyboardKeyZone.Numpad, 0x53, 28);
        AddKey("numdiv", "/", 1, 17.5, 1.2, 1, 1, KeyboardKeyZone.Numpad, 0x54, 29);
        AddKey("nummul", "*", 1, 18.5, 1.2, 1, 1, KeyboardKeyZone.Numpad, 0x55, 30);
        AddKey("numsub", "-", 1, 19.5, 1.2, 1, 1, KeyboardKeyZone.Numpad, 0x56, 31);

        // Row 2 (32..49)
        (string Id, string Label, double W, KeyboardKeyZone Zone, byte Usage, int Idx)[] row2Main =
        [
            ("tab", "Tab", 1.5, KeyboardKeyZone.Modifiers, 0x2B, 32),
            ("q", "Q", 1, KeyboardKeyZone.MainAlpha, 0x14, 33),
            ("w", "W", 1, KeyboardKeyZone.Wasd, 0x1A, 34),
            ("e", "E", 1, KeyboardKeyZone.MainAlpha, 0x08, 35),
            ("r", "R", 1, KeyboardKeyZone.MainAlpha, 0x15, 36),
            ("t", "T", 1, KeyboardKeyZone.MainAlpha, 0x17, 37),
            ("y", "Y", 1, KeyboardKeyZone.MainAlpha, 0x1C, 38),
            ("u", "U", 1, KeyboardKeyZone.MainAlpha, 0x18, 39),
            ("i", "I", 1, KeyboardKeyZone.MainAlpha, 0x0C, 40),
            ("o", "O", 1, KeyboardKeyZone.MainAlpha, 0x12, 41),
            ("p", "P", 1, KeyboardKeyZone.MainAlpha, 0x13, 42),
            ("lbracket", "[", 1, KeyboardKeyZone.MainAlpha, 0x2F, 43),
            ("rbracket", "]", 1, KeyboardKeyZone.MainAlpha, 0x30, 44),
            ("bslash", "\\", 1.5, KeyboardKeyZone.MainAlpha, 0x31, 45),
        ];
        rx = 0;
        foreach (var k in row2Main)
        {
            AddKey(k.Id, k.Label, 2, rx, 2.2, k.W, 1, k.Zone, k.Usage, k.Idx);
            rx += k.W;
        }
        AddKey("del", "Del", 1, 15.25, 2.2, 1, 1, KeyboardKeyZone.Navigation, 0x4C, 46);
        AddKey("num7", "7", 1, 16.5, 2.2, 1, 1, KeyboardKeyZone.Numpad, 0x5F, 47);
        AddKey("num8", "8", 1, 17.5, 2.2, 1, 1, KeyboardKeyZone.Numpad, 0x60, 48);
        AddKey("num9", "9", 1, 18.5, 2.2, 1, 1, KeyboardKeyZone.Numpad, 0x61, 49);

        // Row 3 (50..67), with 2U-tall numadd at col 19.5 spanning Row 2..3
        (string Id, string Label, double W, KeyboardKeyZone Zone, byte Usage, int Idx)[] row3Main =
        [
            ("caps", "Caps", 1.75, KeyboardKeyZone.Modifiers, 0x39, 50),
            ("a", "A", 1, KeyboardKeyZone.Wasd, 0x04, 51),
            ("s", "S", 1, KeyboardKeyZone.Wasd, 0x16, 52),
            ("d", "D", 1, KeyboardKeyZone.Wasd, 0x07, 53),
            ("f", "F", 1, KeyboardKeyZone.MainAlpha, 0x09, 54),
            ("g", "G", 1, KeyboardKeyZone.MainAlpha, 0x0A, 55),
            ("h", "H", 1, KeyboardKeyZone.MainAlpha, 0x0B, 56),
            ("j", "J", 1, KeyboardKeyZone.MainAlpha, 0x0D, 57),
            ("k", "K", 1, KeyboardKeyZone.MainAlpha, 0x0E, 58),
            ("l", "L", 1, KeyboardKeyZone.MainAlpha, 0x0F, 59),
            ("semicolon", ";", 1, KeyboardKeyZone.MainAlpha, 0x33, 60),
            ("quote", "'", 1, KeyboardKeyZone.MainAlpha, 0x34, 61),
            ("enter", "Enter", 2.25, KeyboardKeyZone.Modifiers, 0x28, 62),
        ];
        rx = 0;
        foreach (var k in row3Main)
        {
            AddKey(k.Id, k.Label, 3, rx, 3.2, k.W, 1, k.Zone, k.Usage, k.Idx);
            rx += k.W;
        }
        AddKey("pgup", "PgUp", 1, 15.25, 3.2, 1, 1, KeyboardKeyZone.Navigation, 0x4B, 63);
        AddKey("num4", "4", 1, 16.5, 3.2, 1, 1, KeyboardKeyZone.Numpad, 0x5C, 64);
        AddKey("num5", "5", 1, 17.5, 3.2, 1, 1, KeyboardKeyZone.Numpad, 0x5D, 65);
        AddKey("num6", "6", 1, 18.5, 3.2, 1, 1, KeyboardKeyZone.Numpad, 0x5E, 66);
        AddKey("numadd", "+", 3, 19.5, 2.2, 1, 2, KeyboardKeyZone.Numpad, 0x57, 67);

        // Row 4 (68..84)
        (string Id, string Label, double W, KeyboardKeyZone Zone, byte Usage, int Idx)[] row4Main =
        [
            ("lshift", "Shift", 2.25, KeyboardKeyZone.Modifiers, 0xE1, 68),
            ("z", "Z", 1, KeyboardKeyZone.MainAlpha, 0x1D, 69),
            ("x", "X", 1, KeyboardKeyZone.MainAlpha, 0x1B, 70),
            ("c", "C", 1, KeyboardKeyZone.MainAlpha, 0x06, 71),
            ("v", "V", 1, KeyboardKeyZone.MainAlpha, 0x19, 72),
            ("b", "B", 1, KeyboardKeyZone.MainAlpha, 0x05, 73),
            ("n", "N", 1, KeyboardKeyZone.MainAlpha, 0x11, 74),
            ("m", "M", 1, KeyboardKeyZone.MainAlpha, 0x10, 75),
            ("comma", ",", 1, KeyboardKeyZone.MainAlpha, 0x36, 76),
            ("period", ".", 1, KeyboardKeyZone.MainAlpha, 0x37, 77),
            ("slash", "/", 1, KeyboardKeyZone.MainAlpha, 0x38, 78),
            ("rshift", "Shift", 1.75, KeyboardKeyZone.Modifiers, 0xE5, 79),
        ];
        rx = 0;
        foreach (var k in row4Main)
        {
            AddKey(k.Id, k.Label, 4, rx, 4.2, k.W, 1, k.Zone, k.Usage, k.Idx);
            rx += k.W;
        }
        AddKey("up", "↑", 4, 14.0, 4.2, 1, 1, KeyboardKeyZone.Navigation, 0x52, 80);
        AddKey("pgdn", "PgDn", 4, 15.25, 4.2, 1, 1, KeyboardKeyZone.Navigation, 0x4E, 81);
        AddKey("num1", "1", 4, 16.5, 4.2, 1, 1, KeyboardKeyZone.Numpad, 0x59, 82);
        AddKey("num2", "2", 4, 17.5, 4.2, 1, 1, KeyboardKeyZone.Numpad, 0x5A, 83);
        AddKey("num3", "3", 4, 18.5, 4.2, 1, 1, KeyboardKeyZone.Numpad, 0x5B, 84);

        // Row 5 (85..96), with 2U-tall numenter at col 19.5 spanning Row 4..5
        AddKey("lctrl", "Ctrl", 5, 0, 5.2, 1.25, 1, KeyboardKeyZone.Modifiers, 0xE0, 85);
        AddKey("lwin", "Win", 5, 1.25, 5.2, 1.25, 1, KeyboardKeyZone.Modifiers, 0xE3, 86);
        AddKey("lalt", "Alt", 5, 2.5, 5.2, 1.25, 1, KeyboardKeyZone.Modifiers, 0xE2, 87);
        AddKey("space", "Space", 5, 3.75, 5.2, 6.25, 1, KeyboardKeyZone.Modifiers, 0x2C, 88);
        AddKey("ralt", "Alt", 5, 10.0, 5.2, 1.5, 1, KeyboardKeyZone.Modifiers, 0xE6, 89);
        AddKey("fn", "Fn", 5, 11.5, 5.2, 1.5, 1, KeyboardKeyZone.Modifiers, 0xF1, 90);
        AddKey("left", "←", 5, 13.0, 5.2, 1, 1, KeyboardKeyZone.Navigation, 0x50, 91);
        AddKey("down", "↓", 5, 14.0, 5.2, 1, 1, KeyboardKeyZone.Navigation, 0x51, 92);
        AddKey("right", "→", 5, 15.25, 5.2, 1, 1, KeyboardKeyZone.Navigation, 0x4F, 93);
        AddKey("num0", "0", 5, 16.5, 5.2, 2, 1, KeyboardKeyZone.Numpad, 0x62, 94);
        AddKey("numdot", ".", 5, 18.5, 5.2, 1, 1, KeyboardKeyZone.Numpad, 0x63, 95);
        AddKey("numenter", "Enter", 5, 19.5, 4.2, 1, 2, KeyboardKeyZone.Numpad, 0x58, 96);

        var (w, h) = MeasureCanvas(keys);
        return new KeyboardLayoutDescriptor("melgeek_made90", "MelGeek MADE90 (97 键)", "98% SuperDock", w, h, keys);
    }
}

public enum SocdMode
{
    Off = 0,
    LastInputPriority = 1,
    FirstInputPriority = 2,
    Neutral = 3,
}

public sealed record SocdKeyPair(string LeftKeyId, string RightKeyId, SocdMode Mode = SocdMode.LastInputPriority);

public sealed class MagneticKeyTuning
{
    public double ActuationMm { get; set; } = 1.0;
    public bool RapidTriggerEnabled { get; set; } = true;
    public double PressSensitivityMm { get; set; } = 0.2;
    public double ReleaseSensitivityMm { get; set; } = 0.2;
    public bool ContinuousRapidTrigger { get; set; } = true;
    public double TopDeadzoneMm { get; set; } = 0.1;
    public double BottomDeadzoneMm { get; set; } = 0.1;

    public MagneticKeyTuning Clone() => new()
    {
        ActuationMm = ActuationMm,
        RapidTriggerEnabled = RapidTriggerEnabled,
        PressSensitivityMm = PressSensitivityMm,
        ReleaseSensitivityMm = ReleaseSensitivityMm,
        ContinuousRapidTrigger = ContinuousRapidTrigger,
        TopDeadzoneMm = TopDeadzoneMm,
        BottomDeadzoneMm = BottomDeadzoneMm,
    };

    public bool ValueEquals(MagneticKeyTuning? other) =>
        other != null
        && Math.Abs(ActuationMm - other.ActuationMm) < 0.005
        && RapidTriggerEnabled == other.RapidTriggerEnabled
        && Math.Abs(PressSensitivityMm - other.PressSensitivityMm) < 0.005
        && Math.Abs(ReleaseSensitivityMm - other.ReleaseSensitivityMm) < 0.005
        && ContinuousRapidTrigger == other.ContinuousRapidTrigger
        && Math.Abs(TopDeadzoneMm - other.TopDeadzoneMm) < 0.005
        && Math.Abs(BottomDeadzoneMm - other.BottomDeadzoneMm) < 0.005;
}

public sealed class MagneticRtGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "新分组";
    public string ColorHex { get; set; } = "#38BDF8";
    public List<string> KeyIds { get; set; } = [];
    public MagneticKeyTuning Tuning { get; set; } = new();

    public MagneticRtGroup Clone() => new()
    {
        Id = Id,
        Name = Name,
        ColorHex = ColorHex,
        KeyIds = [.. KeyIds],
        Tuning = Tuning.Clone(),
    };

    public override string ToString() => $"{Name} ({KeyIds.Count} 键)";
}

public sealed class MagneticRtProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "默认磁轴方案";
    public string TargetDeviceId { get; set; } = "";
    public string LayoutId { get; set; } = "ansi_75";
    public MagneticKeyTuning GlobalDefault { get; set; } = new();
    public List<MagneticRtGroup> Groups { get; set; } = [];
    public Dictionary<string, MagneticKeyTuning> PerKeyOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SocdKeyPair> SocdPairs { get; set; } = [];

    public override string ToString() => Name;

    public MagneticRtProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        TargetDeviceId = TargetDeviceId,
        LayoutId = LayoutId,
        GlobalDefault = GlobalDefault.Clone(),
        Groups = Groups.Select(g => g.Clone()).ToList(),
        PerKeyOverrides = PerKeyOverrides.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Clone(),
            StringComparer.OrdinalIgnoreCase),
        SocdPairs = [.. SocdPairs],
    };
}

public enum MagneticSettingScope
{
    Global = 0,
    Group = 1,
    PerKey = 2,
}

public sealed record ResolvedKeyMagneticState(
    string KeyId,
    byte HidUsage,
    MagneticKeyTuning Tuning,
    MagneticSettingScope Scope,
    string? GroupId,
    string? GroupName,
    string? GroupColorHex);

public sealed class KeyboardMagneticCapabilities
{
    public bool SupportsMagneticSwitches { get; set; }
    public bool SupportsPerKeyActuation { get; set; }
    public bool SupportsPerKeyRapidTrigger { get; set; }
    public bool SupportsGroupRt { get; set; } = true;
    public bool SupportsIndependentPressReleaseRt { get; set; }
    public bool SupportsContinuousRt { get; set; }
    public bool SupportsDeadzone { get; set; }
    public bool SupportsSocd { get; set; }
    public bool SupportsLiveTravelTelemetry { get; set; }
    public double MinActuationMm { get; set; } = 0.1;
    public double MaxActuationMm { get; set; } = 3.5;
    public double StepMm { get; set; } = 0.1;
    public double MinRtMm { get; set; } = 0.1;
    public double MaxRtMm { get; set; } = 2.5;
    public string TechName { get; set; } = "Hall Effect / Rapid Trigger";
    public string? Notes { get; set; }
}

public sealed class KeyboardStudioCapabilities
{
    public required string DeviceId { get; set; }
    public bool IsOnline { get; set; }
    public bool IsLeobog { get; set; }
    public string RecommendedLayoutId { get; set; } = "ansi_75";
    public DeviceTuningCapabilities BaseCapabilities { get; set; } = new() { DeviceId = "" };
    public KeyboardMagneticCapabilities? Magnetic { get; set; }
}

public static class MagneticRtCompiler
{
    public static ResolvedKeyMagneticState ResolveKey(MagneticRtProfile profile, KeyboardKeyDef key)
        => ResolveKey(profile, key.Id, key.HidUsage);

    public static ResolvedKeyMagneticState ResolveKey(MagneticRtProfile profile, string keyId, byte hidUsage = 0)
    {
        if (profile.PerKeyOverrides.TryGetValue(keyId, out var perKey))
        {
            return new ResolvedKeyMagneticState(
                keyId,
                hidUsage,
                perKey.Clone(),
                MagneticSettingScope.PerKey,
                null,
                "单键覆写",
                "#F59E0B");
        }

        foreach (var group in profile.Groups)
        {
            if (group.KeyIds.Any(id => string.Equals(id, keyId, StringComparison.OrdinalIgnoreCase)))
            {
                return new ResolvedKeyMagneticState(
                    keyId,
                    hidUsage,
                    group.Tuning.Clone(),
                    MagneticSettingScope.Group,
                    group.Id,
                    group.Name,
                    group.ColorHex);
            }
        }

        return new ResolvedKeyMagneticState(
            keyId,
            hidUsage,
            profile.GlobalDefault.Clone(),
            MagneticSettingScope.Global,
            null,
            null,
            null);
    }

    public static IReadOnlyDictionary<string, ResolvedKeyMagneticState> CompileAll(
        MagneticRtProfile profile,
        KeyboardLayoutDescriptor layout)
    {
        var dict = new Dictionary<string, ResolvedKeyMagneticState>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in layout.Keys)
            dict[key.Id] = ResolveKey(profile, key);
        return dict;
    }

    public static IReadOnlyList<ResolvedKeyMagneticState> CompileDiff(
        MagneticRtProfile? previous,
        MagneticRtProfile next,
        KeyboardLayoutDescriptor layout)
    {
        if (previous == null)
            return layout.Keys.Select(k => ResolveKey(next, k)).ToList();

        var changed = new List<ResolvedKeyMagneticState>();
        foreach (var key in layout.Keys)
        {
            var prevState = ResolveKey(previous, key);
            var nextState = ResolveKey(next, key);
            if (!prevState.Tuning.ValueEquals(nextState.Tuning))
                changed.Add(nextState);
        }
        return changed;
    }

    public static IReadOnlyList<byte> ExtractEnabledRtHidUsages(
        MagneticRtProfile profile,
        KeyboardLayoutDescriptor layout)
    {
        var usages = new List<byte>();
        var seen = new HashSet<byte>();
        foreach (var key in layout.Keys)
        {
            if (key.HidUsage == 0) continue;
            var resolved = ResolveKey(profile, key);
            if (resolved.Tuning.RapidTriggerEnabled && seen.Add(key.HidUsage))
                usages.Add(key.HidUsage);
        }
        return usages;
    }

    public static MagneticRtProfile BuildPresetProfile(
        string presetKind,
        string deviceId,
        KeyboardLayoutDescriptor layout)
    {
        var allKeySet = new HashSet<string>(layout.Keys.Select(k => k.Id), StringComparer.OrdinalIgnoreCase);
        List<string> FilterExisting(params string[] candidates)
            => candidates.Where(allKeySet.Contains).ToList();

        return presetKind switch
        {
            "fps_strafe" => new MagneticRtProfile
            {
                Name = "FPS 极速急停",
                TargetDeviceId = deviceId,
                LayoutId = layout.LayoutId,
                GlobalDefault = new MagneticKeyTuning
                {
                    ActuationMm = 1.2,
                    RapidTriggerEnabled = false,
                    PressSensitivityMm = 0.4,
                    ReleaseSensitivityMm = 0.4,
                    ContinuousRapidTrigger = true,
                },
                Groups =
                [
                    new MagneticRtGroup
                    {
                        Id = "grp_wasd",
                        Name = "FPS 急停 (WASD)",
                        ColorHex = "#38BDF8",
                        KeyIds = FilterExisting("w", "a", "s", "d"),
                        Tuning = new MagneticKeyTuning
                        {
                            ActuationMm = 0.3,
                            RapidTriggerEnabled = true,
                            PressSensitivityMm = 0.1,
                            ReleaseSensitivityMm = 0.1,
                            ContinuousRapidTrigger = true,
                            TopDeadzoneMm = 0.1,
                            BottomDeadzoneMm = 0.1,
                        },
                    },
                    new MagneticRtGroup
                    {
                        Id = "grp_skills",
                        Name = "技能与下蹲 (QERFC/Ctrl/Shift)",
                        ColorHex = "#34D399",
                        KeyIds = FilterExisting("q", "e", "r", "f", "c", "lshift", "lctrl"),
                        Tuning = new MagneticKeyTuning
                        {
                            ActuationMm = 0.8,
                            RapidTriggerEnabled = true,
                            PressSensitivityMm = 0.3,
                            ReleaseSensitivityMm = 0.3,
                            ContinuousRapidTrigger = true,
                        },
                    },
                    new MagneticRtGroup
                    {
                        Id = "grp_space",
                        Name = "空格防误触",
                        ColorHex = "#A78BFA",
                        KeyIds = FilterExisting("space"),
                        Tuning = new MagneticKeyTuning
                        {
                            ActuationMm = 1.6,
                            RapidTriggerEnabled = false,
                            PressSensitivityMm = 0.5,
                            ReleaseSensitivityMm = 0.5,
                        },
                    },
                ],
                SocdPairs =
                [
                    new SocdKeyPair("a", "d", SocdMode.LastInputPriority),
                    new SocdKeyPair("w", "s", SocdMode.LastInputPriority),
                ],
            },

            "apex_movement" => new MagneticRtProfile
            {
                Name = "Apex 身法连跳",
                TargetDeviceId = deviceId,
                LayoutId = layout.LayoutId,
                GlobalDefault = new MagneticKeyTuning
                {
                    ActuationMm = 1.0,
                    RapidTriggerEnabled = false,
                    PressSensitivityMm = 0.3,
                    ReleaseSensitivityMm = 0.3,
                },
                Groups =
                [
                    new MagneticRtGroup
                    {
                        Id = "grp_move",
                        Name = "方向与身法 (WASD/Space/Ctrl/C)",
                        ColorHex = "#38BDF8",
                        KeyIds = FilterExisting("w", "a", "s", "d", "space", "lctrl", "c", "lshift"),
                        Tuning = new MagneticKeyTuning
                        {
                            ActuationMm = 0.4,
                            RapidTriggerEnabled = true,
                            PressSensitivityMm = 0.15,
                            ReleaseSensitivityMm = 0.15,
                            ContinuousRapidTrigger = true,
                        },
                    },
                    new MagneticRtGroup
                    {
                        Id = "grp_loot",
                        Name = "切枪/互动/道具 (1-4/E/G/Tab)",
                        ColorHex = "#FBBF24",
                        KeyIds = FilterExisting("1", "2", "3", "4", "e", "g", "tab"),
                        Tuning = new MagneticKeyTuning
                        {
                            ActuationMm = 0.6,
                            RapidTriggerEnabled = true,
                            PressSensitivityMm = 0.25,
                            ReleaseSensitivityMm = 0.25,
                        },
                    },
                ],
                SocdPairs = [new SocdKeyPair("a", "d", SocdMode.LastInputPriority)],
            },

            "rhythm_osu" => new MagneticRtProfile
            {
                Name = "音游高频连打",
                TargetDeviceId = deviceId,
                LayoutId = layout.LayoutId,
                GlobalDefault = new MagneticKeyTuning
                {
                    ActuationMm = 1.5,
                    RapidTriggerEnabled = false,
                    PressSensitivityMm = 0.5,
                    ReleaseSensitivityMm = 0.5,
                },
                Groups =
                [
                    new MagneticRtGroup
                    {
                        Id = "grp_rhythm",
                        Name = "高频连打区 (Z/X/D/F/J/K)",
                        ColorHex = "#F472B6",
                        KeyIds = FilterExisting("z", "x", "d", "f", "j", "k"),
                        Tuning = new MagneticKeyTuning
                        {
                            ActuationMm = 0.2,
                            RapidTriggerEnabled = true,
                            PressSensitivityMm = 0.1,
                            ReleaseSensitivityMm = 0.1,
                            ContinuousRapidTrigger = true,
                            TopDeadzoneMm = 0.05,
                            BottomDeadzoneMm = 0.05,
                        },
                    },
                ],
            },

            _ => new MagneticRtProfile
            {
                Name = "日常办公防误触",
                TargetDeviceId = deviceId,
                LayoutId = layout.LayoutId,
                GlobalDefault = new MagneticKeyTuning
                {
                    ActuationMm = 1.8,
                    RapidTriggerEnabled = false,
                    PressSensitivityMm = 0.5,
                    ReleaseSensitivityMm = 0.5,
                    ContinuousRapidTrigger = false,
                    TopDeadzoneMm = 0.2,
                    BottomDeadzoneMm = 0.2,
                },
            },
        };
    }

    public static string FormatTuningShort(MagneticKeyTuning t)
        => t.RapidTriggerEnabled
            ? string.Create(CultureInfo.InvariantCulture, $"AP {t.ActuationMm:0.0}mm · RT {t.PressSensitivityMm:0.0}/{t.ReleaseSensitivityMm:0.0}mm")
            : string.Create(CultureInfo.InvariantCulture, $"AP {t.ActuationMm:0.0}mm · RT 关");
}
