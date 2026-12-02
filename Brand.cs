using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal static class Brand
{
    internal static readonly Icon AppIcon = LoadIcon(SystemInformation.IconSize);
    internal static readonly Icon TrayIcon = LoadIcon(SystemInformation.SmallIconSize);
    private static readonly GraphicsPath Tile = Round(new RectangleF(.5f, .5f, 511, 511), 112);
    private static readonly GraphicsPath Shadow = Round(new RectangleF(90, 108, 332, 314), 74);
    private static readonly RectangleF KeyBounds = new RectangleF(90, 90, 332, 312);
    private static readonly RectangleF CueBounds = new RectangleF(154, 174, 40, 164);
    private static readonly GraphicsPath Key = Round(KeyBounds, 74);
    private static readonly GraphicsPath Cue = Round(CueBounds, 20);
    private static readonly GraphicsPath Play = MakePlayPath();
    private static readonly LinearGradientBrush TileFill = new LinearGradientBrush(new RectangleF(0, 0, 512, 512), Color.FromArgb(0x22, 0x27, 0x33), Color.FromArgb(0x11, 0x14, 0x1B), 45f);
    private static readonly LinearGradientBrush KeyFill = new LinearGradientBrush(KeyBounds, Color.FromArgb(0x46, 0x50, 0x61), Color.FromArgb(0x2C, 0x33, 0x41), LinearGradientMode.Vertical);
    private static readonly LinearGradientBrush CueFill = new LinearGradientBrush(CueBounds, Color.FromArgb(0xFF, 0x4D, 0x4F), Color.FromArgb(0xFF, 0x78, 0x49), LinearGradientMode.Vertical);
    private static readonly Color BorderHighlight = Color.FromArgb(41, Color.White);
    private static readonly Color KeyShadow = Color.FromArgb(0x0C, 0x0F, 0x15);

    private static Icon LoadIcon(Size size)
    {
        using (var stream = typeof(Brand).Assembly.GetManifestResourceStream("MusicCue.ico"))
            return stream == null ? (Icon)SystemIcons.Application.Clone() : new Icon(stream, size);
    }

    internal static GraphicsPath Round(RectangleF box, float radius)
    {
        var path = new GraphicsPath();
        float d = 2 * radius;
        path.AddArc(box.Left, box.Top, d, d, 180, 90);
        path.AddArc(box.Right - d, box.Top, d, d, 270, 90);
        path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
        path.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static Label Text(string text, Font font, Color color)
    {
        return new Label { Text = text, Font = font, ForeColor = color, AutoSize = true, Margin = Padding.Empty };
    }

    private static GraphicsPath MakePlayPath()
    {
        var path = new GraphicsPath();
        AddQuadratic(path, new PointF(224, 177), new PointF(224, 158), new PointF(241, 168));
        path.AddLine(241, 168, 345, 241);
        AddQuadratic(path, new PointF(345, 241), new PointF(367, 256), new PointF(345, 271));
        path.AddLine(345, 271, 241, 344);
        AddQuadratic(path, new PointF(241, 344), new PointF(224, 354), new PointF(224, 335));
        path.CloseFigure();
        return path;
    }

    private static void AddQuadratic(GraphicsPath path, PointF from, PointF control, PointF to)
    {
        const float factor = 2f / 3f;
        path.AddBezier(from, new PointF(from.X + (control.X - from.X) * factor, from.Y + (control.Y - from.Y) * factor),
            new PointF(to.X + (control.X - to.X) * factor, to.Y + (control.Y - to.Y) * factor), to);
    }

    internal static void DrawMark(Graphics graphics, Rectangle bounds)
    {
        int size = Math.Min(bounds.Width, bounds.Height);
        if (size < 1) return;
        float scale = size / 512f;
        var state = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.TranslateTransform(bounds.X + (bounds.Width - size) / 2f, bounds.Y + (bounds.Height - size) / 2f);
            graphics.ScaleTransform(scale, scale);
            graphics.FillPath(TileFill, Tile);
            graphics.DrawPath(StudioTheme.Pen(BorderHighlight, Math.Max(1f, .48f / scale)), Tile);
            graphics.FillPath(StudioTheme.Brush(KeyShadow), Shadow);
            graphics.FillPath(KeyFill, Key);
            graphics.FillPath(CueFill, Cue);
            graphics.FillPath(Brushes.White, Play);
        }
        finally { graphics.Restore(state); }
    }
}

internal sealed class BrandMark : Control
{
    public BrandMark() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
    protected override void OnPaint(PaintEventArgs args) { Brand.DrawMark(args.Graphics, ClientRectangle); }
}
