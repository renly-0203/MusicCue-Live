using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal enum StudioGlyph { None, Add, Link, Play, Stop, Edit, Delete, Settings, Search, Down, Clear, Pin, Folder }

internal static class StudioIcons
{
    internal static void Draw(Graphics g, StudioGlyph icon, int x, int y, Color color)
    {
        var saved = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(StudioTheme.Scale, StudioTheme.Scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var pen = StudioTheme.Pen(color, 1.55F, true);
        var fill = StudioTheme.Brush(color);
        {
            switch (icon)
            {
                case StudioGlyph.Add: g.DrawLine(pen, 2, 8, 14, 8); g.DrawLine(pen, 8, 2, 8, 14); break;
                case StudioGlyph.Link: g.DrawArc(pen, 1, 4, 9, 8, 70, 240); g.DrawArc(pen, 6, 4, 9, 8, 250, 240); g.DrawLine(pen, 5, 8, 11, 8); break;
                case StudioGlyph.Play: g.FillPolygon(fill, new[] { new Point(5, 2), new Point(14, 8), new Point(5, 14) }); break;
                case StudioGlyph.Stop: g.FillRectangle(fill, 3, 3, 10, 10); break;
                case StudioGlyph.Edit: g.DrawPolygon(pen, new[] { new Point(2, 14), new Point(3, 10), new Point(11, 2), new Point(14, 5), new Point(6, 13) }); break;
                case StudioGlyph.Delete: g.DrawLines(pen, new[] { new Point(4, 5), new Point(5, 14), new Point(11, 14), new Point(12, 5) }); g.DrawLine(pen, 2, 4, 14, 4); g.DrawLine(pen, 6, 2, 10, 2); break;
                case StudioGlyph.Settings: g.DrawLine(pen, 2, 4, 14, 4); g.DrawLine(pen, 2, 8, 14, 8); g.DrawLine(pen, 2, 12, 14, 12); g.FillEllipse(fill, 5, 1.5f, 4, 5); g.FillEllipse(fill, 9, 5.5f, 4, 5); g.FillEllipse(fill, 4, 9.5f, 4, 5); break;
                case StudioGlyph.Search: g.DrawEllipse(pen, 2, 2, 9, 9); g.DrawLine(pen, 10, 10, 14, 14); break;
                case StudioGlyph.Down: g.DrawLines(pen, new[] { new Point(4, 6), new Point(8, 10), new Point(12, 6) }); break;
                case StudioGlyph.Clear: g.DrawLine(pen, 4, 4, 12, 12); g.DrawLine(pen, 12, 4, 4, 12); break;
                case StudioGlyph.Pin: g.DrawLines(pen, new[] { new Point(5, 2), new Point(11, 2), new Point(11, 8), new Point(13, 10), new Point(3, 10), new Point(5, 8), new Point(5, 2) }); g.DrawLine(pen, 8, 10, 8, 15); break;
                case StudioGlyph.Folder: g.DrawPolygon(pen, new[] { new Point(2, 3), new Point(6, 3), new Point(8, 5), new Point(14, 5), new Point(14, 13), new Point(2, 13) }); break;
            }
        }
        g.Restore(saved);
    }
}

internal static class KeyCaps
{
    internal static int KeyWidth(Graphics g, string key)
    { return Math.Max(StudioTheme.S(24), TextRenderer.MeasureText(g, key, StudioTheme.KeyFont, Size.Empty, TextFormatFlags.NoPadding).Width + StudioTheme.S(12)); }

    internal static void Draw(Graphics g, string shortcut, int x, int y, int height, int available)
    {
        Draw(g, shortcut.Split('+'), x, y, height, available);
    }

