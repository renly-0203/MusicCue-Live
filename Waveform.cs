using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class VolumeSlider : Control
{
    private int level = 100;
    private bool overKnob;
    internal event EventHandler ValueChanged;
    internal int Level
    {
        get { return level; }
        set
        {
            int next = Math.Max(0, Math.Min(150, value));
            if (level == next) return;
            level = next;
            AccessibleDescription = level + "%";
            Invalidate();
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }
    }
    private int TrackWidth { get { return Math.Max(1, Width - StudioTheme.S(72)); } }
    internal VolumeSlider()
    {
        AccessibleName = "独立音量"; AccessibleRole = AccessibleRole.Slider; TabStop = true;
        SetStyle((ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer) | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(StudioTheme.Card);
        if (Focused) StudioTheme.Shape(g, ClientRectangle, 8, Color.Transparent, StudioTheme.FocusRing);
        int y = Height / 2, x = StudioTheme.S(12) + TrackWidth * Level / 150;
        int unity = StudioTheme.S(12) + TrackWidth * 100 / 150;
        g.DrawLine(StudioTheme.Pen(StudioTheme.GhostBorder, StudioTheme.Sf(4), true), StudioTheme.S(12), y, StudioTheme.S(12) + TrackWidth, y);
        if (x > StudioTheme.S(12)) g.DrawLine(StudioTheme.Pen(StudioTheme.Coral, StudioTheme.Sf(4), true), StudioTheme.S(12), y, Math.Min(x, unity), y);
        if (x > unity) g.DrawLine(StudioTheme.Pen(StudioTheme.Amber, StudioTheme.Sf(4), true), unity, y, x, y);
        g.DrawLine(StudioTheme.Pen(StudioTheme.Muted), unity, y - StudioTheme.S(6), unity, y + StudioTheme.S(6));
        int knob = StudioTheme.S((overKnob || Capture) ? 13 : 11);
        var knobBounds = new Rectangle(x - knob / 2, y - knob / 2, knob, knob);
        g.FillEllipse(StudioTheme.Brush(StudioTheme.Text), knobBounds);
        g.DrawEllipse(StudioTheme.Pen(StudioTheme.Canvas), knobBounds);
        TextRenderer.DrawText(g, Level + "%", StudioTheme.Time, new Rectangle(Width - StudioTheme.S(51), 0, StudioTheme.S(48), Height),
            Level > 100 ? StudioTheme.Amber : StudioTheme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); Capture = true; SetAt(e.X); } }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Capture) SetAt(e.X);
        bool hit = Math.Abs(e.X - (StudioTheme.S(12) + TrackWidth * Level / 150)) <= StudioTheme.S(9) && Math.Abs(e.Y - Height / 2) <= StudioTheme.S(9);
        if (hit != overKnob) { overKnob = hit; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (overKnob) { overKnob = false; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Capture = false; }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool ProcessCmdKey(ref Message m, Keys key)
    {
        if (key == Keys.Left || key == Keys.Down || key == Keys.Right || key == Keys.Up)
        { Level += key == Keys.Left || key == Keys.Down ? -1 : 1; return true; }
        return base.ProcessCmdKey(ref m, key);
    }
    private void SetAt(int x) { Level = (int)Math.Round((x - StudioTheme.S(12)) * 150.0 / TrackWidth); }
}

internal sealed class Waveform : Control
{
    private WaveformData wave;
    private long start;
    private long? end;
    private bool dragging, moveEnd;
    internal string Message = "选择音频以显示波形";
    internal event Action<long, long?> Changed;
    internal event Action Preview;

    internal Waveform()
    {
        AccessibleName = "片段波形选择器";
        Height = StudioTheme.S(96);
        TabStop = true;
        SetStyle((ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer) | ControlStyles.ResizeRedraw, true);
    }

