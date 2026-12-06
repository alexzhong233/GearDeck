using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using GearDeck.Core;
using GearDeck.Core.Models;
using GearDeck.Core.Services;
using SkiaSharp;
using Svg.Skia;

namespace GearDeck.Desktop.Services;

public static partial class DeviceImageService
{
    public static IReadOnlyList<CloudPresetImageItem> CuratedCloudPresets { get; } =
    [
        new("cloud_gpx3", "Logitech PRO X3 SUPERSTRIKE (OpenMouse)", "Logitech", "usb:046d:c54f;usb:046d:c0a9;pro x3;superstrike", "https://img.openmouse.app/logitech-pro-x3-superstrike.png", false),
        new("cloud_gpx_superlight_2", "Logitech G PRO X SUPERLIGHT 2 / GPW3 (OpenMouse)", "Logitech", "usb:046d:c09b;usb:046d:c54d;usb:046d:c0a0;usb:046d:c094;usb:046d:c547;superlight 2;superlight;gpw3;gpw2", "https://img.openmouse.app/logitech-pro-x-superlight-2c.png", false),
        new("cloud_gpw_svg", "Logitech G PRO Wireless (OpenMouse)", "Logitech", "usb:046d:c088;g pro wireless;gpw", "https://img.openmouse.app/logitech-gpro-wireless.png", false),
        new("cloud_g502x", "Logitech G502 X Plus (OpenMouse)", "Logitech", "usb:046d:c08b;usb:046d:c08d;g502", "https://img.openmouse.app/logitech-g502-x-plus.png", false),
        new("cloud_viper_v3", "Razer Viper V3 Pro 毒蝰 V3 Pro (OpenMouse)", "Razer", "usb:1532:00c1;viper v3 pro;viper", "https://img.openmouse.app/razer-viper-v3-pro.png", false),
        new("cloud_dav3_svg", "Razer DeathAdder V3 Series (OpenMouse)", "Razer", "usb:1532:00b6;usb:1532:00b7;deathadder", "https://img.openmouse.app/razer-deathadder-v3.png", false),
        new("cloud_am_97", "Angry Miao AM Infinity .97 怒喵无限鼠标", "Angry Miao", "usb:0e8d:0703;usb:0e8d:0880;usb:35a1:0035;infinity;怒喵", "https://ammaster.angrymiao.com/mouse/assets/device_am35_a-3df1ebac.png", false),
        new("cloud_am_100r2", "Angry Miao AM INFINITY .100R2", "Angry Miao", "usb:0e8d:0704;usb:0e8d:0881;100r2", "https://ammaster.angrymiao.com/mouse/am30r2-mouse.png", false),
        new("cloud_am_30", "Angry Miao AM Infinity Mouse", "Angry Miao", "usb:3151:5007;usb:3151:402a;usb:3151:3010", "https://ammaster.angrymiao.com/mouse/am30-mouse.png", false),
        new("cloud_aula_l5", "AULA 狼蛛昆仑 L5 Ultra", "AULA", "usb:38a6:2f1a;usb:38a6:2f0c;usb:258a:0138;狼蛛;昆仑", "https://cdn2.aulacn.com/storage/20261015/UGa1792055906WIAjQC.jpg", false),
        new("cloud_wlmouse", "WLmouse Beast Series (OpenMouse)", "WLmouse", "usb:36a7:a856;usb:36a7:a857;usb:36a7:a860;usb:36a7:a861;beast;wlmouse;万灵", "https://img.openmouse.app/wlmouse-beast-g.png", false),
        new("cloud_lamzu_orcus", "Lamzu Orcus 兰族冥神", "Lamzu", "usb:37b0:0042;usb:37b0:0036;orcus;冥神", "https://www.lamzu.net/Config/ORCUS/Device_1.png", false),
        new("cloud_lamzu", "Lamzu Maya X Series (OpenMouse)", "Lamzu", "usb:373e:;usb:37b0:;lamzu;maya;inca;兰族", "https://img.openmouse.app/lamzu-maya-x.png", false),
        new("cloud_pulsar_x2", "Pulsar X2 V2 / X2H Series (OpenMouse)", "Pulsar", "usb:3710:;usb:25a7:;pulsar;x2v2;x2h;xlite", "https://img.openmouse.app/pulsar-x2-v2.png", false),
        new("cloud_egg_xm2", "Endgame Gear XM2 8K / WE (OpenMouse)", "Endgame Gear", "usb:3367:;endgame;xm2;op1", "https://img.openmouse.app/endgame-gear-xm2-8k.png", false),
        new("cloud_finalmouse_ulx", "Finalmouse ULX Series (OpenMouse)", "Finalmouse", "usb:361d:;finalmouse;ulx;starlight", "https://img.openmouse.app/finalmouse-ulx.png", false),
        new("cloud_rapoo_vt2_rt_master_v2", "Rapoo VT2 RT MASTER V2 (Official)", "Rapoo", "usb:24ae:4b21;usb:24ae:1b21;usb:24ae:145a;usb:24ae:4b20;usb:24ae:1b20;vt2 rt master;vt2 rt;雷柏", "https://hid.rapoo.cn/AHUB_WEB/dist/manifests/VT2%20RT%20MASTER%20V2/thumb_First_Light.png", false),
        new("cloud_rog_harpe", "ASUS ROG Harpe Ace / 鼠标 (Piper)", "ROG", "usb:0b05:1ace;usb:0b05:;rog;harpe;keris", $"{PiperSvgBaseUrl}asus-rog-harpe-wireless.svg", true),
        new("cloud_rog_scope_98", "ROG 游侠 2 RX 98 无线键盘", "ROG", "usb:0b05:1b7a;usb:0b05:1b78;游侠;scope", "https://press.asus.com/assets/w_640,h_640/172952e2-c635-4e01-b4a0-5634dd55142b/ROG%20Strix%20Scope%20II%2096%20Wireless%2001.png", false),
        new("cloud_rog_falchion", "ROG 魔导士 Ace HFX 75", "ROG", "usb:0b05:1c7d;魔导士;falchion", "https://dlcdnwebimgs.asus.com/gain/21597AB2-8BDD-4E12-83EC-45C6B2DC9B03/w717/h525/fwebp", false),
        new("cloud_rog_delta2", "ROG Delta II 棱镜 2 无线耳机", "ROG", "usb:0b05:1afa;delta", "https://press.asus.com/assets/w_640,h_640/b15882bc-d8fe-4638-98ea-01c66296de9b/A701_2400x2400_1.png", false),
        new("cloud_steelseries_mouse", "SteelSeries Aerox / Sensei (Piper)", "SteelSeries", "usb:1038:;steelseries;aerox;rival;sensei", $"{PiperSvgBaseUrl}steelseries-sensei310.svg", true),
        new("cloud_sony_buds", "Sony INZONE Buds WF-G700N", "Sony", "usb:054c:0ec2;inzone;sony;wf-g700n", "https://helpguide.sony.net/mdr/2977/v1/en/contents/image/i0010_wfg700n.png", false),
        new("cloud_apex5", "飞智八爪鱼 5 (Flydigi Apex 5)", "Flydigi", "usb:37d7:2501;usb:37d7:6001;apex 5;八爪鱼 5;cd2", "https://cdn.jsdelivr.net/gh/ReynArts/ApexSenseBridge@main/assets/controller-apex5.png", false),
        new("cloud_apex6", "飞智八爪鱼 6 Pro (Flydigi Apex 6 Pro)", "Flydigi", "usb:37d7:2502;apex 6;八爪鱼 6", "https://cdn.jsdelivr.net/gh/ReynArts/ApexSenseBridge@main/assets/controller-apex6-pro.png", false),
        new("cloud_apex4", "飞智八爪鱼 4 (Flydigi Apex 4)", "Flydigi", "usb:04b4:2412;apex 4;八爪鱼 4", "https://cdn.jsdelivr.net/gh/ReynArts/ApexSenseBridge@main/assets/controller-apex4.png", false),
        new("cloud_keychron_g6_he", "Keychron G6 HE 8K (Official White)", "Keychron", "usb:3434:d09d;g6 he;keychron g6", "https://launcher.keychron.com/static/device/875876509/image/01a0cc49-036c-7548-a27d-f494665d7dfc.png", false),
        new("cloud_keychron_turbolink", "Keychron TurboLink 8K (Official)", "Keychron", "usb:3434:d05a;turbolink", "https://launcher.keychron.com/static/device/875876442/image/01a08946-704c-709d-a8bc-57681c5beb8a.png", false),
        new("cloud_wooting_kb", "Wooting / Keychron Custom Keyboard (Piper)", "Keyboard", "usb:31e3:;usb:3434:;wooting;keychron;nuphy;drunkdeer", $"{PiperSvgBaseUrl}logitech-g-pro-keyboard.svg", true),
        new("cloud_mloong_mx301", "MLOONG MX301 PRO", "MLOONG", "usb:a8a5:2255;mloong;mx301;mx-301", "https://hub.mloongplanet.com/old/mx-301.webp", false),
        new("cloud_leobog_hi98", "LEOBOG Hi98 / Hi98C Pro", "LEOBOG", "usb:3554:fa09;leobog;hi98;hi98c", "https://cdn.shopify.com/s/files/1/0607/1563/0808/files/Leobog-Hi98-hi98c-pro-Wireless-aluminum-trimode-Mechanical-Keyboard-assembled-blue-buy_7c0463f4-af7f-4b5c-8609-63b1f22c1252.png?v=1761868124", false),
        new("cloud_darmoshark_air28", "Darmoshark AIR28 达摩鲨", "Darmoshark", "usb:1915:0814;usb:1915:0801;darmoshark;air28;8kpl", "https://launcher.keychron.com/static/device/908984067/image/01a1668c-b8f7-7578-95fa-68f1726623d0.png", false),
        new("cloud_teevolution_terra_pro", "Teevolution Terra Pro (OpenMouse)", "Teevolution", "usb:3554:f522;usb:3554:f523;teevolution;terra;rapidsync", "https://img.openmouse.app/teevolution-terra-pro.png", false),
        new("cloud_vancer_gretxa", "Vancer Gretxa 惊雷鲨 (Pearl White)", "Vancer", "usb:258a:002e;usb:258a:002f;vancer;gretxa;惊雷鲨", "https://yuki.gg/cdn/shop/products/Gretxa-White_TOP.jpg?v=1635568665&width=1428", false),
        new("cloud_dualsense", "PlayStation DualSense / DS5Dongle", "Sony", "usb:054c:0ce6;dualsense;ds5dongle", "https://gmedia.playstation.com/is/image/SIEPDC/dualsense-controller-product-thumbnail-01-en-14sep21?fmt=png-alpha&wid=512", false),
        new("cloud_dualsense_edge", "PlayStation DualSense Edge", "Sony", "usb:054c:0df2;dualsense edge;ds5dongle", "https://gmedia.playstation.com/is/image/SIEPDC/dualsense-edge-listing-thumb-01-en-23aug22?fmt=png-alpha&wid=512", false),
    ];