    internal static void Draw(Graphics g, string[] keys, int x, int y, int height, int available, bool dimmed = false)
    {
        foreach (string key in keys)
        {
            if (key.Length == 0) continue;
            int width = KeyWidth(g, key);
            if (width > available) break;
            StudioTheme.Shape(g, new Rectangle(x, y, width, height), 5, StudioTheme.KeyShadow, Color.Transparent);
            var raised = new Rectangle(x, y, width, height - StudioTheme.S(2));
            StudioTheme.Shape(g, raised, 5, dimmed ? StudioTheme.MutedBadge : StudioTheme.Key, dimmed ? StudioTheme.Border : StudioTheme.GhostBorder);
            g.DrawLine(StudioTheme.Pen(dimmed ? StudioTheme.MutedKeyEdge : StudioTheme.KeyHighlight), x + StudioTheme.S(5), y + StudioTheme.S(1), x + width - StudioTheme.S(6), y + StudioTheme.S(1));
            TextRenderer.DrawText(g, key, StudioTheme.KeyFont, raised, dimmed ? StudioTheme.DimText : StudioTheme.Text, TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            x += width + StudioTheme.S(4); available -= width + StudioTheme.S(4);
        }
    }
}

internal sealed class StudioInput : Control
{
    internal readonly TextBox Input;
    private readonly StudioGlyph glyph;
    private readonly Label hint;
    private readonly SearchClearButton clearSearch;
    private readonly ToolTip clearTip;
    internal StudioInput(string name, string placeholder = null, StudioGlyph icon = StudioGlyph.None, bool numeric = false)
    {
        glyph = icon;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Height = StudioTheme.S(StudioTheme.InputHeight); TabStop = false; BackColor = StudioTheme.Card;
        Input = new TextBox { BorderStyle = BorderStyle.None, Font = numeric ? StudioTheme.Time : StudioTheme.Body,
            BackColor = StudioTheme.Surface, ForeColor = StudioTheme.Text, AccessibleName = name, AutoSize = false };
        Controls.Add(Input);
        if (glyph == StudioGlyph.Search && !string.IsNullOrEmpty(placeholder))
        {
            hint = new Label { Text = placeholder, Font = Input.Font, ForeColor = StudioTheme.Muted,
                BackColor = StudioTheme.Surface, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Cursor = Cursors.IBeam };
            hint.Click += (sender, args) => Input.Focus();
            Controls.Add(hint);
            hint.BringToFront();
            Input.TextChanged += (sender, args) => UpdateHint();
        }
        else if (!string.IsNullOrEmpty(placeholder)) Input.HandleCreated += (s, e) => SendMessage(Input.Handle, 0x1501, IntPtr.Zero, placeholder);
        if (glyph == StudioGlyph.Search)
        {
            clearSearch = new SearchClearButton { Visible = false };
            clearSearch.Click += (s, e) => { Input.Clear(); Input.Focus(); };
            clearTip = new ToolTip();
            clearTip.SetToolTip(clearSearch, "清空搜索");
            Controls.Add(clearSearch);
            Input.TextChanged += (s, e) => Arrange();
        }
        Input.GotFocus += (s, e) => { UpdateHint(); Invalidate(); };
        Input.LostFocus += (s, e) => { UpdateHint(); Invalidate(); };
        Arrange();
        UpdateHint();
    }
    private void UpdateHint() { if (hint != null) hint.Visible = !Input.Focused && Input.TextLength == 0; }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
    private void Arrange()
    {
        if (Input == null) return;
        int left = StudioTheme.S(glyph == StudioGlyph.None ? 12 : 34);
        int textHeight = Input.PreferredHeight + StudioTheme.S(3);
        int right = StudioTheme.S(10);
        if (clearSearch != null)
        {
            bool hasText = Input.TextLength > 0;
            int size = StudioTheme.S(24);
            clearSearch.SetBounds(Width - size - StudioTheme.S(7), (Height - size) / 2, size, size);
            clearSearch.Visible = hasText;
            if (hasText) right = size + StudioTheme.S(11);
        }
        Input.SetBounds(left, Math.Max(0, (Height - textHeight) / 2 + StudioTheme.S(1)), Math.Max(1, Width - left - right), textHeight);
        if (hint != null) hint.SetBounds(left, Input.Top - StudioTheme.S(1), Input.Width, Input.Height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && clearTip != null) clearTip.Dispose();
        base.Dispose(disposing);
    }

