using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FluentSnip.Annotations;

namespace FluentSnip.Core;

/// <summary>
/// Cursor set for the capture overlay and pins.
///
/// Navigation states (arrow / move / resize) use the native Windows 11 cursors, so they match the OS
/// exactly, follow the user's pointer theme and are DPI-correct.
///
/// Tool states are custom, drawn in the Photoshop / Illustrator style: a thin precision crosshair with a
/// small tool badge at the lower right (hotspot stays on the crosshair centre), a pencil / marker, and a
/// ring-shaped eraser with hover and pressed states. Everything is monochrome except the red eraser
/// states and the red number on the serial badge.
/// All art is vector (SVG-style path data on a 32x32 grid), rendered at the system DPI scale and written
/// as straight-alpha 32bpp .cur data with explicit hotspots.
/// </summary>
public static class AppCursors
{
    // ------------------------------------------------------------------ native Windows 11 cursors
    public static readonly Cursor Arrow = Cursors.Arrow;
    public static readonly Cursor Move = Cursors.SizeAll;       // hovering something movable
    public static readonly Cursor Moving = Cursors.SizeAll;     // while dragging it
    public static readonly Cursor SizeNS = Cursors.SizeNS;
    public static readonly Cursor SizeWE = Cursors.SizeWE;
    public static readonly Cursor SizeNWSE = Cursors.SizeNWSE;
    public static readonly Cursor SizeNESW = Cursors.SizeNESW;

    // ------------------------------------------------------------------ custom cursors
    /// <summary>Precision crosshair (region selection, no tool active).</summary>
    public static Cursor Crosshair => Get(K.Crosshair, Colors.Black);
    /// <summary>I-beam with a halo so it stays visible on dark and light screenshots.</summary>
    public static Cursor Text => Get(K.Text, Colors.Black);
    /// <summary>Eraser ring, idle.</summary>
    public static Cursor Eraser => Get(K.Eraser, Colors.Black);
    /// <summary>Eraser ring tinted red: something under the cursor will be erased on click.</summary>
    public static Cursor EraserHot => Get(K.EraserHot, Colors.Black);
    /// <summary>Eraser ring, mouse button held.</summary>
    public static Cursor EraserDown => Get(K.EraserDown, Colors.Black);

    /// <summary>Cursor for an annotation tool.</summary>
    public static Cursor ForTool(AnnotTool tool) => tool switch
    {
        AnnotTool.Rectangle => Get(K.Rect, Colors.Black),
        AnnotTool.Ellipse => Get(K.Ellipse, Colors.Black),
        AnnotTool.Line => Get(K.Line, Colors.Black),
        AnnotTool.Arrow => Get(K.ArrowTool, Colors.Black),
        AnnotTool.Serial => Get(K.Serial, Colors.Black),
        AnnotTool.Pencil => Get(K.Pencil, Colors.Black),
        AnnotTool.Highlighter => Get(K.Highlighter, Colors.Black),
        AnnotTool.Text => Get(K.Text, Colors.Black),
        AnnotTool.Eraser => Get(K.Eraser, Colors.Black),
        _ => Arrow
    };

    // ------------------------------------------------------------------ cache / build
    enum K { Crosshair, Rect, Ellipse, Line, ArrowTool, Serial, Pencil, Highlighter, Text, Eraser, EraserHot, EraserDown }

    // Cursor objects wrap the memory streams, so keep both alive for the process lifetime.
    static readonly Dictionary<(K, uint), Cursor> _cache = new();
    static readonly List<MemoryStream> _streams = new();
    static readonly double _scale = ComputeScale();
    static readonly int _size = (int)Math.Round(32 * _scale);

    [DllImport("user32.dll")] static extern uint GetDpiForSystem();

    static double ComputeScale()
    {
        try { return Math.Clamp(GetDpiForSystem() / 96.0, 1.0, 4.0); } catch { return 1.0; }
    }

    static Cursor Get(K kind, Color tint)
    {
        const uint key = 0u;
        if (_cache.TryGetValue((kind, key), out var c)) return c;
        c = Build(kind, tint);
        _cache[(kind, key)] = c;
        return c;
    }