    private static readonly HashSet<string> LegacyDeprecatedBuiltInRuleIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "wlmouse_beast_g",
        "aula_sc380",
        "wlmouse_family",
        "atk_family",
        "vxe_family",
        "razer_family",
        "logitech_family",
        "flydigi_cd2_kw",
        "fallback_headset_sony",
        "fallback_kb_75",
    };

    /// <summary>
    /// 直接读写 App.Settings.Current；单元测试等无宿主环境时回退到独立 sidecar 文件。
    /// </summary>
    private static class SettingsBridge
    {
        private static readonly string SidecarPath = Path.Combine(AppDataDir, "device-image-settings.json");
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
        };
        private static SidecarState? _sidecar;

        private static AppSettings? Current => App.Settings?.Current;

        public static IDictionary<string, string> StringMap(string name)
        {
            if (Current is { } s)
            {
                return name switch
                {
                    "AutoCloudDeviceImages" => s.AutoCloudDeviceImages,
                    _ => s.DeviceImageOverrides,
                };
            }
            return Sidecar().Map(name);
        }

        public static string Text(string name)
        {
            if (Current is { } s)
            {
                return name switch
                {
                    "CustomCloudGalleryManifestUrl" => s.CustomCloudGalleryManifestUrl,
                    "GitHubMirrorUrl" => s.GitHubMirrorUrl,
                    "UpdateRepoSlug" => s.UpdateRepoSlug,
                    _ => "",
                };
            }
            return Sidecar().Text(name);
        }

        public static void SaveChanges()
        {
            if (App.Settings != null)
            {
                App.Settings.Save();
                return;
            }
            SaveSidecar();
        }

        private static SidecarState Sidecar()
        {
            if (_sidecar != null) return _sidecar;
            try
            {
                _sidecar = File.Exists(SidecarPath)
                    ? JsonSerializer.Deserialize<SidecarState>(File.ReadAllText(SidecarPath), JsonOpts) ?? new SidecarState()
                    : new SidecarState();
            }
            catch
            {
                _sidecar = new SidecarState();
            }
            _sidecar.Normalize();
            return _sidecar;
        }

        private static void SaveSidecar()
        {
            try
            {
                var state = Sidecar();
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllText(SidecarPath, JsonSerializer.Serialize(state, JsonOpts));
            }
            catch { }
        }

        private sealed class SidecarState
        {
            public Dictionary<string, string> DeviceImageOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> AutoCloudDeviceImages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public string CustomCloudGalleryManifestUrl { get; set; } = "";
            public string GitHubMirrorUrl { get; set; } = "";
            public string UpdateRepoSlug { get; set; } = DefaultAssetsRepoSlug;

            public void Normalize()
            {
                DeviceImageOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                AutoCloudDeviceImages ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                CustomCloudGalleryManifestUrl ??= "";
                GitHubMirrorUrl ??= "";
                if (string.IsNullOrWhiteSpace(UpdateRepoSlug))
                    UpdateRepoSlug = DefaultAssetsRepoSlug;
            }

            public Dictionary<string, string> Map(string name) => name switch
            {
                "AutoCloudDeviceImages" => AutoCloudDeviceImages,
                _ => DeviceImageOverrides,
            };

            public string Text(string name) => name switch
            {
                "CustomCloudGalleryManifestUrl" => CustomCloudGalleryManifestUrl,
                "GitHubMirrorUrl" => GitHubMirrorUrl,
                "UpdateRepoSlug" => UpdateRepoSlug,
                _ => "",
            };
        }
    }
}