    internal void SetWave(WaveformData data) { wave = data; Invalidate(); }
    internal void SetRange(long from, long? to) { start = from; end = to; Invalidate(); }
    private int X(double ms) { return StudioTheme.S(12) + (int)Math.Round(Math.Min(1, Math.Max(0, ms / wave.Duration)) * Math.Max(1, Width - StudioTheme.S(25))); }
    private long TimeAt(int x) { return (long)Math.Round(Math.Min(1, Math.Max(0, (double)(x - StudioTheme.S(12)) / Math.Max(1, Width - StudioTheme.S(25)))) * wave.Duration); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(StudioTheme.Card);
        StudioTheme.Shape(g, ClientRectangle, 8, StudioTheme.Canvas, Focused ? StudioTheme.Coral : StudioTheme.Border);
        if (wave == null || wave.Duration <= 0)
        {
            TextRenderer.DrawText(g, Message, StudioTheme.Small, ClientRectangle, StudioTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        int left = X(start), right = X(end ?? (long)wave.Duration);
        var selection = new Rectangle(left, StudioTheme.S(10), Math.Max(0, right - left), Math.Max(1, Height - StudioTheme.S(37)));
        if (selection.Width > 0)
        {
            var fill = Color.FromArgb(34, StudioTheme.Green);
            if (selection.Width > StudioTheme.S(4)) StudioTheme.Shape(g, selection, 5, fill, Color.Transparent);
            else g.FillRectangle(StudioTheme.Brush(fill), selection);
        }
        int middle = StudioTheme.S(10) + selection.Height / 2;
        var subdued = StudioTheme.Pen(StudioTheme.KeyHighlight);
        var bright = StudioTheme.Pen(StudioTheme.Green);
        {
            for (int x = StudioTheme.S(12); x < Width - StudioTheme.S(12); x += StudioTheme.S(2))
            {
                int i = (x - StudioTheme.S(12)) * (wave.Peaks.Length - 1) / Math.Max(1, Width - 2 * StudioTheme.S(12));
                int size = Math.Max(1, (int)(wave.Peaks[i] * Math.Max(1, selection.Height / 2 - StudioTheme.S(4))));
                g.DrawLine(x >= left && x <= right ? bright : subdued, x, middle - size, x, middle + size);
            }
        }
        Marker(g, left); Marker(g, right);
        var format = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(g, StudioTheme.DisplayTime(start), StudioTheme.KeyFont, new Rectangle(StudioTheme.S(12), Height - StudioTheme.S(21), StudioTheme.S(110), StudioTheme.S(17)), StudioTheme.Text, format);
        TextRenderer.DrawText(g, StudioTheme.DisplayTime(end ?? (long)wave.Duration), StudioTheme.KeyFont, new Rectangle(Width - StudioTheme.S(125), Height - StudioTheme.S(21), StudioTheme.S(113), StudioTheme.S(17)), StudioTheme.Text, format | TextFormatFlags.Right);
    }

    private void Marker(Graphics g, int x)
    {
        g.DrawLine(StudioTheme.Pen(StudioTheme.Coral, StudioTheme.Sf(2)), x, StudioTheme.S(9), x, Height - StudioTheme.S(25));
        StudioTheme.Shape(g, new Rectangle(x - StudioTheme.S(4), StudioTheme.S(8), StudioTheme.S(9), StudioTheme.S(14)), 3, StudioTheme.Coral, Color.Transparent);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || wave == null || wave.Duration <= 0) return;
        Focus(); Capture = true; dragging = true;
        moveEnd = Math.Abs(e.X - X(end ?? (long)wave.Duration)) <= Math.Abs(e.X - X(start));
        Change(TimeAt(e.X));
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging) Change(TimeAt(e.X));
        bool nearHandle = wave != null && wave.Duration > 0 && e.Y >= StudioTheme.S(5) && e.Y < Height - StudioTheme.S(23) &&
            (Math.Abs(e.X - X(start)) <= StudioTheme.S(8) || Math.Abs(e.X - X(end ?? (long)wave.Duration)) <= StudioTheme.S(8));
        Cursor = dragging || nearHandle ? Cursors.SizeWE : Cursors.Default;
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (!dragging) Cursor = Cursors.Default; }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; Capture = false; }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) dragging = false; }
    protected override bool ProcessCmdKey(ref Message message, Keys key)
    {
        if (key == Keys.Space) { if (Preview != null) Preview(); return true; }
        var code = key & Keys.KeyCode;
        if (wave == null || (code != Keys.Left && code != Keys.Right)) return base.ProcessCmdKey(ref message, key);
        moveEnd = (key & Keys.Shift) != 0;
        long active = moveEnd ? end ?? (long)wave.Duration : start;
        int step = moveEnd && !end.HasValue && code == Keys.Left ? 101 : 100;
        Change(active + (code == Keys.Left ? -step : step));
        return true;
    }
    private void Change(long value)
    {
        long maximum = (long)wave.Duration;
        if (moveEnd)
        {
            long stop = Math.Max(Math.Min(maximum, start + 1), Math.Min(maximum, value));
            end = maximum - stop <= 100 ? (long?)null : stop;
        }
        else start = Math.Max(0, Math.Min((end ?? maximum) - 1, value));
        if (Changed != null) Changed(start, end);
        Invalidate();
    }
}