    static Cursor Build(K kind, Color t)
    {
        // Hotspot in the 32x32 design grid.
        Point hot = kind switch
        {
            K.Pencil or K.Highlighter => new Point(4, 28),
            _ => new Point(16, 16)
        };
        Action<DrawingContext, Color> art = kind switch
        {
            K.Crosshair => Crosshair_,
            K.Rect => (dc, c) => { Crosshair_(dc, c); BadgeRect(dc, c); },
            K.Ellipse => (dc, c) => { Crosshair_(dc, c); BadgeEllipse(dc, c); },
            K.Line => (dc, c) => { Crosshair_(dc, c); BadgeLine(dc, c); },
            K.ArrowTool => (dc, c) => { Crosshair_(dc, c); BadgeArrow(dc, c); },
            K.Serial => (dc, c) => { Crosshair_(dc, c); BadgeSerial(dc, c); },
            K.Pencil => Pencil_,
            K.Highlighter => Highlighter_,
            K.Text => IBeam_,
            K.Eraser => Eraser_,
            K.EraserHot => EraserHot_,
            _ => EraserDown_
        };

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(_scale, _scale));
            art(dc, t);
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(_size, _size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        return MakeCursor(bmp, _size, new Point(Math.Round(hot.X * _scale), Math.Round(hot.Y * _scale)));
    }

    static Cursor MakeCursor(BitmapSource bmp, int size, Point hotspot)
    {
        int stride = size * 4;
        var px = new byte[stride * size];
        bmp.CopyPixels(px, stride, 0);

        // RenderTargetBitmap is premultiplied; .cur / .ico 32bpp DIBs are straight alpha.
        for (int i = 0; i < px.Length; i += 4)
        {
            int a = px[i + 3];
            if (a == 0 || a == 255) continue;
            px[i] = (byte)Math.Min(255, (px[i] * 255 + a / 2) / a);
            px[i + 1] = (byte)Math.Min(255, (px[i + 1] * 255 + a / 2) / a);
            px[i + 2] = (byte)Math.Min(255, (px[i + 2] * 255 + a / 2) / a);
        }

        var ms = new MemoryStream();
        _streams.Add(ms);

        int maskRow = ((size + 31) / 32) * 4;
        int maskSize = maskRow * size;
        int dataSize = 40 + stride * size + maskSize;

        // ICONDIR + ICONDIRENTRY
        ms.Write(new byte[] { 0, 0, 2, 0, 1, 0 }, 0, 6);
        byte wh = (byte)(size >= 256 ? 0 : size);
        ms.WriteByte(wh); ms.WriteByte(wh); ms.WriteByte(0); ms.WriteByte(0);
        WriteU16(ms, (ushort)Math.Clamp(hotspot.X, 0, size - 1));
        WriteU16(ms, (ushort)Math.Clamp(hotspot.Y, 0, size - 1));
        WriteU32(ms, (uint)dataSize);
        WriteU32(ms, 22);

        // BITMAPINFOHEADER (height doubled for the AND mask)
        WriteU32(ms, 40); WriteI32(ms, size); WriteI32(ms, size * 2);
        WriteU16(ms, 1); WriteU16(ms, 32); WriteU32(ms, 0);
        WriteU32(ms, (uint)(stride * size));
        WriteI32(ms, 0); WriteI32(ms, 0); WriteU32(ms, 0); WriteU32(ms, 0);

        for (int y = size - 1; y >= 0; y--) ms.Write(px, y * stride, stride);   // bottom-up
        ms.Write(new byte[maskSize], 0, maskSize);                              // AND mask (alpha wins)

        ms.Position = 0;
        return new Cursor(ms);
    }

    static void WriteU16(Stream s, ushort v) { s.WriteByte((byte)(v & 0xFF)); s.WriteByte((byte)(v >> 8)); }
    static void WriteU32(Stream s, uint v) { WriteU16(s, (ushort)(v & 0xFFFF)); WriteU16(s, (ushort)(v >> 16)); }
    static void WriteI32(Stream s, int v) => WriteU32(s, (uint)v);

