namespace GearDeck.Core.Services;

public readonly record struct DualModeVidPair(ushort VendorId, ushort WiredPid, ushort WirelessPid);

public readonly record struct CrossVidDualModePair(
    ushort WiredVid,
    ushort WiredPid,
    ushort WirelessVid,
    ushort WirelessPid);

/// <summary>
/// 统一双模外设 VID/PID 映射注册表：集中维护有线端与 2.4G/蓝牙无线端映射关系，
/// 供 <see cref="DeviceUnifier"/> 与各品牌 Provider 复用。
/// </summary>
public static class DeviceRegistry
{
    public static readonly IReadOnlyList<DualModeVidPair> DualModePairs =
    [
        // Logitech
        new(0x046D, 0xC0A9, 0xC54F), // PRO X3 SUPERSTRIKE (USB vs LIGHTSPEED 2.4G)
        new(0x046D, 0xC09B, 0xC54D), // PRO X SUPERLIGHT 2 (GPW3, USB vs LIGHTSPEED 2.4G)
        new(0x046D, 0xC0A0, 0xC54D), // PRO X SUPERLIGHT 2 DEX (GPW3 鹰眼, USB vs LIGHTSPEED 2.4G)
        new(0x046D, 0xC094, 0xC547), // PRO X SUPERLIGHT (GPW2, USB vs LIGHTSPEED 2.4G)

        // Razer
        new(0x1532, 0x00C0, 0x00C1), // Viper V3 Pro
        new(0x1532, 0x00B6, 0x00B7), // DeathAdder V3 Pro
        new(0x1532, 0x00A5, 0x00A6), // Viper V2 Pro
        new(0x1532, 0x00AA, 0x00AB), // Basilisk V3 Pro
        new(0x1532, 0x00B2, 0x00B3), // DeathAdder V3 HyperSpeed
        new(0x1532, 0x007A, 0x007B), // Viper Ultimate
        new(0x1532, 0x007C, 0x007D), // DeathAdder V2 Pro
        new(0x1532, 0x0086, 0x0088), // Basilisk Ultimate

        // Angry Miao
        new(0x0E8D, 0x0880, 0x0703), // AM Infinity .97
        new(0x0E8D, 0x0881, 0x0704), // AM Infinity .100R2
        new(0x3151, 0x402A, 0x5007), // AM Infinity Mouse (AM30)
        new(0x3151, 0x3010, 0x5007), // AM Infinity Wired vs Dongle

        // AULA
        new(0x38A6, 0x2F0C, 0x2F1A), // AULA 昆仑 L5 Ultra
        new(0x258A, 0x0136, 0x0138), // AULA SC380 Pro

        // Teevolution
        new(0x3554, 0xF522, 0xF523), // Teevolution Terra Pro (USB vs RapidSync 2.4G)

        // Vancer
        new(0x258A, 0x002E, 0x002F), // Vancer Gretxa 惊雷鲨 (USB vs 2.4G)

        // ROG
        new(0x0B05, 0x1B78, 0x1B7A), // ROG 游侠 2 RX 98 无线
        new(0x0B05, 0x1AAE, 0x1AB0), // ROG 游侠 2 98 无线
        new(0x0B05, 0x1B04, 0x1B06), // ROG 魔导士 RX Low Profile
        new(0x0B05, 0x193C, 0x193E), // ROG Falchion
        new(0x0B05, 0x1A83, 0x1A85), // ROG Azoth
        new(0x0B05, 0x1B3F, 0x1B42), // ROG Azoth Extreme
        new(0x0B05, 0x1CEF, 0x1CF1), // ROG Azoth Extreme SE
        new(0x0B05, 0x1C24, 0x1C25), // ROG Azoth X
        new(0x0B05, 0x1B63, 0x1B65), // ROG Harpe Ace Mini
        new(0x0B05, 0x1A92, 0x1A94), // ROG Harpe Ace Aim Lab
        new(0x0B05, 0x1B16, 0x1B1A), // ROG Keris II Ace
        new(0x0B05, 0x1B18, 0x1B1A), // ROG Keris II Ace
        new(0x0B05, 0x1A66, 0x1A68), // ROG Keris Wireless Aimpoint
        new(0x0B05, 0x1A66, 0x1A6A), // ROG Keris Wireless Aimpoint
        new(0x0B05, 0x1C0C, 0x1C0E), // ROG Keris II Origin
        new(0x0B05, 0x1A70, 0x1A72), // ROG Gladius III Aimpoint
        new(0x0B05, 0x197D, 0x197F), // ROG Gladius III Wireless
        new(0x0B05, 0x1A18, 0x1A1A), // ROG Chakram X

        // Lamzu
        new(0x37B0, 0x0005, 0x000C), // Lamzu Tachi
        new(0x37B0, 0x0007, 0x0008), // Lamzu Paro
        new(0x37B0, 0x0007, 0x000E), // Lamzu Paro Aurora
        new(0x37B0, 0x0009, 0x000A), // Lamzu Inca
        new(0x37B0, 0x0009, 0x0010), // Lamzu Inca 8K
        new(0x37B0, 0x0011, 0x0015), // Lamzu Maya 8K
        new(0x37B0, 0x0017, 0x001B), // Lamzu Thorn 8K
        new(0x37B0, 0x0021, 0x0023), // Lamzu Thorn V2
        new(0x37B0, 0x0025, 0x0027), // Lamzu Atlantis OG
        new(0x37B0, 0x0028, 0x002A), // Lamzu Atlantis Mini
        new(0x37B0, 0x002C, 0x002E), // Lamzu Maya M
        new(0x37B0, 0x0030, 0x0032), // Lamzu Thorn V2 (54H20)
        new(0x37B0, 0x003A, 0x003B), // Lamzu Maya X (54H20)
        new(0x37B0, 0x003C, 0x0036), // Lamzu Maya (54H20 vs Crystal 8K)
        new(0x37B0, 0x003E, 0x003F), // Lamzu Atlantis Mini (54H20)
        new(0x37B0, 0x0042, 0x0036), // Lamzu Orcus 8K (USB vs Crystal 8K)
        new(0x37B0, 0x0044, 0x0048), // Lamzu Maya X (LM20)
        new(0x37B0, 0x0046, 0x0054), // Lamzu Mini (LM20)
        new(0x37B0, 0x0050, 0x0048), // Lamzu Maya (LM20)
        new(0x37B0, 0x0052, 0x0048), // Lamzu Maya M (LM20)
        new(0x37B0, 0x0056, 0x0048), // Lamzu Orcus V2 (LM20)
        new(0x37B0, 0x005A, 0x0048), // Lamzu Inca V2 (LM20)

        // Darmoshark
        new(0x1915, 0x0814, 0x0801), // Darmoshark AIR28 (USB vs 8KPL 2.4G)

        // WLmouse
        new(0x36A7, 0xA857, 0xA856), // WLmouse Beast X V2 8K (USB vs 8K Receiver)
        new(0x36A7, 0xA861, 0xA860), // WLmouse Beast G 8K (USB vs 8K Receiver)

        // Keychron
        new(0x3434, 0xD09D, 0xD05A), // Keychron G6 HE 8K (USB vs TurboLink 8K Dock)

        // Rapoo
        new(0x24AE, 0x4B21, 0x1B21), // Rapoo VT2 RT MASTER V2 (USB vs 2.4G)
        new(0x24AE, 0x4B21, 0x145A), // Rapoo VT2 RT MASTER V2 (USB vs VPR8 RT MASTER 8K Receiver)
        new(0x24AE, 0x4B20, 0x1B20), // Rapoo VT2 RT V2 (USB vs 2.4G)
        new(0x24AE, 0x4B20, 0x145A), // Rapoo VT2 RT V2 (USB vs VPR8 RT MASTER 8K Receiver)
        new(0x24AE, 0x4B09, 0x1B09), // Rapoo VT2 MAX V2 (USB vs 2.4G)
        new(0x24AE, 0x4675, 0x1475), // Rapoo VT2 MAX MASTER V2 (USB vs 2.4G)
        new(0x24AE, 0x4B0A, 0x1B0A), // Rapoo VT1S MAX V2 (USB vs 2.4G)
        new(0x24AE, 0x4B06, 0x1B06), // Rapoo VT3 MAX V2 (USB vs 2.4G)
        new(0x24AE, 0x4B05, 0x1B05), // Rapoo VT7 MAX V2 (USB vs 2.4G)
        new(0x24AE, 0x4B08, 0x1B08), // Rapoo VT9 MAX V2 (USB vs 2.4G)
        new(0x24AE, 0x4405, 0x1205), // Rapoo VT9 Pro (USB vs 2.4G)
    ];

