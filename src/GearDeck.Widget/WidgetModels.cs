using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GearDeck.Metrics;
using SkiaSharp;

namespace GearDeck.Widget;

internal readonly record struct IntRect(int X, int Y, int Width, int Height)
{
    public int Left => X;
    public int Top => Y;
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(int px, int py) => px >= X && px < X + Width && py >= Y && py < Y + Height;
}

internal sealed class WidgetState
{
    public string MainExe { get; set; } = "";
    public bool Debug { get; set; }
    public bool Embedded { get; set; } = true;
    public bool FlyoutOnHover { get; set; }
    public string Align { get; set; } = "right";
    public int Offset { get; set; }
    public int FloatX { get; set; } = -1;
    public int FloatY { get; set; } = -1;
    public int Height { get; set; } = 40;
    public int FontSize { get; set; } = 13;
    public int BlockWidth { get; set; } = 92;
    public bool Monitor { get; set; }
    public int MonitorIndex { get; set; } = -1;
    public bool HwInfoBridge { get; set; } = true;
    public string MonitorTop { get; set; } = "CPU";
    public string MonitorBottom { get; set; } = "RAM";
    public List<WidgetChip> Groups { get; set; } = [];
    public long Seq { get; set; }
}

internal sealed class WidgetChip
{
    public string GroupId { get; set; } = "";
    public string Glyph { get; set; } = "";
    public string IconPath { get; set; } = "";
    public string Text { get; set; } = "";
    public string TextTop { get; set; } = "";
    public string TextBottom { get; set; } = "";
    public string Tip { get; set; } = "";
    public bool Low { get; set; }
    public bool Dim { get; set; }
}

internal enum BlockKind { Group, Monitor }

internal sealed class Block
{
    public Block(BlockKind kind, string groupId, string glyph, string iconPath, string text, string tip, bool low, bool dim, IntRect bounds, string metricTop, string metricBottom, string textTop = "", string textBottom = "")
    {
        Kind = kind;
        GroupId = groupId;
        Glyph = glyph;
        IconPath = iconPath;
        Text = text;
        TextTop = textTop;
        TextBottom = textBottom;
        Tip = tip;
        Low = low;
        Dim = dim;
        Bounds = bounds;
        MetricTop = metricTop;
        MetricBottom = metricBottom;
    }

    public BlockKind Kind { get; }
    public string GroupId { get; }
    public string Glyph { get; }
    public string IconPath { get; }
    public string Text { get; }
    public string TextTop { get; }
    public string TextBottom { get; }
    public string Tip { get; }
    public bool Low { get; }
    public bool Dim { get; }
    public IntRect Bounds { get; }
    public string MetricTop { get; }
    public string MetricBottom { get; }
}

internal sealed class WidgetLayout
{
    public required List<Block> Blocks { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int FontSize { get; init; }
}

