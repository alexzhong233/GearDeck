using GearDeck.Core;
using GearDeck.Core.Models;
using GearDeck.Core.Providers;
using GearDeck.Core.Services;
using Xunit;

namespace GearDeck.Tests;

/// <summary>CompX / WLmouse 双模归一、DPI 档位及 Page4 板载宏字节码编解码测试。</summary>
public class CompXProtocolTests
{
    [Fact]
    public void Unify_WlmouseV2AndG_DualMode_MergesIntoCanonicalWirelessCards()
    {
        var raw = new List<PeripheralDevice>
        {
            new()
            {
                Id = "wlmouse:A856:rf",
                VendorId = 0x36A7, ProductId = 0xA856,
                Name = "WLMOUSE Beast X V2",
                Kind = DeviceKind.Mouse, Provider = "WLmouse",
                Connected = true, IsSleeping = true, Transport = "2.4G", State = BatteryState.Unknown,
            },
            new()
            {
                Id = "wlmouse:A857:usb",
                VendorId = 0x36A7, ProductId = 0xA857,
                Name = "WLMOUSE Beast X V2 Wired",
                Kind = DeviceKind.Mouse, Provider = "WLmouse",
                Connected = true, Transport = "USB", BatteryPercent = 76, State = BatteryState.Charging,
            },
            new()
            {
                Id = "wlmouse:A860:rf",
                VendorId = 0x36A7, ProductId = 0xA860,
                Name = "WLMOUSE Beast G",
                Kind = DeviceKind.Mouse, Provider = "WLmouse",
                Connected = true, IsSleeping = true, Transport = "2.4G", State = BatteryState.Unknown,
            },
            new()
            {
                Id = "wlmouse:A861:usb",
                VendorId = 0x36A7, ProductId = 0xA861,
                Name = "WLMOUSE Beast G Wired",
                Kind = DeviceKind.Mouse, Provider = "WLmouse",
                Connected = true, Transport = "USB", BatteryPercent = 91, State = BatteryState.Normal,
            },
        };

        var result = DeviceUnifier.Unify(raw);

        Assert.Equal(2, result.Devices.Count);
        var v2 = Assert.Single(result.Devices, d => d.Id == "wlmouse:A856:rf");
        Assert.Equal("WLMOUSE Beast X V2", v2.Name);
        Assert.Equal("USB 充电中", v2.Transport);
        Assert.Equal(76, v2.BatteryPercent);
        Assert.Equal("wlmouse:A857:usb", result.ActiveTransportRouting["wlmouse:A856:rf"]);

        var g = Assert.Single(result.Devices, d => d.Id == "wlmouse:A860:rf");
        Assert.Equal("WLMOUSE Beast G", g.Name);
        Assert.Equal("USB 有线", g.Transport);
        Assert.Equal(91, g.BatteryPercent);
        Assert.Equal("wlmouse:A861:usb", result.ActiveTransportRouting["wlmouse:A860:rf"]);
    }

    [Fact]
    public void DecodeDpiStages_Preserves42000And50000Tiers()
    {
        byte[] payload =
        [
            0x01, 0x02,
            0xA4, 0x10, 0xA4, 0x10, // 42000 / 42000
            0xC3, 0x50, 0xC3, 0x50, // 50000 / 50000
        ];

        var stages = CompXPageProtocol.DecodeDpiStages(payload);

        Assert.Equal(2, stages.Count);
        Assert.Equal((42000, 42000), stages[0]);
        Assert.Equal((50000, 50000), stages[1]);
    }

    [Fact]
    public void EncodeOnboardMacroBytes_EncodesModifiersMouseWheelAndVariableDelays()
    {
        var macro = new OnboardMacroDefinition
        {
            Steps =
            [
                new MacroStep { KeyCode = 0xE0, IsPress = true },                              // Ctrl down
                new MacroStep { KeyCode = 0x06, IsPress = true, DelayMs = 120 },              // C down + 120ms
                new MacroStep { KeyCode = HidKeyCatalog.MouseLeftCode, IsPress = true },       // mouse mask 0x01
                new MacroStep { KeyCode = HidKeyCatalog.MouseRightCode, IsPress = true },      // mouse mask 0x03
                new MacroStep { KeyCode = HidKeyCatalog.MouseLeftCode, IsPress = false },      // mouse mask 0x02
                new MacroStep { KeyCode = HidKeyCatalog.MouseWheelUpCode, IsPress = true },
                new MacroStep { KeyCode = HidKeyCatalog.MouseWheelDownCode, IsPress = true, DelayMs = 500 },
                new MacroStep { KeyCode = 0x06, IsPress = false },                            // C up
                new MacroStep { DelayMs = 70_000 },                                           // 3-byte delay
                new MacroStep { DelayMs = 20_000_000 },                                       // 4-byte delay
                new MacroStep { KeyCode = 0xE0, IsPress = false },                            // Ctrl up
            ],
        };

        byte[] expected =
        [
            0x09, 0x01,                     // modifier press + Ctrl bit
            0x02, 0x06, 0x20, 0x78,         // key press + C + 120ms
            0x01, 0x01,                     // mouse mask = left
            0x01, 0x03,                     // mouse mask = left + right
            0x01, 0x02,                     // mouse mask = right
            0x10, 0x01,                     // wheel up
            0x10, 0xFF, 0x21, 0x01, 0xF4,   // wheel down + 500ms (2-byte big-endian delay)
            0x03, 0x06,                     // key release + C
            0x22, 0x01, 0x11, 0x70,         // 70000ms (3-byte big-endian delay)
            0x23, 0x01, 0x31, 0x2D, 0x00,   // 20000000ms (4-byte big-endian delay)
            0x0A, 0x01,                     // modifier release + Ctrl bit
        ];

        Assert.Equal(expected, CompXPageProtocol.EncodeOnboardMacroBytes(macro));
    }