    private sealed class SearchClearButton : StudioFieldButton
    {
        private bool hovered;

        internal SearchClearButton() : base("清空搜索")
        {
            TabStop = false;
            MouseEnter += (s, e) => { hovered = true; Invalidate(); };
            MouseLeave += (s, e) => { hovered = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.FillRectangle(StudioTheme.Brush(StudioTheme.Surface), ClientRectangle);
            int iconSize = StudioTheme.S(16);
            StudioIcons.Draw(e.Graphics, StudioGlyph.Clear, (Width - iconSize) / 2, (Height - iconSize) / 2,
                hovered ? StudioTheme.Text : StudioTheme.Muted);
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, string value);
    protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Parent == null ? BackColor : Parent.BackColor); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.FillRectangle(StudioTheme.Brush(Parent == null ? BackColor : Parent.BackColor), ClientRectangle);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        PaintField(e.Graphics, ClientRectangle, Input.Focused);
        if (glyph != StudioGlyph.None) StudioIcons.Draw(e.Graphics, glyph, StudioTheme.S(11), (Height - StudioTheme.S(16)) / 2, StudioTheme.Muted);
    }
    internal static void PaintField(Graphics g, Rectangle area, bool focused)
    {
        if (focused) StudioTheme.Shape(g, area, 8, Color.Transparent, StudioTheme.FocusRing);
        StudioTheme.Shape(g, Rectangle.Inflate(area, -StudioTheme.S(1), -StudioTheme.S(1)), StudioTheme.ButtonRadius, StudioTheme.Surface, focused ? StudioTheme.Coral : StudioTheme.GhostBorder);
    }
}

internal class StudioFieldButton : Button
{
    internal StudioFieldButton(string name)
    {
        AccessibleName = name; Cursor = Cursors.Hand; Height = StudioTheme.S(StudioTheme.InputHeight); FlatStyle = FlatStyle.Flat; BackColor = StudioTheme.Card;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        GotFocus += (s, e) => Invalidate(); LostFocus += (s, e) => Invalidate();
    }
    protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Parent == null ? BackColor : Parent.BackColor); }
    protected void PaintField(Graphics graphics, bool focused)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.FillRectangle(StudioTheme.Brush(Parent == null ? BackColor : Parent.BackColor), ClientRectangle);
        StudioInput.PaintField(graphics, ClientRectangle, focused);
    }
    protected override void OnPaint(PaintEventArgs e) { PaintField(e.Graphics, Focused); }
}

