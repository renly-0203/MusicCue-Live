using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class StudioEmptyState : Control
{
    private string subtitle = "";
    private bool showGuide;

    internal StudioEmptyState()
    {
        BackColor = StudioTheme.Canvas;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    internal void SetMode(bool guide, string customTitle = null, string customSubtitle = null)
    {
        showGuide = guide;
        Text = customTitle ?? (guide ? "还没有声音绑定" : "没有匹配的声音");
        subtitle = customSubtitle ?? (guide ? "点击「添加本地音频」，或将 MP3 / WAV / M4A / FLAC 等文件拖放到此处" : "按 Esc 或点击搜索框右侧 × 清空筛选");
        AccessibleName = Text;
        AccessibleDescription = subtitle;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int width = Math.Min(StudioTheme.S(520), Width - StudioTheme.S(24));
        int height = Math.Min(StudioTheme.S(122), Height - StudioTheme.S(12));
        if (width <= 0 || height <= 0) return;
        var card = new Rectangle((Width - width) / 2, (Height - height) / 2, width, height);
        if (showGuide) StudioDropHint.DrawOutline(e.Graphics, card, StudioTheme.Card, StudioTheme.GhostBorder);

        int center = card.Top + card.Height / 2;
        int textInset = StudioTheme.S(14);
        int textWidth = Math.Max(1, card.Width - 2 * textInset);
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, Text, StudioTheme.Strong,
            new Rectangle(card.Left + textInset, center - StudioTheme.S(24), textWidth, StudioTheme.S(24)), StudioTheme.Text, flags);
        TextRenderer.DrawText(e.Graphics, subtitle, StudioTheme.Small,
            new Rectangle(card.Left + textInset, center + StudioTheme.S(2), textWidth, StudioTheme.S(38)),
            StudioTheme.Muted, flags | TextFormatFlags.WordBreak);
    }
}

internal sealed class StudioDropHint : Control
{
    internal StudioDropHint()
    {
        AccessibleName = "松开鼠标以添加本地音频";
        Visible = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    private Rectangle Badge
    {
        get
        {
            int width = Math.Min(Width, StudioTheme.S(220));
            return new Rectangle((Width - width) / 2, 0, width, Math.Min(Height, StudioTheme.S(30)));
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        int rim = StudioTheme.S(6);
        var next = new Region(ClientRectangle);
        var inside = Rectangle.Inflate(ClientRectangle, -rim, -rim);
        if (inside.Width > 0 && inside.Height > 0) next.Exclude(inside);
        next.Union(Badge);
        var previous = Region;
        Region = next;
        if (previous != null) previous.Dispose();
    }

    protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(StudioTheme.Canvas); }

    protected override void OnPaint(PaintEventArgs e)
    {
        DrawOutline(e.Graphics, Rectangle.Inflate(ClientRectangle, -StudioTheme.S(2), -StudioTheme.S(2)), Color.Transparent, StudioTheme.CoralHover);
        StudioTheme.Shape(e.Graphics, Badge, 8, StudioTheme.Card, StudioTheme.ConflictEdge);
        TextRenderer.DrawText(e.Graphics, AccessibleName, StudioTheme.Small, Badge, StudioTheme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    internal static void DrawOutline(Graphics graphics, Rectangle area, Color fill, Color edge)
    {
        if (area.Width <= 2 || area.Height <= 2) return;
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var box = new RectangleF(area.X + .5f, area.Y + .5f, area.Width - 1f, area.Height - 1f);
        float radius = Math.Min(StudioTheme.Sf(12), (Math.Min(box.Width, box.Height) - 1f) / 2f);
        using (var outline = Brand.Round(box, radius))
        using (var pen = new Pen(edge, Math.Max(1f, StudioTheme.Sf(1))) { DashStyle = DashStyle.Dash })
        {
            if (fill.A != 0) graphics.FillPath(StudioTheme.Brush(fill), outline);
            graphics.DrawPath(pen, outline);
        }
        graphics.Restore(state);
    }
}