    [Fact]
    public void DecodeButtonBinding_MacroFunctionIds_AreOneBased()
    {
        Assert.Equal("板载宏 #1", CompXPageProtocol.DecodeButtonBinding(0x10, [0x00, 0x01, 0x01]));
        Assert.Equal("板载宏 #2", CompXPageProtocol.DecodeButtonBinding(0x11, [0x00, 0x02]));
        Assert.Equal("板载宏 #4", CompXPageProtocol.DecodeButtonBinding(0x12, [0x00, 0x04]));
    }

    [Fact]
    public void ParsePairedMouseVidPid_DecodesDonglePairingFrame()
    {
        var parsed = CompXPageProtocol.ParsePairedMouseVidPid([0x02, 0x01, 0x37, 0xB0, 0x00, 0x42]);
        Assert.Equal(((ushort)0x37B0, (ushort)0x0042), parsed);
        Assert.Null(CompXPageProtocol.ParsePairedMouseVidPid([0x02, 0x00, 0x00, 0x00, 0x00, 0x00]));
    }

    [Fact]
    public void Unify_LamzuOrcus_DualModeWithCrystal8KDongle_MergesIntoOneCard()
    {
        var raw = new List<PeripheralDevice>
        {
            new()
            {
                Id = "lamzu:37B0-0036",
                VendorId = 0x37B0, ProductId = 0x0036,
                Name = "Lamzu Orcus 8K",
                Kind = DeviceKind.Mouse, Provider = "Lamzu",
                Connected = true, IsSleeping = true, Transport = "2.4G", State = BatteryState.Unknown,
            },
            new()
            {
                Id = "lamzu:37B0-0042",
                VendorId = 0x37B0, ProductId = 0x0042,
                Name = "LAMZU ORCUS",
                Kind = DeviceKind.Mouse, Provider = "Lamzu",
                Connected = true, Transport = "USB", BatteryPercent = 100, State = BatteryState.Charging,
            },
        };

        var result = DeviceUnifier.Unify(raw);

        var card = Assert.Single(result.Devices);
        Assert.Equal("lamzu:37B0-0036", card.Id);
        Assert.Equal("USB 充电中", card.Transport);
        Assert.Equal(100, card.BatteryPercent);
        Assert.Equal("lamzu:37B0-0042", result.ActiveTransportRouting["lamzu:37B0-0036"]);
    }

    [Fact]
    public void DeviceImageRuleMatcher_LamzuOrcus_MatchesExactOrcusImageInsteadOfMayaX()
    {
        var rulesPath = Path.Combine(AppContext.BaseDirectory, "Assets", "device-images.json");
        if (!File.Exists(rulesPath))
            rulesPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GearDeck.Desktop", "Assets", "device-images.json"));

        var manifest = DeviceImageRuleMatcher.ParseManifest(File.ReadAllText(rulesPath));

        var wired = new PeripheralDevice
        {
            Id = "lamzu:37B0-0042", VendorId = 0x37B0, ProductId = 0x0042,
            Name = "LAMZU ORCUS", Kind = DeviceKind.Mouse, Provider = "Lamzu", Connected = true,
        };
        var wireless = new PeripheralDevice
        {
            Id = "lamzu:37B0-0036", VendorId = 0x37B0, ProductId = 0x0036,
            Name = "Lamzu Orcus 8K", Kind = DeviceKind.Mouse, Provider = "Lamzu", Connected = true,
        };

        var mWired = DeviceImageRuleMatcher.MatchRule(wired, manifest.Rules);
        var mWireless = DeviceImageRuleMatcher.MatchRule(wireless, manifest.Rules);

        Assert.StartsWith("lamzu_orcus_", mWired.Rule?.Id);
        Assert.Equal("lamzu_inca_ergo", mWired.PresetId);
        Assert.Equal("https://www.lamzu.net/Config/ORCUS/Device_1.png", mWired.CloudUrl);
        Assert.Equal("lamzu_orcus_name", mWireless.Rule?.Id);
        Assert.Equal("lamzu_inca_ergo", mWireless.PresetId);
        Assert.Equal("https://www.lamzu.net/Config/ORCUS/Device_1.png", mWireless.CloudUrl);
    }
}