    public static readonly IReadOnlyList<CrossVidDualModePair> CrossVidDualModePairs =
    [
        // MLOONG
        new(0xA8A4, 0x2255, 0xA8A5, 0x2255), // MX301 PRO / V2
        new(0xA8A4, 0xFB36, 0xA8A5, 0xFB35), // MX301 PRO X

        // LEOBOG
        new(0x258A, 0x010C, 0x3554, 0xFA09), // Hi98C Pro USB-C <-> 2.4G
        new(0x258A, 0x010C, 0x3554, 0xFA07), // Hi98C Pro USB-C <-> Bluetooth
    ];

    public static bool IsKnownTransportPair(ushort wiredVid, ushort wiredPid, ushort wirelessVid, ushort wirelessPid)
    {
        if (wiredVid == wirelessVid)
        {
            foreach (var pair in DualModePairs)
            {
                if (pair.VendorId == wiredVid && pair.WiredPid == wiredPid && pair.WirelessPid == wirelessPid)
                    return true;
            }
        }

        foreach (var pair in CrossVidDualModePairs)
        {
            if (pair.WiredVid == wiredVid && pair.WiredPid == wiredPid &&
                pair.WirelessVid == wirelessVid && pair.WirelessPid == wirelessPid)
                return true;
        }

        return false;
    }

    public static bool IsKnownWiredPid(ushort? vid, ushort? pid)
    {
        if (vid is not { } v || pid is not { } p) return false;
        foreach (var pair in DualModePairs)
        {
            if (pair.VendorId == v && pair.WiredPid == p)
                return true;
        }

        foreach (var pair in CrossVidDualModePairs)
        {
            if (pair.WiredVid == v && pair.WiredPid == p)
                return true;
        }

        return false;
    }

    public static bool IsKnownWirelessPid(ushort? vid, ushort? pid)
    {
        if (vid is not { } v || pid is not { } p) return false;
        foreach (var pair in DualModePairs)
        {
            if (pair.VendorId == v && pair.WirelessPid == p)
                return true;
        }

        foreach (var pair in CrossVidDualModePairs)
        {
            if (pair.WirelessVid == v && pair.WirelessPid == p)
                return true;
        }

        return false;
    }
}
