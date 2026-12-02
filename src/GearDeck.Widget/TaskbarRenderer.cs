using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GearDeck.Metrics;
using SkiaSharp;

namespace GearDeck.Widget;

internal static class TaskbarRenderer
{
    private static readonly SKTypeface IconTypeface;
    private static readonly SKTypeface TextTypeface;
    private static readonly object IconCacheLock = new();
    private static readonly Dictionary<string, (DateTime WriteUtc, SKBitmap Bmp)> IconCache = new(StringComparer.OrdinalIgnoreCase);

    static TaskbarRenderer()
    {
        var families = new HashSet<string>(SKFontManager.Default.FontFamilies, StringComparer.OrdinalIgnoreCase);
        string iconFamily = families.Contains("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        IconTypeface = SKTypeface.FromFamilyName(iconFamily, SKFontStyle.Normal) ?? SKTypeface.Default;

        TextTypeface = families.Contains("Segoe UI Semibold")
            ? (SKTypeface.FromFamilyName("Segoe UI Semibold", SKFontStyle.Normal) ?? SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default)
            : (SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default);
    }

    private static SKBitmap? TryGetCustomIcon(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath)) return null;
        try
        {
            if (!File.Exists(iconPath)) return null;
            DateTime writeUtc = File.GetLastWriteTimeUtc(iconPath);
            lock (IconCacheLock)
            {
                if (IconCache.TryGetValue(iconPath, out var cached))
                {
                    if (cached.WriteUtc == writeUtc) return cached.Bmp;
                    cached.Bmp.Dispose();
                    IconCache.Remove(iconPath);
                }

                SKBitmap? loaded = iconPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
                    ? DecodeIcoFile(iconPath)
                    : SKBitmap.Decode(iconPath);

                if (loaded == null) return null;
                IconCache[iconPath] = (writeUtc, loaded);
                return loaded;
            }
        }
        catch
        {
            return null;
        }
    }

    private static SKBitmap? DecodeIcoFile(string icoPath)
    {
        IntPtr hIcon = LoadImageW(IntPtr.Zero, icoPath, 1 /* IMAGE_ICON */, 64, 64, 0x0010 /* LR_LOADFROMFILE */);
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            if (!GetIconInfo(hIcon, out ICONINFO ii)) return null;
            try
            {
                IntPtr hBmp = ii.hbmColor != IntPtr.Zero ? ii.hbmColor : ii.hbmMask;
                if (hBmp == IntPtr.Zero) return null;
                var bm = new BITMAP();
                if (GetObjectW(hBmp, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0)
                    return null;
                int w = bm.bmWidth;
                int h = ii.hbmColor != IntPtr.Zero ? bm.bmHeight : Math.Max(1, bm.bmHeight / 2);
                var bmi = new Program.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Program.BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0,
                };
                byte[] pixels = new byte[w * h * 4];
                IntPtr hdc = Program.GetDC(IntPtr.Zero);
                try
                {
                    if (GetDIBits(hdc, hBmp, 0, (uint)h, pixels, ref bmi, 0) == 0)
                        return null;
                }
                finally { Program.ReleaseDC(IntPtr.Zero, hdc); }

                bool anyAlpha = false;
                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] != 0) { anyAlpha = true; break; }
                if (!anyAlpha)
                    for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

                var sk = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
                Marshal.Copy(pixels, 0, sk.GetPixels(), pixels.Length);
                return sk;
            }
            finally
            {
                if (ii.hbmColor != IntPtr.Zero) Program.DeleteObject(ii.hbmColor);
                if (ii.hbmMask != IntPtr.Zero) Program.DeleteObject(ii.hbmMask);
            }
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static SKPaint CreatePaint(SKTypeface typeface, float textSizePx, SKColor color = default) => new()
    {
        Typeface = typeface,
        TextSize = textSizePx,
        Color = color,
        IsAntialias = true,
        SubpixelText = true,
        LcdRenderText = false,
    };

    [ThreadStatic]
    private static (int FontSize, int ScaleKey, SKPaint Icon, SKPaint Text, SKPaint Small, SKPaint TwoLine)? _paintCache;

    private static (SKPaint Icon, SKPaint Text, SKPaint Small, SKPaint TwoLine) GetCachedPaints(int fontSizeDip, double scale)
    {
        int clamped = Math.Clamp(fontSizeDip, 9, 20);
        int scaleKey = (int)Math.Round(scale * 100);
        if (_paintCache is { } cached && cached.FontSize == clamped && cached.ScaleKey == scaleKey)
            return (cached.Icon, cached.Text, cached.Small, cached.TwoLine);

        if (_paintCache is { } old)
        {
            old.Icon.Dispose();
            old.Text.Dispose();
            old.Small.Dispose();
            old.TwoLine.Dispose();
        }

        float fontPx = clamped * (float)scale;
        var next = (
            clamped,
            scaleKey,
            CreatePaint(IconTypeface, fontPx * 1.12f),
            CreatePaint(TextTypeface, fontPx),
            CreatePaint(TextTypeface, Math.Max(9f * (float)scale, fontPx * 0.82f)),
            CreatePaint(TextTypeface, Math.Max(7.5f * (float)scale, fontPx * 0.74f))
        );
        _paintCache = next;
        return (next.Item3, next.Item4, next.Item5, next.Item6);
    }

    private static readonly SystemMetricsSnapshot RefSnapshot = new()
    {
        CpuPercent = 99,
        CpuFreqGhz = 5.99,
        RamPercent = 99,
        MemUsedGb = 99.9,
        MemTotalGb = 99.9,
        GpuPercent = 99,
        GpuTempC = 99,
        VramUsedGb = 24.0,
        VramTotalGb = 24.0,
        NetDownBytesPerSec = 99.9 * 1024 * 1024,
        NetUpBytesPerSec = 99.9 * 1024 * 1024,
        DiskActivePercent = 99,
        SystemDriveLabel = "C:",
        DiskSpaceUsedPercent = 99,
        Uptime = TimeSpan.FromHours(99.5),
    };

    public static WidgetLayout BuildLayout(WidgetState state, double scale, int maxHeightPx, SystemMetricsSnapshot metrics)
    {
        var blocks = new List<Block>();
        int desiredH = (int)Math.Round(Math.Clamp(state.Height, 24, 60) * scale);
        int blockH = maxHeightPx > 0
            ? Math.Clamp(desiredH, Math.Min(maxHeightPx, (int)Math.Round(24 * scale)), maxHeightPx)
            : desiredH;

        int edgePad = (int)Math.Round(6 * scale);
        int innerPadX = (int)Math.Round(8 * scale);
        int gap = (int)Math.Round(4 * scale);
        int blockGap = (int)Math.Round(2 * scale);
        int minBlockW = (int)Math.Round(Math.Clamp(state.BlockWidth, 48, 220) * scale);

        var (iconPaint, textPaint, smallPaint, twoLinePaint) = GetCachedPaints(state.FontSize, scale);

        int iconPx = Math.Max(14, (int)Math.Round(Math.Clamp(state.FontSize, 9, 20) * scale * 1.25));
        int x = edgePad;
        int insertIdx = state.Monitor
            ? (state.MonitorIndex >= 0 && state.MonitorIndex <= state.Groups.Count
                ? state.MonitorIndex
                : state.Groups.Count)
            : -1;

        void AppendMonitorBlock()
        {
            string top = SystemMetricsEngine.FormatTaskbar(state.MonitorTop, metrics);
            string bottom = SystemMetricsEngine.FormatTaskbar(state.MonitorBottom, metrics);
            string refTop = SystemMetricsEngine.FormatTaskbar(state.MonitorTop, RefSnapshot);
            string refBot = SystemMetricsEngine.FormatTaskbar(state.MonitorBottom, RefSnapshot);
            float maxW = Math.Max(
                Math.Max(smallPaint.MeasureText(top), smallPaint.MeasureText(refTop)),
                Math.Max(smallPaint.MeasureText(bottom), smallPaint.MeasureText(refBot)));
            int mw = Math.Max((int)Math.Round(78 * scale), (int)Math.Ceiling(maxW) + innerPadX * 2);
            blocks.Add(new Block(BlockKind.Monitor, "__monitor__", "\uE950", "", "", "", false, false,
                new IntRect(x, 0, mw, blockH), state.MonitorTop, state.MonitorBottom));
            x += mw + blockGap;
        }

        for (int i = 0; i <= state.Groups.Count; i++)
        {
            if (i == insertIdx)
                AppendMonitorBlock();
            if (i == state.Groups.Count)
                break;

            var grp = state.Groups[i];
            float iconW = TryGetCustomIcon(grp.IconPath) != null
                ? iconPx
                : iconPaint.MeasureText(grp.Glyph ?? "");
            bool twoLine = !string.IsNullOrEmpty(grp.TextTop) && !string.IsNullOrEmpty(grp.TextBottom);
            float textW = twoLine
                ? Math.Max(twoLinePaint.MeasureText(grp.TextTop), twoLinePaint.MeasureText(grp.TextBottom))
                : textPaint.MeasureText(grp.Text ?? "");
            int contentW = (int)Math.Ceiling(iconW + gap + textW);
            int w = Math.Max(minBlockW, contentW + innerPadX * 2);
            blocks.Add(new Block(BlockKind.Group, grp.GroupId, grp.Glyph ?? "", grp.IconPath ?? "", grp.Text ?? "", grp.Tip ?? "", grp.Low, grp.Dim,
                new IntRect(x, 0, w, blockH), "", "", grp.TextTop ?? "", grp.TextBottom ?? ""));
            x += w + blockGap;
        }

        if (blocks.Count > 0)
            x -= blockGap;

        int width = Math.Max((int)Math.Round(80 * scale), x + edgePad);
        return new WidgetLayout
        {
            Blocks = blocks,
            Width = width,
            Height = blockH,
            FontSize = Math.Clamp(state.FontSize, 9, 20),
        };
    }

    public static SKBitmap RenderBitmap(WidgetLayout layout, bool light, bool embedded, double scale, int hoverIndex, SystemMetricsSnapshot metrics)
    {
        var info = new SKImageInfo(Math.Max(1, layout.Width), Math.Max(1, layout.Height), SKColorType.Bgra8888, SKAlphaType.Premul);
        var bmp = new SKBitmap(info);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);

        if (embedded)
        {
            // Alpha=1 keeps the background visually transparent over the taskbar while guaranteeing mouse hit-testing across the whole strip.
            using var hitPaint = new SKPaint { Color = new SKColor(128, 128, 128, 1), Style = SKPaintStyle.Fill };
            canvas.DrawRect(0, 0, bmp.Width, bmp.Height, hitPaint);
        }
        else
        {
            var pillRect = new SKRect(0.5f, 0.5f, bmp.Width - 0.5f, bmp.Height - 0.5f);
            float pillRadius = (float)(8 * scale);
            using var bgPaint = new SKPaint
            {
                Color = light ? new SKColor(246, 246, 246, 234) : new SKColor(32, 32, 32, 234),
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
            };
            using var borderPaint = new SKPaint
            {
                Color = light ? new SKColor(0, 0, 0, 45) : new SKColor(255, 255, 255, 55),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
            };
            canvas.DrawRoundRect(pillRect, pillRadius, pillRadius, bgPaint);
            canvas.DrawRoundRect(pillRect, pillRadius, pillRadius, borderPaint);
        }

        var (iconPaint, textPaint, smallPaint, twoLinePaint) = GetCachedPaints(layout.FontSize, scale);

        var primaryColor = light ? new SKColor(20, 20, 20, 255) : new SKColor(246, 246, 246, 255);
        var dimColor = light ? new SKColor(58, 58, 58, 205) : new SKColor(205, 205, 205, 195);
        var lowColor = light ? new SKColor(196, 43, 28, 255) : new SKColor(255, 153, 164, 255);

        using var hoverFill = new SKPaint
        {
            Color = light ? new SKColor(255, 255, 255, 145) : new SKColor(255, 255, 255, 32),
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
        };
        using var hoverBorder = new SKPaint
        {
            Color = light ? new SKColor(0, 0, 0, 22) : new SKColor(255, 255, 255, 36),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
        };

        float gap = (float)(4 * scale);
        float innerPadX = (float)(8 * scale);
        float hoverMarginY = Math.Max(1f, (float)Math.Round(2 * scale));
        float hoverRadius = (float)(5 * scale);

        for (int i = 0; i < layout.Blocks.Count; i++)
        {
            var b = layout.Blocks[i];
            if (i == hoverIndex)
            {
                float hh = Math.Max(8f, bmp.Height - hoverMarginY * 2f);
                var hRect = new SKRect(b.Bounds.X, hoverMarginY, b.Bounds.X + b.Bounds.Width, hoverMarginY + hh);
                canvas.DrawRoundRect(hRect, hoverRadius, hoverRadius, hoverFill);
                canvas.DrawRoundRect(hRect, hoverRadius, hoverRadius, hoverBorder);
            }

            if (b.Kind == BlockKind.Monitor)
            {
                string top = SystemMetricsEngine.FormatTaskbar(b.MetricTop, metrics);
                string bottom = SystemMetricsEngine.FormatTaskbar(b.MetricBottom, metrics);
                smallPaint.Color = primaryColor;
                float tx = b.Bounds.X + innerPadX;
                smallPaint.GetFontMetrics(out var sfm);
                float lineH = sfm.Descent - sfm.Ascent;

                if (string.IsNullOrEmpty(bottom))
                {
                    float baseline = Math.Max(0f, (bmp.Height - lineH) / 2f) - sfm.Ascent;
                    canvas.DrawText(top, tx, baseline, smallPaint);
                }
                else
                {
                    float lineGap = (float)(2 * scale);
                    if (lineH * 2f + lineGap > bmp.Height - 2f)
                        lineGap = Math.Max(0f, bmp.Height - 2f - lineH * 2f);
                    float totalH = lineH * 2f + lineGap;
                    float topY = Math.Max(0f, (bmp.Height - totalH) / 2f);
                    float botY = Math.Min(Math.Max(0f, bmp.Height - lineH), topY + lineH + lineGap);
                    canvas.DrawText(top, tx, topY - sfm.Ascent, smallPaint);
                    canvas.DrawText(bottom, tx, botY - sfm.Ascent, smallPaint);
                }
            }
            else
            {
                var iconColor = b.Dim ? dimColor : primaryColor;
                var textColor = b.Low ? lowColor : (b.Dim ? dimColor : primaryColor);
                bool hasTwoLines = !string.IsNullOrEmpty(b.TextTop) && !string.IsNullOrEmpty(b.TextBottom);

                float textW = hasTwoLines
                    ? Math.Max(twoLinePaint.MeasureText(b.TextTop), twoLinePaint.MeasureText(b.TextBottom))
                    : textPaint.MeasureText(b.Text);

                float textX;
                var customBmp = TryGetCustomIcon(b.IconPath);
                if (customBmp != null)
                {
                    float iconSize = Math.Max(14f, (float)Math.Round(layout.FontSize * scale * 1.25));
                    float totalW = iconSize + gap + textW;
                    float sx = b.Bounds.X + Math.Max(2f, (b.Bounds.Width - totalW) / 2f);
                    float iy = Math.Max(0f, (bmp.Height - iconSize) / 2f);

                    using var imgPaint = new SKPaint
                    {
                        IsAntialias = true,
                        FilterQuality = SKFilterQuality.High,
                        Color = b.Dim ? new SKColor(255, 255, 255, 166) : SKColors.White,
                    };
                    lock (IconCacheLock)
                    {
                        var dst = new SKRect(sx, iy, sx + iconSize, iy + iconSize);
                        canvas.DrawBitmap(customBmp, dst, imgPaint);
                    }
                    textX = sx + iconSize + gap;
                }
                else
                {
                    float iconW = iconPaint.MeasureText(b.Glyph);
                    float totalW = iconW + gap + textW;
                    float sx = b.Bounds.X + Math.Max(2f, (b.Bounds.Width - totalW) / 2f);
                    iconPaint.GetFontMetrics(out var ifm);
                    float iconH = ifm.Descent - ifm.Ascent;
                    float iy = Math.Max(0f, (bmp.Height - iconH) / 2f) - ifm.Ascent;
                    iconPaint.Color = iconColor;
                    canvas.DrawText(b.Glyph, sx, iy, iconPaint);
                    textX = sx + iconW + gap;
                }

                if (hasTwoLines)
                {
                    twoLinePaint.Color = textColor;
                    twoLinePaint.GetFontMetrics(out var tfm);
                    float lineH = tfm.Descent - tfm.Ascent;
                    float lineGap = (float)(1.5 * scale);
                    if (lineH * 2f + lineGap > bmp.Height - 2f)
                        lineGap = Math.Max(0f, bmp.Height - 2f - lineH * 2f);
                    float totalH = lineH * 2f + lineGap;
                    float topY = Math.Max(0f, (bmp.Height - totalH) / 2f);
                    float botY = Math.Min(Math.Max(0f, bmp.Height - lineH), topY + lineH + lineGap);
                    canvas.DrawText(b.TextTop, textX, topY - tfm.Ascent, twoLinePaint);
                    canvas.DrawText(b.TextBottom, textX, botY - tfm.Ascent, twoLinePaint);
                }
                else
                {
                    textPaint.Color = textColor;
                    textPaint.GetFontMetrics(out var sfm);
                    float lineH = sfm.Descent - sfm.Ascent;
                    float ty = Math.Max(0f, (bmp.Height - lineH) / 2f) - sfm.Ascent;
                    canvas.DrawText(b.Text, textX, ty, textPaint);
                }
            }
        }

        return bmp;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int GetObjectW(IntPtr hgdiobj, int cbBuffer, ref BITMAP lpvObject);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, byte[] lpvBits, ref Program.BITMAPINFOHEADER lpbi, uint uUsage);
}

