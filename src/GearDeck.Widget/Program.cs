using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GearDeck.Metrics;
using SkiaSharp;

namespace GearDeck.Widget;

internal static class Program
{
    internal static readonly string BaseDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GearDeck");

    internal static readonly string LogPath = Path.Combine(BaseDir, "logs", "widget.log");

    private static volatile bool _debugLogEnabled;

    internal static void SetDebugLogEnabled(bool enabled) => _debugLogEnabled = enabled;

    internal static void Log(string message)
    {
        if (!_debugLogEnabled) return;
        WriteLogLine(message);
    }

    internal static void LogFatal(string message) => WriteLogLine(message);

    private static void WriteLogLine(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}\n");
        }
        catch { }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4) /* DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 */); }
        catch { }

        var renderArg = args.FirstOrDefault(a => a.StartsWith("--render-test=", StringComparison.OrdinalIgnoreCase));
        if (renderArg != null)
        {
            string outPath = renderArg["--render-test=".Length..].Trim('"');
            bool dark = args.Any(a => a.Equals("--dark", StringComparison.OrdinalIgnoreCase));
            var iconArg = args.FirstOrDefault(a => a.StartsWith("--icon=", StringComparison.OrdinalIgnoreCase));
            string? customIcon = iconArg is { Length: > 7 } ? iconArg["--icon=".Length..].Trim('"') : null;
            RunRenderTest(outPath, dark, customIcon);
            return;
        }

        var windowArg = args.FirstOrDefault(a => a.StartsWith("--window-test=", StringComparison.OrdinalIgnoreCase));
        if (windowArg != null)
        {
            string outPath = windowArg["--window-test=".Length..].Trim('"');
            RunWindowTest(outPath);
            return;
        }

        bool isBg = args.Any(a => string.Equals(a, "--widget-bg", StringComparison.OrdinalIgnoreCase));
        if (args.Any(a => string.Equals(a, "--debug", StringComparison.OrdinalIgnoreCase)))
            SetDebugLogEnabled(true);
        if (!isBg)
        {
            if (TryWakeMainApp())
                return;

            string? mainExe = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "GearDeck.Desktop.exe"),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "GearDeck.Desktop.exe")),
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "GearDeck.App.exe")),
            }.FirstOrDefault(File.Exists);

            if (mainExe != null)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(mainExe)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = Path.GetDirectoryName(mainExe)!,
                    });
                }
                catch (Exception ex)
                {
                    Log("launch main app failed: " + ex.Message);
                }
                return;
            }
        }

        using var singleInstance = new Mutex(true, @"Local\GearDeck.Widget.SingleInstance", out bool created);
        bool ownsMutex = created;
        if (!ownsMutex && isBg)
        {
            try
            {
                ownsMutex = singleInstance.WaitOne(1500);
            }
            catch (AbandonedMutexException)
            {
                ownsMutex = true;
            }
        }
        if (!ownsMutex)
        {
            if (!isBg)
                TryWakeMainApp();
            Log("duplicate instance skipped");
            return;
        }

        try
        {
            using var widget = new TaskbarWindow();
            widget.RunMessageLoop();
        }
        catch (Exception ex)
        {
            LogFatal("FATAL: " + ex);
        }
        finally
        {
            try { singleInstance.ReleaseMutex(); } catch { }
        }
    }

    private static bool TryWakeMainApp()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(@"Local\GearDeck.Desktop.Activate", out var ev))
            {
                using (ev)
                {
                    Directory.CreateDirectory(BaseDir);
                    string path = Path.Combine(BaseDir, "widget-command.json");
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(new
                    {
                        GroupId = "__activate__",
                        Seq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        X = 0,
                        Y = 0,
                        W = 0,
                        H = 0,
                    }));
                    File.Move(tmp, path, overwrite: true);
                    ev.Set();
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static WidgetState CreateSampleState() => new()
    {
        Embedded = true,
        Height = 40,
        FontSize = 13,
        BlockWidth = 84,
        Monitor = true,
        MonitorTop = "CPU",
        MonitorBottom = "RAM",
        Groups =
        [
            new WidgetChip { GroupId = "builtin:mouse", Glyph = "\uE962", Text = "85% \u26A1", Tip = "鼠标", Low = false, Dim = false },
            new WidgetChip { GroupId = "builtin:keyboard", Glyph = "\uE765", Text = "--", Tip = "键盘", Low = false, Dim = true },
            new WidgetChip { GroupId = "builtin:headset", Glyph = "\uE7F5", Text = "L88%/R82%", TextTop = "L 88%", TextBottom = "R 82%\u26A1", Tip = "Sony INZONE Buds", Low = false, Dim = false },
        ],
    };

    private static void SavePng(SKBitmap bmp, string outPath)
    {
        var dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Failed to encode PNG");
        using var fs = File.Create(outPath);
        data.SaveTo(fs);
    }

    private static void RunRenderTest(string outPath, bool dark, string? customIcon = null)
    {
        var state = CreateSampleState();
        if (!string.IsNullOrWhiteSpace(customIcon) && state.Groups.Count > 0)
            state.Groups[0].IconPath = customIcon;
        const double scale = 1.5;
        var sample = new SystemMetricsSnapshot
        {
            CpuPercent = 14,
            CpuFreqGhz = 4.65,
            RamPercent = 48,
            MemUsedGb = 15.4,
            MemTotalGb = 32.0,
            GpuPercent = 22,
            GpuTempC = 51,
            NetDownBytesPerSec = 1_500_000,
            NetUpBytesPerSec = 120_000,
            DiskActivePercent = 3,
            DiskSpaceUsedPercent = 62,
            DiskFreeGb = 380,
            Uptime = TimeSpan.FromHours(5.5),
        };
        var layout = TaskbarRenderer.BuildLayout(state, scale, maxHeightPx: 72, sample);
        using var bmp = TaskbarRenderer.RenderBitmap(layout, light: !dark, embedded: true, scale: scale, hoverIndex: -1, sample);
        var dualBlock = layout.Blocks.FirstOrDefault(b => !string.IsNullOrEmpty(b.TextTop) && !string.IsNullOrEmpty(b.TextBottom));
        if (dualBlock != null)
        {
            int topInk = 0;
            int botInk = 0;
            int midY = bmp.Height / 2;
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = dualBlock.Bounds.Left; x < Math.Min(bmp.Width, dualBlock.Bounds.Right); x++)
                {
                    if (bmp.GetPixel(x, y).Alpha > 32)
                    {
                        if (y < midY) topInk++;
                        else botInk++;
                    }
                }
            }
            if (topInk == 0 || botInk == 0)
                throw new InvalidOperationException($"Dual-line stacked chip render failed: topInk={topInk}, botInk={botInk}");
        }
        SavePng(bmp, outPath);
    }

    private static void RunWindowTest(string outPath)
    {
        string mockClass = $"GearDeckMockTray_{Environment.TickCount64}";
        IntPtr bgBrush = CreateSolidBrush(0x00DADADA); // RGB(218, 218, 218)
        Win32WndProc mockProc = DefWindowProcW;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(mockProc),
            hInstance = GetModuleHandleW(null),
            hbrBackground = bgBrush,
            lpszClassName = mockClass,
        };
        RegisterClassExW(ref wc);

        IntPtr mockHwnd = CreateWindowExW(
            0x00000080 /* WS_EX_TOOLWINDOW */,
            mockClass,
            "MockTray",
            unchecked((int)0x80000000) | 0x10000000 /* WS_POPUP | WS_VISIBLE */,
            100, 100, 900, 72,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (mockHwnd == IntPtr.Zero)
        {
            DeleteObject(bgBrush);
            Environment.Exit(2);
            return;
        }

        try
        {
            using var widget = new TaskbarWindow(testMode: true);
            PumpEvents();
            if (!widget.AttachTestParent(mockHwnd, CreateSampleState()))
            {
                Environment.Exit(2);
                return;
            }

            PumpEvents();
            Thread.Sleep(80);
            PumpEvents();

            const int w = 900, h = 72;
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            };
            IntPtr hDib = CreateDIBSection(memDc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            IntPtr oldBmp = SelectObject(memDc, hDib);
            try
            {
                PrintWindow(mockHwnd, memDc, 2);
                byte[] pixels = new byte[w * h * 4];
                Marshal.Copy(bitsPtr, pixels, 0, pixels.Length);
                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] == 0) pixels[i] = 255;

                using var skBmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
                Marshal.Copy(pixels, 0, skBmp.GetPixels(), pixels.Length);
                SavePng(skBmp, outPath);
            }
            finally
            {
                if (oldBmp != IntPtr.Zero) SelectObject(memDc, oldBmp);
                if (hDib != IntPtr.Zero) DeleteObject(hDib);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
        finally
        {
            DestroyWindow(mockHwnd);
            UnregisterClassW(mockClass, wc.hInstance);
            DeleteObject(bgBrush);
            GC.KeepAlive(mockProc);
        }
    }

    private static void PumpEvents()
    {
        while (PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, 1 /* PM_REMOVE */))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    internal delegate IntPtr Win32WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] internal static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] internal static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint min, uint max, uint removeMsg);
    [DllImport("user32.dll")] internal static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] internal static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] internal static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] internal static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] internal static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] internal static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
}