    // ------------------------------------------------------------------ drawing helpers
    // One layer = one path. fill / stroke: "none", "#RRGGBB", "#AARRGGBB", "$tint", "$tint40" (40% alpha), "$ink"
    // ("$ink" = black or white, whichever reads on the tint). Path data is the SVG / WPF mini-language.
    static void L(DrawingContext dc, string d, string fill, string stroke, double w, Color tint)
    {
        var g = Geometry.Parse(d);
        Pen pen = null;
        if (stroke != "none") { pen = new Pen(Paint(stroke, tint), w) { LineJoin = PenLineJoin.Round }; pen.Freeze(); }
        dc.DrawGeometry(fill == "none" ? null : Paint(fill, tint), pen, g);
    }

    static Brush Paint(string s, Color tint)
    {
        Color c;
        switch (s)
        {
            case "$tint": c = tint; break;
            case "$tint40": c = Color.FromArgb(102, tint.R, tint.G, tint.B); break;
            case "$ink":
                double lum = 0.299 * tint.R + 0.587 * tint.G + 0.114 * tint.B;
                c = lum > 150 ? Colors.Black : Colors.White; break;
            default: c = (Color)ColorConverter.ConvertFromString(s); break;
        }
        var b = new SolidColorBrush(c); b.Freeze(); return b;
    }

    // ------------------------------------------------------------------ art: precision crosshair + badges
    const string Halo = "#E8FFFFFF";   // slightly translucent so thin lines do not read as hollow bars on dark screenshots

    // Pixel-aligned: 1px ink lines on .5 coordinates, 1px white halo, 7px gap around the centre pixel (16,16).
    static void Crosshair_(DrawingContext dc, Color t)
    {
        L(dc, "M4 16.5 H14 M19 16.5 H29 M16.5 4 V14 M16.5 19 V29", "none", Halo, 3, t);
        L(dc, "M15 15 H18 V18 H15 Z", Halo, "none", 0, t);
        L(dc, "M5 16.5 H13 M20 16.5 H28 M16.5 5 V13 M16.5 20 V28", "none", "#000000", 1, t);
        L(dc, "M16 16 H17 V17 H16 Z", "#000000", "none", 0, t);
    }

    static void BadgeRect(DrawingContext dc, Color t)
    {
        L(dc, "M21.5 21.5 H28.5 V27.5 H21.5 Z", "none", Halo, 3, t);
        L(dc, "M21.5 21.5 H28.5 V27.5 H21.5 Z", "none", "#000000", 1, t);
    }

    static void BadgeEllipse(DrawingContext dc, Color t)
    {
        L(dc, "M21.5 24.5 A3.5 3 0 1 0 28.5 24.5 A3.5 3 0 1 0 21.5 24.5 Z", "none", Halo, 3, t);
        L(dc, "M21.5 24.5 A3.5 3 0 1 0 28.5 24.5 A3.5 3 0 1 0 21.5 24.5 Z", "none", "#000000", 1, t);
    }

    static void BadgeLine(DrawingContext dc, Color t)
    {
        L(dc, "M21.5 27.5 L28.5 21.5", "none", Halo, 3, t);
        L(dc, "M21.5 27.5 L28.5 21.5", "none", "#000000", 1.2, t);
    }

    static void BadgeArrow(DrawingContext dc, Color t)
    {
        L(dc, "M21.5 27.5 L28.5 20.5 M23.5 20.5 H28.5 V25.5", "none", Halo, 3, t);
        L(dc, "M21.5 27.5 L28.5 20.5 M23.5 20.5 H28.5 V25.5", "none", "#000000", 1.2, t);
    }

    static void BadgeSerial(DrawingContext dc, Color t)
    {
        L(dc, "M20.5 24.5 A4.5 4.5 0 1 0 29.5 24.5 A4.5 4.5 0 1 0 20.5 24.5 Z", "#FFFFFF", "#FFFFFF", 1, t);
        L(dc, "M21 24.5 A4 4 0 1 0 29 24.5 A4 4 0 1 0 21 24.5 Z", "#FFFFFF", "#000000", 1, t);
        L(dc, "M23.6 23.2 L25.3 22 V27", "none", "#E81123", 1.4, t);
    }