internal sealed class StudioSelect : StudioFieldButton
{
    public string Placeholder = "暂无可选项";
    internal readonly List<object> Items = new List<object>();
    private ContextMenuStrip menu;
    private int selected = -1;
    internal event EventHandler SelectedIndexChanged;
    internal StudioSelect(string name) : base(name) { AccessibleRole = AccessibleRole.ComboBox; }
    internal object SelectedItem { get { return selected >= 0 && selected < Items.Count ? Items[selected] : null; } }
    internal int SelectedIndex
    {
        get { return selected; }
        set { if (selected == value) return; selected = value; AccessibleDescription = SelectedItem == null ? "" : SelectedItem.ToString(); Invalidate(); if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty); }
    }
    internal void ReplaceItems(IEnumerable<object> items, int index)
    {
        if (menu != null && menu.Visible) menu.Close();
        Items.Clear();
        Items.AddRange(items);
        selected = -2; // Notify and redraw even when the replacement keeps the same index.
        SelectedIndex = index;
    }
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (Items.Count == 0) return;
        if (menu != null) menu.Dispose();
        menu = new SelectPopup {
            BackColor = StudioTheme.Surface, ForeColor = StudioTheme.Text, Font = StudioTheme.Body,
            ShowImageMargin = false, ShowCheckMargin = true, Renderer = new StudioMenuRenderer(true),
            AutoSize = false, ShowItemToolTips = true, Padding = new Padding(0, 2, 0, 2)
        };
        DarkScrollPanel.TrackMenu(menu);
        int itemWidth = Math.Max(1, Width - 2);
        int largestRow = StudioTheme.S(34);
        int totalHeight = menu.Padding.Vertical;
        menu.SuspendLayout();
        try
        {
            for (int i = 0; i < Items.Count; i++)
            {
                int index = i;
                string text = Items[index].ToString();
                var item = new ToolStripMenuItem(text, null, (s, args) => SelectedIndex = index) {
                    ForeColor = StudioTheme.Text, Padding = StudioTheme.Insets(5, 6, 10, 6),
                    Margin = new Padding(1, 0, 1, 0), Checked = index == SelectedIndex, ToolTipText = text
                };
                menu.Items.Add(item);
                int rowHeight = Math.Max(StudioTheme.S(34), item.GetPreferredSize(Size.Empty).Height);
                item.AutoSize = false;
                item.Size = new Size(itemWidth, rowHeight);
                totalHeight += rowHeight;
                largestRow = Math.Max(largestRow, rowHeight);
            }
            int maxHeight = Math.Max(largestRow * 3, Screen.FromControl(this).WorkingArea.Height - StudioTheme.S(48));
            menu.Size = new Size(Width, Math.Min(totalHeight, maxHeight));
        }
        finally { menu.ResumeLayout(); }
        menu.Show(this, new Point(0, Height));
    }

    private sealed class SelectPopup : ContextMenuStrip
    {
        // WinForms reapplies DefaultPadding when it measures the rows and check column.
        protected override Padding DefaultPadding { get { return new Padding(0, 2, 0, 2); } }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && menu != null)
        {
            if (menu.Visible) menu.Close();
            menu.Dispose();
            menu = null;
        }
        base.Dispose(disposing);
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if ((key == Keys.Up || key == Keys.Down) && Items.Count != 0)
        { SelectedIndex = Math.Max(0, Math.Min(Items.Count - 1, selected + (key == Keys.Up ? -1 : 1))); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var text = SelectedItem == null ? Placeholder : SelectedItem.ToString();
        TextRenderer.DrawText(e.Graphics, text, StudioTheme.Body, new Rectangle(StudioTheme.S(12), 0, Math.Max(1, Width - StudioTheme.S(41)), Height), SelectedItem == null ? StudioTheme.Muted : StudioTheme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        StudioIcons.Draw(e.Graphics, StudioGlyph.Down, Width - StudioTheme.S(27), (Height - StudioTheme.S(16)) / 2, StudioTheme.Muted);
    }
}

internal sealed class StudioContextMenu : ContextMenuStrip
{
    internal StudioContextMenu(bool showCheckMargin)
    {
        BackColor = StudioTheme.Surface;
        ForeColor = StudioTheme.Text;
        Font = StudioTheme.Body;
        ShowImageMargin = false;
        ShowCheckMargin = showCheckMargin;
        Padding = DefaultPadding;
        Renderer = new StudioMenuRenderer(false);
    }

    // WinForms reapplies DefaultPadding when it measures the dropdown.
    protected override Padding DefaultPadding { get { return StudioTheme.Insets(0, 4, 0, 4); } }
}

