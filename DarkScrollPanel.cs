using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Clips the content to a viewport and paints its vertical scrollbar in client space.
internal sealed class DarkScrollPanel : Panel, IMessageFilter
{
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    private static readonly HashSet<ContextMenuStrip> openMenus = new HashSet<ContextMenuStrip>();
    private static readonly int RailWidth = StudioTheme.S(9), Gap = StudioTheme.S(8);
    private readonly Panel viewport = new Panel { Margin = Padding.Empty };
    private Control content;
    private Func<int, int> measure;
    private int extent, offset, dragOrigin, dragOffset, wheelDelta;
    private bool scrolling, layingOut, dragging, included;
    internal bool ScrollbarVisible { get { return scrolling; } }
    internal int ContentOffset { get { return offset; } }
    internal int ContentWidth { get { return viewport.ClientSize.Width; } }
    internal Rectangle ViewportBounds { get { return viewport.Bounds; } }

    internal DarkScrollPanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Controls.Add(viewport);
        TabStop = false;
    }

    internal void Mount(Control child, Func<int, int> measureHeight)
    {
        content = child;
        measure = measureHeight;
        child.Dock = DockStyle.None;
        viewport.Controls.Add(child);
        WatchFocus(child);
        Reflow();
    }

    private void WatchFocus(Control control)
    {
        control.Enter += (sender, args) => Reveal(control);
        control.ControlAdded += (sender, args) => WatchFocus(args.Control);
        foreach (Control child in control.Controls) WatchFocus(child);
    }

    private void Reveal(Control control)
    {
        if (!scrolling || control == content || control.HasChildren || !control.IsHandleCreated) return;
        var top = viewport.PointToClient(control.PointToScreen(Point.Empty)).Y;
        if (top < 0) ScrollTo(offset + top);
        else if (top + control.Height > viewport.Height) ScrollTo(offset + top + control.Height - viewport.Height);
    }

    protected override void OnHandleCreated(EventArgs args)
    {
        base.OnHandleCreated(args);
        Application.AddMessageFilter(this);
        included = true;
    }
    protected override void OnHandleDestroyed(EventArgs args)
    {
        if (included) { Application.RemoveMessageFilter(this); included = false; }
        base.OnHandleDestroyed(args);
    }
    protected override void OnSizeChanged(EventArgs args)
    {
        base.OnSizeChanged(args);
        Reflow();
    }

    internal void Reflow()
    {
        if (layingOut || content == null || Width < 1 || Height < 1) return;
        layingOut = true;
        try
        {
            int width = Width;
            extent = measure(width);
            scrolling = extent > Height;
            if (scrolling) { width = Math.Max(1, Width - RailWidth - Gap); extent = measure(width); }
            viewport.SetBounds(0, 0, width, Height);
            offset = Math.Max(0, Math.Min(offset, extent - Height));
            content.SetBounds(0, -offset, width, Math.Max(1, extent));
            Invalidate();
        }
        finally { layingOut = false; }
    }

    internal void ScrollTo(int value)
    {
        int next = Math.Max(0, Math.Min(value, extent - Height));
        if (next == offset || content == null) return;
        offset = next;
        content.Top = -offset;
        Invalidate();
    }

    public bool PreFilterMessage(ref Message message)
    {
        if (message.Msg != 0x020A || !scrolling || !Visible || IsDisposed || !IsHandleCreated) return false;
        if (openMenus.Count != 0) return false;
        long packed = message.LParam.ToInt64();
        var point = new Point((short)packed, (short)(packed >> 16));
        if (!ClientRectangle.Contains(PointToClient(point))) return false;
        IntPtr hovered = WindowFromPoint(point);
        if (hovered != Handle && !IsChild(Handle, hovered)) return false;
        wheelDelta += (short)(message.WParam.ToInt64() >> 16);
        int notches = wheelDelta / 120;
        wheelDelta -= notches * 120;
        int lines = SystemInformation.MouseWheelScrollLines;
        if (notches != 0) ScrollTo(offset - notches * (lines < 0 ? Height : StudioTheme.S(24) * lines));
        return true;
    }

    internal static void TrackMenu(ContextMenuStrip menu)
    {
        menu.Opened += (sender, e) => openMenus.Add(menu);
        menu.Closed += (sender, e) => openMenus.Remove(menu);
        menu.Disposed += (sender, e) => openMenus.Remove(menu);
    }

    private Rectangle Track { get { return new Rectangle(Width - RailWidth, StudioTheme.S(2), RailWidth, Math.Max(1, Height - StudioTheme.S(4))); } }
    private Rectangle Thumb
    {
        get
        {
            var rail = Track;
            int height = Math.Min(rail.Height, Math.Max(StudioTheme.S(23), (int)((long)rail.Height * Height / Math.Max(1, extent))));
            int top = rail.Top + (int)((long)(rail.Height - height) * offset / Math.Max(1, extent - Height));
            return new Rectangle(rail.X + StudioTheme.S(1), top, RailWidth - 2 * StudioTheme.S(1), height);
        }
    }
    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        if (!scrolling) return;
        StudioTheme.Shape(args.Graphics, Track, 4, StudioTheme.Surface, Color.Transparent);
        StudioTheme.Shape(args.Graphics, Thumb, 3, dragging ? StudioTheme.Muted : StudioTheme.KeyHighlight, Color.Transparent);
    }
    protected override void OnMouseDown(MouseEventArgs args)
    {
        base.OnMouseDown(args);
        if (!scrolling || args.Button != MouseButtons.Left || !Track.Contains(args.Location)) return;
        var thumb = Thumb;
        if (!thumb.Contains(args.Location)) { ScrollTo(offset + (args.Y < thumb.Top ? -Height : Height)); return; }
        dragOrigin = args.Y;
        dragOffset = offset;
        dragging = true;
        Capture = true;
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs args)
    {
        base.OnMouseMove(args);
        if (!dragging) return;
        int available = Track.Height - Thumb.Height;
        if (available > 0) ScrollTo(dragOffset + (int)((long)(args.Y - dragOrigin) * (extent - Height) / available));
    }
    protected override void OnMouseUp(MouseEventArgs args) { base.OnMouseUp(args); if (dragging) Capture = false; }
    protected override void OnMouseCaptureChanged(EventArgs args) { base.OnMouseCaptureChanged(args); dragging = false; Invalidate(); }
}