    // ------------------------------------------------------------------ art: text, eraser
    static void IBeam_(DrawingContext dc, Color t)
    {
        L(dc, "M13 6.5 H20 M13 25.5 H20 M16.5 6 V26", "none", Halo, 3, t);
        L(dc, "M13.5 6.5 H19.5 M13.5 25.5 H19.5 M16.5 7 V25", "none", "#000000", 1, t);
    }

    static void Ring(DrawingContext dc, double r, string fill, string ink, Color t)
    {
        string d = string.Format(CultureInfo.InvariantCulture,
            "M{0} 16.5 A{1} {1} 0 1 0 {2} 16.5 A{1} {1} 0 1 0 {0} 16.5 Z", 16.5 - r, r, 16.5 + r);
        L(dc, d, fill, "#FFFFFF", 3, t);
        L(dc, d, "none", ink, 1, t);
    }

    static void Eraser_(DrawingContext dc, Color t)
    {
        Ring(dc, 8, "#00000000", "#000000", t);
        L(dc, "M16 16 H17 V17 H16 Z", "#000000", "none", 0, t);
    }

    static void EraserHot_(DrawingContext dc, Color t)
    {
        Ring(dc, 8, "#33E81123", "#E81123", t);
        L(dc, "M16 16 H17 V17 H16 Z", "#E81123", "none", 0, t);
    }

    static void EraserDown_(DrawingContext dc, Color t)
    {
        Ring(dc, 6.5, "#66E81123", "#E81123", t);
        L(dc, "M16 16 H17 V17 H16 Z", "#E81123", "none", 0, t);
    }

    // ------------------------------------------------------------------ art: pencil + highlighter (tip = hotspot at 4,28)
    static void Pencil_(DrawingContext dc, Color t)
    {
        dc.PushTransform(new TranslateTransform(0.5, 0.5));   // tip lands on the centre of the hotspot pixel
        L(dc, "M4 28 L10.15 25.67 L25 10.82 L21.18 7 L6.33 21.85 Z", "#FFFFFF", "#FFFFFF", 3, t);
        L(dc, "M4 28 L10.15 25.67 L6.33 21.85 Z", "#FFFFFF", "#000000", 0.9, t);
        L(dc, "M4 28 L6.67 26.99 L5.01 25.33 Z", "#000000", "none", 0, t);
        L(dc, "M10.15 25.67 L20.76 15.06 L16.94 11.24 L6.33 21.85 Z", "#F2F2F2", "#000000", 0.9, t);
        L(dc, "M20.76 15.06 L22.53 13.29 L18.71 9.47 L16.94 11.24 Z", "#9A9A9A", "#000000", 0.9, t);
        L(dc, "M22.53 13.29 L25 10.82 L21.18 7 L18.71 9.47 Z", "#4A4A4A", "#000000", 0.9, t);
        dc.Pop();
    }

    static void Highlighter_(DrawingContext dc, Color t)
    {
        dc.PushTransform(new TranslateTransform(0.5, 0.5));
        L(dc, "M5.13 29.13 L9.94 26.87 L23.37 13.43 L18.57 8.63 L5.13 22.06 L2.87 26.87 Z", "#FFFFFF", "#FFFFFF", 3, t);
        L(dc, "M5.13 29.13 L9.94 26.87 L5.13 22.06 L2.87 26.87 Z", "#000000", "#000000", 0.9, t);
        L(dc, "M9.94 26.87 L20.55 16.26 L15.74 11.45 L5.13 22.06 Z", "#F2F2F2", "#000000", 0.9, t);
        L(dc, "M20.55 16.26 L23.37 13.43 L18.57 8.63 L15.74 11.45 Z", "#4A4A4A", "#000000", 0.9, t);
        dc.Pop();
    }
}