internal sealed class StudioMenuRenderer : ToolStripProfessionalRenderer
{
    private readonly bool showSelection;
    internal StudioMenuRenderer(bool showSelection = false) : base(new StudioMenuColors()) { RoundedEdges = false; this.showSelection = showSelection; }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs args)
    {
        var item = args.Item as ToolStripMenuItem;
        if (!showSelection || item == null || !((item.Selected && item.Enabled) || item.Checked))
        {
            base.OnRenderMenuItemBackground(args);
            return;
        }
        args.Graphics.FillRectangle(StudioTheme.Brush(StudioTheme.Hover), new Rectangle(StudioTheme.S(2), StudioTheme.S(1), item.Width - StudioTheme.S(4), item.Height - StudioTheme.S(2)));
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs args)
    {
        var rect = args.TextRectangle;
        var flags = args.TextFormat;
        if (showSelection)
        {
            if (args.Item != null)
            {
                int right = Math.Min(rect.Right, args.Item.Width - args.Item.Padding.Right - StudioTheme.S(4));
                if (right <= rect.Left) return;
                rect = Rectangle.FromLTRB(rect.Left, rect.Top, right, rect.Bottom);
            }
            flags |= TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        }
        if (args.Item != null && !args.Item.Enabled)
        {
            TextRenderer.DrawText(args.Graphics, args.Text, args.TextFont, rect, StudioTheme.Muted, flags);
            return;
        }

        Color color = args.TextColor;
        int rgb = color.ToArgb();
        if (color.IsEmpty || rgb == Color.Black.ToArgb() || rgb == SystemColors.ControlText.ToArgb() || rgb == Control.DefaultForeColor.ToArgb())
            color = StudioTheme.Text;
        TextRenderer.DrawText(args.Graphics, args.Text, args.TextFont, rect, color, flags);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs args)
    {
        var bounds = args.ImageRectangle;
        var state = args.Graphics.Save();
        args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int x = bounds.Left + bounds.Width / 2;
        int y = bounds.Top + bounds.Height / 2;
        Pen pen = StudioTheme.Pen(StudioTheme.Green, StudioTheme.Sf(1.6f), true);
        args.Graphics.DrawLine(pen, x - StudioTheme.S(4), y, x - StudioTheme.S(1), y + StudioTheme.S(3));
        args.Graphics.DrawLine(pen, x - StudioTheme.S(1), y + StudioTheme.S(3), x + StudioTheme.S(5), y - StudioTheme.S(3));
        args.Graphics.Restore(state);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs args)
    {
        int width = args.Item.Width, height = args.Item.Height;
        args.Graphics.FillRectangle(StudioTheme.Brush(StudioTheme.Surface), 0, 0, width, height);
        int inset = StudioTheme.S(10);
        var pen = StudioTheme.Pen(StudioTheme.GhostBorder);
        if (args.Vertical)
        {
            int gap = Math.Min(inset, (height - 1) / 2);
            args.Graphics.DrawLine(pen, width / 2, gap, width / 2, height - 1 - gap);
        }
        else
        {
            int gap = Math.Min(inset, (width - 1) / 2);
            args.Graphics.DrawLine(pen, gap, height / 2, width - 1 - gap, height / 2);
        }
    }

    private sealed class StudioMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return StudioTheme.Surface; } }
        public override Color MenuBorder { get { return StudioTheme.GhostBorder; } }
        public override Color MenuItemBorder { get { return StudioTheme.Hover; } }
        public override Color MenuItemSelected { get { return StudioTheme.Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return StudioTheme.Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return StudioTheme.Hover; } }
        public override Color CheckBackground { get { return Color.Transparent; } }
        public override Color CheckSelectedBackground { get { return Color.Transparent; } }
        public override Color CheckPressedBackground { get { return Color.Transparent; } }
        public override Color ButtonSelectedBorder { get { return StudioTheme.Hover; } }
        public override Color SeparatorDark { get { return StudioTheme.GhostBorder; } }
        public override Color SeparatorLight { get { return StudioTheme.Surface; } }
        public override Color ImageMarginGradientBegin { get { return StudioTheme.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return StudioTheme.Surface; } }
        public override Color ImageMarginGradientEnd { get { return StudioTheme.Surface; } }
    }
}

