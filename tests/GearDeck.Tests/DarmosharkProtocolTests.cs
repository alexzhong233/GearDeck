using GearDeck.Core.Models;
using GearDeck.Core.Providers;
using GearDeck.Core.Services;
using Xunit;

public class DarmosharkProtocolTests
{
    [Fact]
    public void FrameChecksumAndNormalize_WiredAndWireless()
    {
        var wired = DarmosharkProtocol.BuildStateQuery(false);
        var wireless = DarmosharkProtocol.BuildStateQuery(true);
        Assert.Equal(64, wired.Length);
        Assert.Equal(64, wireless.Length);
        Assert.Equal(0x01, wired[0]);
        Assert.Equal(0x41, wireless[0]); // 0x01 | 0x40
        Assert.True(DarmosharkProtocol.IsValidChecksum(wired));
        Assert.True(DarmosharkProtocol.IsValidChecksum(wireless));

        var report = DarmosharkProtocol.PrependReportIdZero(wired);
        Assert.Equal(65, report.Length);
        Assert.Equal(0x00, report[0]);
        Assert.Equal(wired, report.AsSpan(1).ToArray());

        var normalized = DarmosharkProtocol.NormalizeReply(report);
        Assert.NotNull(normalized);
        Assert.Equal(64, normalized!.Length);
        Assert.Equal(wired, normalized);
        Assert.Same(wired, DarmosharkProtocol.NormalizeReply(wired));
    }

    [Fact]
    public void ParseState_RealAir28ReceiverOfflineAndWiredCharging()
    {
        // 实机抓包：8KPL 接收器离线帧 01 00 87 03 00 06 15 19 14 08 ... C6
        var offline = FromCapture("01008703000615191408");
        Assert.Equal((byte)0xC6, offline[63]);
        Assert.True(DarmosharkProtocol.IsValidChecksum(offline));
        var s = DarmosharkProtocol.ParseState(offline);
        Assert.NotNull(s);
        Assert.True(s!.IsDmsV2);
        Assert.False(s.IsOnline);
        Assert.Equal(6, s.ReportRateMax);
        Assert.Equal(DarmosharkProtocol.VidNordic, s.PairedVid);
        Assert.Equal((ushort)0x0814, s.PairedPid);
        Assert.Null(s.BatteryPercent);
        Assert.Equal("Darmoshark AIR28", DarmosharkProtocol.ResolveModelName(
            DarmosharkProtocol.VidNordic, DarmosharkProtocol.Pid8kplReceiver, s.PairedPid, "8KPL Receiver"));

        // 实机抓包：AIR28 有线充电帧
        var charging = FromCapture("01009A010106151914080148000120032003");
        Assert.True(DarmosharkProtocol.IsValidChecksum(charging));
        var c = DarmosharkProtocol.ParseState(charging);
        Assert.NotNull(c);
        Assert.True(c!.IsDmsV2);
        Assert.True(c.IsOnline);
        Assert.Equal(72, c.BatteryPercent);
        Assert.Equal(BatteryState.Charging, DarmosharkProtocol.ToBatteryState(c.ChargeRaw, c.BatteryPercent));
        Assert.Equal(0, c.Profile);
    }

