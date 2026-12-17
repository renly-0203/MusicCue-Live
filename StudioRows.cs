using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal sealed class StudioRow : Panel
{
    internal readonly Cue Cue;
    internal readonly ModernButton Play, Edit, Delete, Switch;
    private bool playing, hover, dragging;
    private double progress, pulse;
    private int keyX, keyColumnWidth, timeX, timeColumnWidth, infoWidth;
    private readonly string title, source, range, groupBadge;
    private readonly string[] shortcut;
    private readonly bool dimmed, conflict, missingFile;
    private readonly List<string> playbackTags = new List<string>(4);
    private static readonly Color ProgressFill = Color.FromArgb(22, StudioTheme.Green);

    internal StudioRow(Cue cue, bool wanted, bool registered, bool missingFile = false, string groupBadge = null)
    {
        Cue = cue;
        this.missingFile = missingFile;
        this.groupBadge = string.IsNullOrWhiteSpace(groupBadge) ? null : groupBadge.Trim();
        dimmed = !wanted;
        conflict = wanted && !registered;
        if (cue.Trigger == CueTrigger.Hold) playbackTags.Add("按住");
        if (cue.Overlay) playbackTags.Add("叠加");
        if (cue.Loop) playbackTags.Add("循环");
        if (cue.VolumePercent != 100) playbackTags.Add(cue.VolumePercent + "%");
        title = CueWindow.SongName(cue);
        shortcut = CueWindow.ShortcutKeys(cue);
        range = cue.StopMilliseconds.HasValue ? StudioTheme.DisplayTime(cue.StartMilliseconds) + " → " + StudioTheme.DisplayTime(cue.StopMilliseconds.Value) : cue.StartMilliseconds == 0 ? "全曲" : StudioTheme.DisplayTime(cue.StartMilliseconds) + " 起播";
        source = Path.GetExtension(cue.LocalFile).TrimStart('.').ToUpperInvariant();
        BackColor = StudioTheme.Canvas;
        AccessibleName = title;
        string warning = missingFile ? "，文件缺失" : conflict ? "，热键冲突" : dimmed ? "，快捷键已禁用" : "";
        AccessibleDescription = source + "，" + CueWindow.Shortcut(cue) + "，" + range + warning;
        if (playbackTags.Count > 0) AccessibleDescription += "，" + string.Join("，", playbackTags);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw | ControlStyles.StandardDoubleClick, true);
        Height = StudioTheme.S(StudioTheme.RowHeight);
        Play = new ModernButton("", StudioGlyph.Play, "试播 " + title) { Round = true, Size = StudioTheme.SizeAt(36, 36) };
        Edit = new ModernButton("", StudioGlyph.Edit, "编辑 " + title) { Quiet = true, Size = StudioTheme.SizeAt(32, 34), Accent = StudioTheme.Muted, HoverAccent = StudioTheme.Text };
        Delete = new ModernButton("", StudioGlyph.Delete, "移除 " + title) { Quiet = true, Size = StudioTheme.SizeAt(32, 34), Accent = StudioTheme.Muted, HoverAccent = StudioTheme.CoralHover };
        Switch = new ModernButton("", StudioGlyph.None, "快捷键 " + title) { Quiet = true, Toggle = true, ToggleOn = registered, Size = StudioTheme.SizeAt(43, 34) };
        Switch.AccessibleRole = AccessibleRole.CheckButton;
        Switch.Accent = wanted && !registered ? StudioTheme.CoralHover : (Color?)null;
        Switch.AccessibleDescription = registered ? "已启用" : wanted ? "快捷键冲突，点击重试" : "已禁用";
        Controls.AddRange(new Control[] { Play, Edit, Delete, Switch });
        MouseEnter += (s, e) => Hover(true); MouseLeave += (s, e) => Hover(ClientRectangle.Contains(PointToClient(Cursor.Position)));
        foreach (Control child in Controls)
        { child.MouseEnter += (s, e) => Hover(true); child.MouseLeave += (s, e) => Hover(ClientRectangle.Contains(PointToClient(Cursor.Position))); }
        Arrange();
    }

    private void Hover(bool value) { if (hover == value) return; hover = value; Redraw(); }

    internal void SetDragging(bool active)
    {
        if (dragging == active) return;
        dragging = active;
        Redraw();
    }

    internal void SetPlaying(bool active, double fraction, double glow)
    {
        if (!active && !playing) return;
        if (active != playing)
        {
            playing = active;
            Play.Glyph = active ? StudioGlyph.Stop : StudioGlyph.Play;
            Play.Accent = active ? StudioTheme.Green : (Color?)null;
            Play.AccessibleName = (active ? "停止 " : "试播 ") + title;
        }
        progress = fraction; pulse = glow; Redraw();
    }

    private void Redraw() { Invalidate(true); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); if (Play != null) Arrange(); }

    private void Arrange()
    {
        int mid = Height / 2;
        Play.Location = new Point(StudioTheme.S(16), mid - Play.Height / 2);
        Switch.Location = new Point(Math.Max(StudioTheme.S(60), Width - StudioTheme.S(55)), mid - Switch.Height / 2);
        Delete.Location = new Point(Switch.Left - StudioTheme.S(35), mid - Delete.Height / 2);
        Edit.Location = new Point(Delete.Left - StudioTheme.S(36), mid - Edit.Height / 2);
        bool compact = Width < StudioTheme.S(680);
        timeColumnWidth = compact ? StudioTheme.S(118) : StudioTheme.S(160);
        keyColumnWidth = compact ? StudioTheme.S(152) : StudioTheme.S(200);
        timeX = Edit.Left - timeColumnWidth;
        keyX = timeX - keyColumnWidth - StudioTheme.S(8);
        infoWidth = keyX - StudioTheme.S(76);
    }

    private Color SurfaceColor { get { return dragging ? StudioTheme.Surface : playing ? StudioTheme.Playing : hover ? StudioTheme.Hover : StudioTheme.Card; } }

    internal void PaintButtonBackdrop(Graphics g, Rectangle bounds)
    {
        g.FillRectangle(StudioTheme.Brush(SurfaceColor), 0, 0, bounds.Width, bounds.Height);
        int width = Math.Min(bounds.Width, (int)(Width * progress) - bounds.Left);
        if (playing && width > 0) g.FillRectangle(StudioTheme.Brush(ProgressFill), 0, 0, width, bounds.Height);
    }

    private void PaintSurface(Graphics g)
    {
        var area = new Rectangle(0, 0, Width - 1, Height - 1);
        if (area.Width < StudioTheme.S(260)) return;
        StudioTheme.Shape(g, area, StudioTheme.RowRadius, SurfaceColor, Color.Transparent);
        if (playing)
        {
            using (var path = Brand.Round(new RectangleF(1, 1, Width - 3, Height - 3), StudioTheme.Sf(StudioTheme.RowRadius)))
            {
                var state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                if (progress > 0) g.FillRectangle(StudioTheme.Brush(ProgressFill), 0, 0, (int)(Width * progress), Height);
                g.Restore(state);
            }
            var indicatorState = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color indicator = StudioTheme.Blend(StudioTheme.Playing, StudioTheme.Green, .57 + .40 * Math.Round(pulse * 12) / 12);
            Pen indicatorPen = StudioTheme.Pen(indicator, StudioTheme.Sf(3), true);
            g.DrawLine(indicatorPen, StudioTheme.S(3), StudioTheme.S(12), StudioTheme.S(3), Height - StudioTheme.S(13));
            g.Restore(indicatorState);
        }
        if (hover || dragging)
        {
            var gripBrush = StudioTheme.Brush(dragging ? StudioTheme.Coral : StudioTheme.DimText);
            int gx = StudioTheme.S(6);
            int gy = (Height - StudioTheme.S(14)) / 2;
            int dot = Math.Max(2, StudioTheme.S(2));
            for (int r = 0; r < 3; r++)
            {
                g.FillRectangle(gripBrush, gx, gy + r * StudioTheme.S(5), dot, dot);
                g.FillRectangle(gripBrush, gx + StudioTheme.S(4), gy + r * StudioTheme.S(5), dot, dot);
            }
        }
        StudioTheme.Shape(g, area, StudioTheme.RowRadius, Color.Transparent, dragging ? StudioTheme.Coral : StudioTheme.Border);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        PaintSurface(g);
        DrawText(g, title, StudioTheme.Strong, new Rectangle(StudioTheme.S(64), StudioTheme.S(7), Math.Max(StudioTheme.S(20), infoWidth), StudioTheme.S(25)), dimmed ? StudioTheme.Muted : StudioTheme.Text);
        var labelFont = StudioTheme.Small;
        int sourceWidth = TextRenderer.MeasureText(g, source, labelFont, Size.Empty, TextFormatFlags.NoPadding).Width + StudioTheme.S(14);
        var badge = new Rectangle(StudioTheme.S(64), StudioTheme.S(33), sourceWidth, StudioTheme.S(20));
        StudioTheme.Shape(g, badge, 5, dimmed ? StudioTheme.MutedBadge : StudioTheme.Surface, StudioTheme.Border);
        DrawText(g, source, labelFont, Rectangle.Inflate(badge, -StudioTheme.S(6), 0), dimmed ? StudioTheme.DimText : StudioTheme.Muted);
        int nextBadge = badge.Right + StudioTheme.S(6);
        int badgeLimit = keyX - StudioTheme.S(8);
        if (groupBadge != null)
            DrawBadge(g, groupBadge, badge.Y, badge.Height, ref nextBadge, badgeLimit, false);
        if (missingFile || conflict)
        {
            string label = missingFile ? "文件缺失" : "热键冲突";
            DrawBadge(g, label, badge.Y, badge.Height, ref nextBadge, badgeLimit, true);
        }
        const string playingText = "播放中";
        int playingWidth = playing ? TextRenderer.MeasureText(g, playingText, labelFont, Size.Empty, TextFormatFlags.NoPadding).Width + StudioTheme.S(1) : 0;
        bool fitsPlaying = playing && nextBadge + playingWidth <= badgeLimit;
        int tagLimit = fitsPlaying ? badgeLimit - playingWidth - StudioTheme.S(6) : badgeLimit;
        foreach (string tag in playbackTags)
            if (!DrawBadge(g, tag, badge.Y, badge.Height, ref nextBadge, tagLimit, false)) break;
        if (fitsPlaying) DrawText(g, playingText, labelFont, new Rectangle(nextBadge, badge.Y, playingWidth, badge.Height), StudioTheme.Green);
        KeyCaps.Draw(g, shortcut, keyX, (Height - StudioTheme.S(26)) / 2, StudioTheme.S(26), keyColumnWidth, dimmed);
        Font timeFont = range == "全曲" ? labelFont : StudioTheme.Time;
        int timeWidth = Math.Min(timeColumnWidth - StudioTheme.S(8), TextRenderer.MeasureText(g, range, timeFont, Size.Empty, TextFormatFlags.NoPadding).Width + StudioTheme.S(16));
        var time = new Rectangle(timeX + (timeColumnWidth - timeWidth) / 2 - StudioTheme.S(4), (Height - StudioTheme.S(27)) / 2, timeWidth, StudioTheme.S(27));
        StudioTheme.Shape(g, time, 7, dimmed ? StudioTheme.MutedBadge : StudioTheme.Surface, StudioTheme.Border);
        DrawText(g, range, timeFont, Rectangle.Inflate(time, -StudioTheme.S(7), 0), dimmed ? StudioTheme.DimText : StudioTheme.Secondary);
    }

    private static bool DrawBadge(Graphics g, string text, int y, int height, ref int x, int limit, bool warning)
    {
        int width = TextRenderer.MeasureText(g, text, StudioTheme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + StudioTheme.S(14);
        if (x + width > limit) return false;
        var bounds = new Rectangle(x, y, width, height);
        StudioTheme.Shape(g, bounds, 5, warning ? StudioTheme.ConflictFill : StudioTheme.Surface,
            warning ? StudioTheme.ConflictEdge : StudioTheme.Border);
        DrawText(g, text, StudioTheme.Small, Rectangle.Inflate(bounds, -StudioTheme.S(6), 0),
            warning ? StudioTheme.Conflict : StudioTheme.Muted);
        x = bounds.Right + StudioTheme.S(6);
        return true;
    }

    private static void DrawText(Graphics g, string text, Font font, Rectangle area, Color color)
    { TextRenderer.DrawText(g, text, font, area, color, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis); }
}
