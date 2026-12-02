using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The Studio Dark palette, spacing, metrics, type and interaction states.
internal static class StudioTheme
{
    internal static readonly float Scale = ReadScale();

    private static float ReadScale()
    {
#if DPI_LAYOUT_TEST
        int testDpi;
        if (int.TryParse(Environment.GetEnvironmentVariable("MUSICCUE_TEST_DPI"), out testDpi) && testDpi >= 96 && testDpi <= 192) return testDpi / 96f;
#endif
        using (var screen = Graphics.FromHwnd(IntPtr.Zero)) return screen.DpiX / 96f;
    }

    internal static int S(int pixels) { return (int)Math.Round(pixels * Scale); }
    internal static float Sf(float pixels) { return pixels * Scale; }
    internal static Size SizeAt(int width, int height) { return new Size(S(width), S(height)); }
    internal static Point PointAt(int x, int y) { return new Point(S(x), S(y)); }
    internal static Padding Insets(int left, int top, int right, int bottom) { return new Padding(S(left), S(top), S(right), S(bottom)); }

    internal static readonly Color Canvas = From(0x0F1115);
    internal static readonly Color Card = From(0x171A21);
    internal static readonly Color Border = From(0x262B36);
    internal static readonly Color Surface = From(0x1F242E);
    internal static readonly Color Hover = From(0x282F3D);
    internal static readonly Color GhostBorder = From(0x323846);
    internal static readonly Color Coral = From(0xFF4D4F);
    internal static readonly Color CoralHover = From(0xFF6B6B);
    internal static readonly Color CoralPressed = From(0xE03E40);
    internal static readonly Color OnCoral = Color.White;
    internal static readonly Color Green = From(0x22C55E);
    internal static readonly Color Playing = Blend(Card, Green, .12);
    internal static readonly Color Text = From(0xF3F4F6);
    internal static readonly Color Secondary = From(0xD1D5DB);
    internal static readonly Color Muted = From(0x9CA3AF);
    internal static readonly Color Disabled = From(0x525866);
    internal static readonly Color Key = From(0x232834);
    internal static readonly Color KeyHighlight = From(0x424B5D);
    internal static readonly Color KeyShadow = From(0x10131A);
    internal static readonly Color FocusRing = Blend(Canvas, Coral, .30);
    internal static readonly Color Amber = From(0xFFA974);
    internal static readonly Color Conflict = From(0xFF9386);
    internal static readonly Color ConflictFill = From(0x38252A);
    internal static readonly Color ConflictEdge = From(0x664044);
    internal static readonly Color ActiveEdge = From(0x2F674C);
    internal static readonly Color MutedBadge = From(0x1C2029);
    internal static readonly Color MutedKeyEdge = From(0x333A48);
    internal static readonly Color DimText = From(0x838C9E);

    internal const int PagePadding = 24;
    internal const int FormGap = 16;
    internal const int InputHeight = 38;
    internal const int ButtonRadius = 8;
    internal const int RowHeight = 62;
    internal const int RowGap = 6;
    internal const int RowRadius = 10;
    internal const int FooterHeight = 36;
    internal const int AnimationTick = 70;

    internal static readonly Font Body = PointFont("Microsoft YaHei UI", 9.5F);
    internal static readonly Font Small = PointFont("Microsoft YaHei UI", 8.5F);
    internal static readonly Font Strong = PointFont("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
    internal static readonly Font Display = PointFont("Segoe UI Semibold", 23F);
    internal static readonly Font DialogTitle = PointFont("Microsoft YaHei UI", 15F, FontStyle.Bold);
    internal static readonly Font KeyFont = PointFont("Consolas", 9F, FontStyle.Bold);
    internal static readonly Font Time = PointFont("Consolas", 9.5F);

    private static Font PointFont(string family, float points, FontStyle style = FontStyle.Regular)
    {
#if DPI_LAYOUT_TEST
        // Simulate how point-sized fonts rasterize on a higher-DPI Windows desktop.
        return new Font(family, points * (96f / 72f) * Scale, style, GraphicsUnit.Pixel);
#else
        return new Font(family, points, style, GraphicsUnit.Point);
#endif
    }

    private static Color From(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }

    internal static Color Blend(Color background, Color foreground, double amount)
    {
        return Color.FromArgb(
            (int)Math.Round(background.R + (foreground.R - background.R) * amount),
            (int)Math.Round(background.G + (foreground.G - background.G) * amount),
            (int)Math.Round(background.B + (foreground.B - background.B) * amount));
    }

    internal static string DisplayTime(long milliseconds)
    {
        string value = CueTimeFormat.Format(milliseconds);
        return milliseconds % 1000 == 0 ? value + ".0" : value;
    }

    private static readonly Dictionary<int, SolidBrush> Brushes = new Dictionary<int, SolidBrush>();
    private static readonly Dictionary<long, Pen> Pens = new Dictionary<long, Pen>();

    internal static SolidBrush Brush(Color color)
    {
        SolidBrush brush;
        int key = color.ToArgb();
        if (!Brushes.TryGetValue(key, out brush)) Brushes.Add(key, brush = new SolidBrush(color));
        return brush;
    }

    internal static Pen Pen(Color color, float width = 1F, bool rounded = false)
    {
        Pen pen;
        long key = (long)color.ToArgb() * 65536L + (long)Math.Round(width * 100) * 2L + (rounded ? 1L : 0L);
        if (!Pens.TryGetValue(key, out pen))
        {
            pen = new Pen(color, width);
            if (rounded)
            {
                pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
            }
            Pens.Add(key, pen);
        }
        return pen;
    }

    internal static void Shape(Graphics graphics, Rectangle area, int radius, Color fill, Color line)
    {
        if (area.Width <= 1 || area.Height <= 1) return;
        float actualRadius = Math.Min(Sf(radius), (Math.Min(area.Width, area.Height) - 1) / 2f);
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var box = new RectangleF(area.X + .5f, area.Y + .5f, area.Width - 1f, area.Height - 1f);
        using (var shape = Brand.Round(box, actualRadius))
        {
            if (fill.A != 0) graphics.FillPath(Brush(fill), shape);
            if (line.A != 0) graphics.DrawPath(Pen(line), shape);
        }
        graphics.Restore(state);
    }

    private enum FrameAttribute { ImmersiveDark = 20, Corner = 33, Border = 34, Caption = 35, CaptionText = 36 }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, FrameAttribute attribute, ref int value, int bytes);

    internal static void AttachDarkFrame(Form form)
    {
        form.HandleCreated += (sender, args) => ApplyDarkFrame(form.Handle);
        if (form.IsHandleCreated) ApplyDarkFrame(form.Handle);
    }

    private static void ApplyDarkFrame(IntPtr handle)
    {
        SetFrameValue(handle, FrameAttribute.ImmersiveDark, 1);
        SetFrameValue(handle, FrameAttribute.Corner, 2);
        SetFrameValue(handle, FrameAttribute.Border, ColorTranslator.ToWin32(Border));
        SetFrameValue(handle, FrameAttribute.Caption, ColorTranslator.ToWin32(Canvas));
        SetFrameValue(handle, FrameAttribute.CaptionText, ColorTranslator.ToWin32(Text));
    }

    private static void SetFrameValue(IntPtr handle, FrameAttribute attribute, int value)
    {
        DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
    }
}