    [Fact]
    public void ParseAndWriteSensor_PreservesRgbBytes()
    {
        // 实机抓包：传感器帧（5 档 DPI 400/800/1600/3200/4800）
        var raw = FromCapture(
            "0400B601000001000001000100011F900190012003200340064006800C800CC012C012" +
            "00000000FF00000000FF00FF00FF00FFFFFF");
        var sensor = DarmosharkProtocol.ParseSensor(raw);
        Assert.NotNull(sensor);
        Assert.Equal(5, sensor!.DpiCount);
        Assert.Equal(1, sensor.DpiStage);
        Assert.True(sensor.MotionSync);
        Assert.Equal((byte)1, sensor.Lod);
        var expectedStages = new (int X, int Y)[]
        {
            (400, 400), (800, 800), (1600, 1600), (3200, 3200), (4800, 4800),
        };
        Assert.Equal(expectedStages.Length, sensor.DpiStages.Count);
        for (int i = 0; i < expectedStages.Length; i++)
            Assert.Equal(expectedStages[i], sensor.DpiStages[i]);

        var stages = new List<(int X, int Y)>(sensor.DpiStages);
        stages[1] = (1200, 1200);
        var write = DarmosharkProtocol.BuildSensorWriteFrame(raw, new DarmosharkProtocol.DarmosharkSensorUpdate
        {
            DpiStages = stages,
            MaxSpeed = true,
        });
        Assert.Equal(0x04, write[0]);
        Assert.Equal(DarmosharkProtocol.LenSensorWrite, write[2]); // 0xBC
        Assert.Equal(DarmosharkProtocol.SubSensorWrite, write[3]); // 0x02
        Assert.True(DarmosharkProtocol.IsValidChecksum(write));
        Assert.Equal(1200, write[19] | (write[20] << 8));
        Assert.Equal(1200, write[21] | (write[22] << 8));
        for (int i = 39; i <= 53; i++) Assert.Equal(raw[i], write[i]); // RGB 原样保留
        for (int i = 9; i <= 10; i++) Assert.Equal(raw[i], write[i]);  // 保留字段原样保留

        var reparsed = DarmosharkProtocol.ParseSensor(write);
        Assert.NotNull(reparsed);
        Assert.True(reparsed!.MaxSpeed);
        Assert.Equal(1200, reparsed.DpiStages[1].X);
        Assert.Equal(1200, reparsed.DpiStages[1].Y);
    }

    [Fact]
    public void ParseAndWriteSystem_PreservesTrailingBytes()
    {
        // 实机抓包：系统帧（Sleep=60、BleSleep=60、1000Hz、Debounce=4）
        var raw = FromCapture("040099033C003C000304000101010000F0013F");
        var sys = DarmosharkProtocol.ParseSystem(raw);
        Assert.NotNull(sys);
        Assert.Equal(60, sys!.Sleep);
        Assert.Equal(60, sys.BleSleep);
        Assert.Equal(1000, sys.PollingRateHz);
        Assert.Equal((byte)4, sys.Debounce);

        var write = DarmosharkProtocol.BuildSystemWriteFrame(raw, new DarmosharkProtocol.DarmosharkSystemUpdate
        {
            Sleep = 300,
            RateCode = 6, // 8000 Hz
        });
        Assert.Equal(0x04, write[0]);
        Assert.Equal(DarmosharkProtocol.LenSystemWrite, write[2]); // 0x90
        Assert.Equal(DarmosharkProtocol.SubSystemWrite, write[3]); // 0x04
        Assert.True(DarmosharkProtocol.IsValidChecksum(write));
        Assert.Equal(300, write[4] | (write[5] << 8));
        Assert.Equal(300, write[6] | (write[7] << 8)); // bleSleep 同步写入
        Assert.Equal((byte)6, write[8]);
        for (int i = 10; i <= 19; i++) Assert.Equal(raw[i], write[i]); // 尾部原样保留

        var reparsed = DarmosharkProtocol.ParseSystem(write);
        Assert.NotNull(reparsed);
        Assert.Equal(300, reparsed!.Sleep);
        Assert.Equal(300, reparsed.BleSleep);
        Assert.Equal(8000, reparsed.PollingRateHz);
    }

