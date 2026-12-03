using System;
using System.Drawing;
using System.Windows.Forms;

internal class ModernButton : Button
{
    internal StudioGlyph Glyph;
    internal bool Primary, Quiet, Ghost, Danger, Round, Toggle, ToggleOn;
    internal Color? Accent;
    internal Color? HoverAccent;
    internal bool ActiveAccent;
    internal string Hint;
    private bool over, down;

    internal ModernButton(string text, StudioGlyph icon, string name = null)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Text = text; Glyph = icon; AccessibleName = name ?? text;
        Cursor = Cursors.Hand; FlatStyle = FlatStyle.Flat; BackColor = StudioTheme.Canvas;
        ForeColor = StudioTheme.Text; Font = StudioTheme.Strong; Margin = Padding.Empty;
        Size = StudioTheme.SizeAt(100, StudioTheme.InputHeight);
        MouseEnter += (s, e) => { over = true; Invalidate(); };
        MouseLeave += (s, e) => { over = down = false; Invalidate(); };
        MouseDown += (s, e) => { down = true; Invalidate(); };
        MouseUp += (s, e) => { down = false; Invalidate(); };
        GotFocus += (s, e) => Invalidate(); LostFocus += (s, e) => Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        #if !INSTALLER
        var row = Parent as StudioRow;
        if (row != null) row.PaintButtonBackdrop(g, Bounds);
        else
        #endif
            g.FillRectangle(StudioTheme.Brush(Parent == null ? BackColor : Parent.BackColor), ClientRectangle);
        var rect = Rectangle.Inflate(ClientRectangle, -StudioTheme.S(1), -StudioTheme.S(1));
        Color accent = ((over || Focused) ? HoverAccent : null) ?? Accent ?? (Danger ? StudioTheme.CoralHover : StudioTheme.Text);
        var fill = !Enabled ? StudioTheme.Card : (Primary ? (down ? StudioTheme.CoralPressed : over ? StudioTheme.CoralHover : StudioTheme.Coral) : (over || down ? StudioTheme.Hover : Quiet || Ghost ? Color.Transparent : StudioTheme.Surface));
        if (Ghost && Enabled) accent = StudioTheme.Secondary;
        var line = Focused ? StudioTheme.CoralHover : Primary || Quiet ? Color.Transparent : ActiveAccent ? StudioTheme.ActiveEdge : Danger ? StudioTheme.Blend(StudioTheme.Border, StudioTheme.Coral, .55) : StudioTheme.GhostBorder;
        StudioTheme.Shape(g, rect, Round ? 17 : StudioTheme.ButtonRadius, fill, line);
        if (Toggle)
        {
            var track = new Rectangle((Width - StudioTheme.S(35)) / 2, (Height - StudioTheme.S(19)) / 2, StudioTheme.S(35), StudioTheme.S(19));
            Color trackFill = Enabled && ToggleOn ? StudioTheme.Playing : StudioTheme.Surface;
            Color trackEdge = !Enabled ? StudioTheme.Border : ToggleOn ? StudioTheme.Green : Accent ?? StudioTheme.GhostBorder;
            Color knob = !Enabled ? StudioTheme.Disabled : ToggleOn ? StudioTheme.Green : StudioTheme.Muted;
            StudioTheme.Shape(g, track, 9, trackFill, trackEdge);
            var state = g.Save();
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(StudioTheme.Brush(knob), track.X + StudioTheme.S(ToggleOn ? 19 : 4), track.Y + (track.Height - StudioTheme.S(11)) / 2, StudioTheme.S(11), StudioTheme.S(11));
            g.Restore(state);
            return;
        }
        if (!Enabled) accent = StudioTheme.Disabled;
        if (Primary) accent = Enabled ? StudioTheme.OnCoral : StudioTheme.Disabled;
        int textWidth = Text.Length == 0 ? 0 : TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int iconWidth = Glyph == StudioGlyph.None ? 0 : StudioTheme.S(Text.Length == 0 ? 16 : 24);
        int rightInset = StudioTheme.S(11);
        int hintWidth = string.IsNullOrEmpty(Hint) ? 0 : KeyCaps.KeyWidth(g, Hint);
        int contentRight = hintWidth == 0 ? Width : Width - rightInset - hintWidth - StudioTheme.S(6);
        int x = Math.Max(StudioTheme.S(5), (contentRight - textWidth - iconWidth) / 2);
        if (Glyph != StudioGlyph.None) StudioIcons.Draw(g, Glyph, x, (Height - StudioTheme.S(16)) / 2, accent);
        if (Text.Length > 0)
        {
            var text = new Rectangle(x + iconWidth, 0, Math.Max(0, contentRight - x - iconWidth), Height);
            TextRenderer.DrawText(g, Text, Font, text, accent, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
        if (hintWidth != 0) KeyCaps.Draw(g, Hint, Width - rightInset - hintWidth, (Height - StudioTheme.S(22)) / 2, StudioTheme.S(22), hintWidth);
    }
}