    [Fact]
    public void KeyBindingParseAndEncode_AllSevenSlots()
    {
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 10, 11 }, DarmosharkProtocol.KeySlots);

        var cases = new (byte[] Bytes, string Label)[]
        {
            ([0x01, 0x00, 0xF4, 0x00], "后退"),
            ([0x01, 0x00, 0xF3, 0x00], "前进"),
            ([0x01, 0x00, 0xF8, 0x01], "滚轮向上"),
            ([0x01, 0x00, 0xF8, 0xFF], "滚轮向下"),
            ([0x07, 0x00, 0x03, 0x00], "DPI 循环"),
            ([0x00, 0x00, 0x00, 0x00], "禁用"),
            ([0x09, 0x00, 0x02, 0x00], "板载宏 #2"),
        };

        foreach (var slot in DarmosharkProtocol.KeySlots)
        {
            foreach (var (bytes, label) in cases)
            {
                var reply = new byte[64];
                bytes.CopyTo(reply, 5);
                Assert.Equal(bytes, DarmosharkProtocol.ParseKeyAction(reply));
                Assert.Equal(label, DarmosharkProtocol.FormatKeyAction(bytes));

                var write = DarmosharkProtocol.BuildKeyWriteFrame(slot, bytes[0], bytes[1], bytes[2], bytes[3]);
                Assert.True(DarmosharkProtocol.IsValidChecksum(write));
                Assert.Equal((byte)slot, write[4]);
                Assert.Equal(bytes, write[5..9]);
            }
        }

        Assert.True(DarmosharkProtocol.TryEncodeKeyAction("后退", out var encoded));
        Assert.Equal(new byte[] { 0x01, 0x00, 0xF4, 0x00 }, encoded);
    }

    [Fact]
    public void DeviceUnifier_MergesAir28WiredAnd8kplReceiver()
    {
        var usb = new PeripheralDevice
        {
            Id = "darmoshark:1915-0814",
            VendorId = 0x1915,
            ProductId = 0x0814,
            Name = "Darmoshark AIR28",
            Kind = DeviceKind.Mouse,
            Provider = "DARMOSHARK",
            Connected = true,
            Transport = "USB",
            BatteryPercent = 72,
            State = BatteryState.Charging,
        };
        var receiver = new PeripheralDevice
        {
            Id = "darmoshark:1915-0801",
            VendorId = 0x1915,
            ProductId = 0x0801,
            Name = "Darmoshark AIR28",
            Kind = DeviceKind.Mouse,
            Provider = "DARMOSHARK",
            Connected = true,
            IsSleeping = true,
            Transport = "2.4G",
            BatteryPercent = null,
        };

        var result = DeviceUnifier.Unify([usb, receiver]);
        var merged = Assert.Single(result.Devices);
        Assert.Equal("Darmoshark AIR28", merged.Name);
        Assert.Equal("USB 充电中", merged.Transport);
        Assert.Equal(72, merged.BatteryPercent);
        Assert.Equal(BatteryState.Charging, merged.State);
        Assert.Equal("darmoshark:1915-0814", result.ActiveTransportRouting["darmoshark:1915-0801"]);
    }

    [Fact]
    public void CatalogImageAndDriverLinks_MatchAir28()
    {
        var dev = new PeripheralDevice
        {
            Id = "darmoshark:1915-0814",
            VendorId = 0x1915,
            ProductId = 0x0814,
            Name = "Darmoshark AIR28",
            Kind = DeviceKind.Mouse,
            Provider = "DARMOSHARK",
        };
        var links = VendorDriverCatalog.Resolve(dev);
        Assert.NotNull(links.Web);
        Assert.Equal("https://www.darmoshark.cc/", links.Web!.Url);

        string path = FindDesktopFile("Assets", "device-images.json");
        var manifest = DeviceImageRuleMatcher.ParseManifest(File.ReadAllText(path));
        Assert.True(manifest.Version >= 8);
        const string expected = "https://launcher.keychron.com/static/device/908984067/image/01a1668c-b8f7-7578-95fa-68f1726623d0.png";
        foreach (int pid in new[] { 0x0814, 0x0801 })
        {
            var air28 = new PeripheralDevice
            {
                Id = $"darmoshark:1915-{pid:X4}",
                VendorId = 0x1915,
                ProductId = (ushort)pid,
                Name = "Darmoshark AIR28",
                Kind = DeviceKind.Mouse,
                Provider = "DARMOSHARK",
            };
            var match = DeviceImageRuleMatcher.MatchRule(air28, manifest.Rules);
            Assert.True(match.IsExactModelMatch);
            Assert.Equal(expected, match.CloudUrl);
        }
    }

    private static byte[] FromCapture(string hex)
    {
        var frame = new byte[64];
        Convert.FromHexString(hex).CopyTo(frame, 0);
        int sum = 0;
        for (int i = 0; i < 63; i++) sum += frame[i];
        frame[63] = (byte)((0xA1 - (sum & 0xFF)) & 0xFF);
        return frame;
    }

    private static string FindDesktopFile(params string[] relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GearDeck.slnx")))
            {
                string root = Path.Combine(dir.FullName, "src", "GearDeck.Desktop");
                return relative.Length == 0 ? root : Path.Combine([root, .. relative]);
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not find GearDeck.slnx root.");
    }
}
