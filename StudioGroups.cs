using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal enum GroupFilterKind { All, Ungrouped, Custom }

internal sealed class GroupSidebar : Panel
{
    internal sealed class Entry
    {
        internal GroupFilterKind Kind;
        internal string Name;
        internal string DisplayName;
        internal int Count;
    }

    private sealed class GroupRow : Panel
    {
        internal readonly Entry Item;
        internal readonly ModernButton RenameButton;
        internal readonly ModernButton DeleteButton;
        private bool selected, hover, dropHighlight, dragging;

        internal GroupRow(Entry item, bool isSelected, bool isDropTarget)
        {
            Item = item;
            selected = isSelected;
            dropHighlight = isDropTarget;
            BackColor = StudioTheme.Card;
            Height = StudioTheme.S(34);
            Cursor = Cursors.Hand;
            AccessibleName = item.DisplayName + " (" + item.Count + ")";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            if (item.Kind == GroupFilterKind.Custom)
            {
                RenameButton = new ModernButton("", StudioGlyph.Edit, "重命名分组 " + item.DisplayName)
                {
                    Quiet = true,
                    Size = StudioTheme.SizeAt(24, 24),
                    Accent = StudioTheme.Muted,
                    HoverAccent = StudioTheme.Text,
                    Visible = false
                };
                DeleteButton = new ModernButton("", StudioGlyph.Delete, "删除分组 " + item.DisplayName)
                {
                    Quiet = true,
                    Size = StudioTheme.SizeAt(24, 24),
                    Accent = StudioTheme.Muted,
                    HoverAccent = StudioTheme.CoralHover,
                    Visible = false
                };
                Controls.Add(RenameButton);
                Controls.Add(DeleteButton);
                RenameButton.MouseEnter += (s, e) => SetHover(true);
                RenameButton.MouseLeave += (s, e) => SetHover(ClientRectangle.Contains(PointToClient(Cursor.Position)));
                DeleteButton.MouseEnter += (s, e) => SetHover(true);
                DeleteButton.MouseLeave += (s, e) => SetHover(ClientRectangle.Contains(PointToClient(Cursor.Position)));
            }

            MouseEnter += (s, e) => SetHover(true);
            MouseLeave += (s, e) => SetHover(ClientRectangle.Contains(PointToClient(Cursor.Position)));
            Arrange();
        }

        internal void SetDropHighlight(bool active)
        {
            if (dropHighlight == active) return;
            dropHighlight = active;
            Invalidate();
        }

        internal void SetDragging(bool active)
        {
            if (dragging == active) return;
            dragging = active;
            Invalidate();
        }

        private void SetHover(bool value)
        {
            if (hover == value) return;
            hover = value;
            UpdateActionVisibility();
            Invalidate();
        }

        private void UpdateActionVisibility()
        {
            if (RenameButton == null || DeleteButton == null) return;
            bool show = hover && !dragging;
            RenameButton.Visible = show;
            DeleteButton.Visible = show;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Arrange();
        }

        private void Arrange()
        {
            if (RenameButton == null || DeleteButton == null) return;
            int mid = (Height - DeleteButton.Height) / 2;
            DeleteButton.Location = new Point(Width - DeleteButton.Width - StudioTheme.S(6), mid);
            RenameButton.Location = new Point(DeleteButton.Left - RenameButton.Width - StudioTheme.S(2), mid);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(StudioTheme.Card);
            var area = new Rectangle(StudioTheme.S(4), StudioTheme.S(1), Math.Max(1, Width - StudioTheme.S(8)), Math.Max(1, Height - StudioTheme.S(2)));
            Color fill = dropHighlight ? StudioTheme.ConflictFill :
                selected ? StudioTheme.Hover :
                hover ? StudioTheme.Surface : StudioTheme.Card;
            Color border = dropHighlight ? StudioTheme.CoralHover :
                selected ? StudioTheme.GhostBorder : Color.Transparent;
            if (fill != StudioTheme.Card || border != Color.Transparent)
                StudioTheme.Shape(g, area, 7, fill, border);

            if (selected)
            {
                var state = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawLine(StudioTheme.Pen(StudioTheme.Coral, StudioTheme.Sf(3), true),
                    area.Left + StudioTheme.S(2), area.Top + StudioTheme.S(7),
                    area.Left + StudioTheme.S(2), area.Bottom - StudioTheme.S(7));
                g.Restore(state);
            }

            int iconSize = StudioTheme.S(16);
            int left = area.Left + StudioTheme.S(10);
            if (Item.Kind == GroupFilterKind.Custom)
            {
                Color iconColor = dropHighlight ? StudioTheme.CoralHover : (selected ? StudioTheme.Coral : StudioTheme.Muted);
                StudioIcons.Draw(g, StudioGlyph.Folder, left, area.Top + (area.Height - iconSize) / 2, iconColor);
                left += iconSize + StudioTheme.S(7);
            }
            else
            {
                left += StudioTheme.S(2);
            }

            bool showActions = RenameButton != null && RenameButton.Visible;
            int rightLimit = showActions ? RenameButton.Left - StudioTheme.S(4) : area.Right - StudioTheme.S(8);
            if (!showActions)
            {
                string countText = Item.Count.ToString();
                int countWidth = Math.Max(StudioTheme.S(22), TextRenderer.MeasureText(g, countText, StudioTheme.KeyFont, Size.Empty, TextFormatFlags.NoPadding).Width + StudioTheme.S(10));
                var badge = new Rectangle(rightLimit - countWidth, area.Top + (area.Height - StudioTheme.S(18)) / 2, countWidth, StudioTheme.S(18));
                StudioTheme.Shape(g, badge, 5, selected ? StudioTheme.Surface : StudioTheme.Canvas, StudioTheme.Border);
                TextRenderer.DrawText(g, countText, StudioTheme.KeyFont, badge, selected ? StudioTheme.Text : StudioTheme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                rightLimit = badge.Left - StudioTheme.S(6);
            }

            int textWidth = Math.Max(StudioTheme.S(20), rightLimit - left);
            Color textColor = dragging ? StudioTheme.Muted : (selected || dropHighlight ? StudioTheme.Text : StudioTheme.Secondary);
            TextRenderer.DrawText(g, Item.DisplayName, selected ? StudioTheme.Strong : StudioTheme.Body,
                new Rectangle(left, area.Top, textWidth, area.Height), textColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    private sealed class GroupListCanvas : Panel
    {
        internal Rectangle PlaceholderBounds = Rectangle.Empty;
        internal int DividerY = -1;

        internal GroupListCanvas()
        {
            BackColor = StudioTheme.Card;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (DividerY >= 0)
                e.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), StudioTheme.S(10), DividerY, Width - StudioTheme.S(10), DividerY);
            if (PlaceholderBounds.Width > 0 && PlaceholderBounds.Height > 0)
                StudioDropHint.DrawOutline(e.Graphics, PlaceholderBounds, StudioTheme.Surface, StudioTheme.GhostBorder);
        }
    }

    private readonly DarkScrollPanel scroll = new DarkScrollPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = StudioTheme.Card, AccessibleName = "音频分组列表" };
    private readonly GroupListCanvas content = new GroupListCanvas();
    private readonly ModernButton addButton;
    private readonly List<GroupRow> rows = new List<GroupRow>();
    private readonly Dictionary<GroupRow, float> groupAnimY = new Dictionary<GroupRow, float>();
    private readonly Timer groupAnimTimer = new Timer { Interval = 16 };
    private readonly ToolTip tips = new ToolTip { InitialDelay = 360 };
    private readonly ContextMenuStrip groupMenu;
    private string contextGroupName;
    private bool cueDropActive;
    private string cueDropTarget = "";
    private GroupRow draggingRow;
    private int dragSourceCustomIndex = -1;
    private int dragTargetCustomIndex = -1;
    private int dragPointerOffsetY;
    private int customStartY;
    private Point dragDownScreen;
    private bool groupDragging;
    private string settlingGroupName;
    private float settlingGroupStartY;
    private bool hasSettlingGroup;

    internal event Action<GroupFilterKind, string> GroupSelected;
    internal event Action CreateGroupRequested;
    internal event Action<string> RenameGroupRequested;
    internal event Action<string> DeleteGroupRequested;
    internal event Action<string, int> GroupReordered;
    internal event Func<bool> CanAcceptFileDrop;
    internal event Action<DragEventArgs, string> FilesDroppedOnGroup;

    internal GroupSidebar()
    {
        BackColor = StudioTheme.Canvas;
        Padding = StudioTheme.Insets(1, 1, 1, 1);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        groupMenu = new StudioContextMenu(false);
        DarkScrollPanel.TrackMenu(groupMenu);
        groupMenu.Items.Add("重命名分组", null, (s, e) => { if (!string.IsNullOrEmpty(contextGroupName) && RenameGroupRequested != null) RenameGroupRequested(contextGroupName); });
        groupMenu.Items.Add("删除分组", null, (s, e) => { if (!string.IsNullOrEmpty(contextGroupName) && DeleteGroupRequested != null) DeleteGroupRequested(contextGroupName); });
        foreach (var item in groupMenu.Items.OfType<ToolStripMenuItem>())
        {
            item.ForeColor = StudioTheme.Text;
            item.Padding = StudioTheme.Insets(10, 6, 14, 6);
        }

        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = StudioTheme.Card, Margin = Padding.Empty, Padding = StudioTheme.Insets(4, 4, 4, 6) };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(36)));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new Panel { Dock = DockStyle.Fill, BackColor = StudioTheme.Card, Margin = Padding.Empty };
        var title = Brand.Text("分组", StudioTheme.Strong, StudioTheme.Text);
        addButton = new ModernButton("", StudioGlyph.Add, "新建分组") { Quiet = true, Size = StudioTheme.SizeAt(26, 26), Accent = StudioTheme.Secondary, HoverAccent = StudioTheme.Text };
        addButton.Click += (s, e) => { if (CreateGroupRequested != null) CreateGroupRequested(); };
        tips.SetToolTip(addButton, "新建分组");
        header.Resize += (s, e) =>
        {
            addButton.Location = new Point(header.ClientSize.Width - addButton.Width - StudioTheme.S(4), (header.ClientSize.Height - addButton.Height) / 2);
            title.Location = new Point(StudioTheme.S(10), (header.ClientSize.Height - title.Height) / 2);
        };
        header.Paint += (s, e) => e.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), StudioTheme.S(6), header.Height - 1, header.Width - StudioTheme.S(6), header.Height - 1);
        header.Controls.AddRange(new Control[] { title, addButton });
        shell.Controls.Add(header, 0, 0);

        scroll.Mount(content, ArrangeRows);
        groupAnimTimer.Tick += (s, e) => TickGroupAnimation();
        shell.Controls.Add(scroll, 0, 1);
        Controls.Add(shell);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            groupAnimTimer.Dispose();
            tips.Dispose();
            groupMenu.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var area = new Rectangle(0, 0, Width - 1, Height - 1);
        StudioTheme.Shape(e.Graphics, area, 10, StudioTheme.Card, StudioTheme.Border);
    }

    internal void Bind(List<Entry> items, GroupFilterKind activeKind, string activeName)
    {
        CancelGroupDrag();
        int previousOffset = scroll.ContentOffset;
        content.SuspendLayout();
        try
        {
            foreach (var row in rows) row.Dispose();
            rows.Clear();
            content.Controls.Clear();

            foreach (var item in items)
            {
                bool isSelected = item.Kind == activeKind &&
                    (item.Kind != GroupFilterKind.Custom || AppPreferences.SameGroup(item.Name, activeName));
                bool isDropTarget = cueDropActive && IsCueDropMatch(item, cueDropTarget);
                var row = new GroupRow(item, isSelected, isDropTarget);
                AttachRowEvents(row);
                content.Controls.Add(row);
                rows.Add(row);
            }
            scroll.Reflow();
            scroll.ScrollTo(previousOffset);
            ApplyPostGroupSettleAnimation();
        }
        finally { content.ResumeLayout(); }
    }

    private static int GroupRowStride { get { return StudioTheme.S(34) + StudioTheme.S(2); } }

    private void AttachRowEvents(GroupRow row)
    {
        row.MouseDown += (s, e) =>
        {
            if (e.Button == MouseButtons.Right && row.Item.Kind == GroupFilterKind.Custom)
            {
                contextGroupName = row.Item.Name;
                groupMenu.Show(row, e.Location);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (row.GetChildAtPoint(e.Location) != null) return;
            if (row.Item.Kind == GroupFilterKind.Custom)
            {
                groupAnimTimer.Stop();
                groupAnimY.Clear();
                draggingRow = row;
                var customRows = rows.Where(r => r.Item.Kind == GroupFilterKind.Custom).ToList();
                dragSourceCustomIndex = customRows.IndexOf(row);
                dragTargetCustomIndex = dragSourceCustomIndex;
                dragPointerOffsetY = e.Location.Y;
                dragDownScreen = row.PointToScreen(e.Location);
                groupDragging = false;
            }
            else if (GroupSelected != null)
            {
                GroupSelected(row.Item.Kind, row.Item.Name);
            }
        };

        row.MouseMove += (s, e) =>
        {
            if (draggingRow != row || (Control.MouseButtons & MouseButtons.Left) == 0) return;
            Point screen = row.PointToScreen(e.Location);
            if (!groupDragging)
            {
                int threshold = StudioTheme.S(6);
                if (Math.Abs(screen.X - dragDownScreen.X) < threshold && Math.Abs(screen.Y - dragDownScreen.Y) < threshold)
                    return;
                groupDragging = true;
                row.SetDragging(true);
                row.BringToFront();
                row.Capture = true;
                groupAnimY.Clear();
                foreach (var r in rows.Where(item => item.Item.Kind == GroupFilterKind.Custom))
                    groupAnimY[r] = r.Top;
                Cursor = Cursors.SizeNS;
                groupAnimTimer.Start();
            }
            UpdateGroupDragFeedback(screen);
        };

        row.MouseUp += (s, e) =>
        {
            if (e.Button != MouseButtons.Left || draggingRow != row) return;
            bool wasDragging = groupDragging;
            int sourceIdx = dragSourceCustomIndex;
            int targetIdx = dragTargetCustomIndex;
            string draggedName = row.Item.Name;
            float releasedY = row.Top;
            CancelGroupDrag();
            if (!wasDragging)
            {
                if (GroupSelected != null) GroupSelected(row.Item.Kind, row.Item.Name);
                return;
            }
            if (targetIdx >= 0 && sourceIdx >= 0 && targetIdx != sourceIdx && GroupReordered != null)
            {
                settlingGroupName = draggedName;
                settlingGroupStartY = releasedY;
                hasSettlingGroup = true;
                int slot = targetIdx > sourceIdx ? targetIdx + 1 : targetIdx;
                GroupReordered(draggedName, slot);
                return;
            }
            StartGroupSettleInPlace(row, releasedY);
        };

        row.MouseCaptureChanged += (s, e) =>
        {
            if (draggingRow == row && groupDragging && !row.Capture)
            {
                float releasedY = row.Top;
                CancelGroupDrag();
                StartGroupSettleInPlace(row, releasedY);
            }
        };

        if (row.RenameButton != null)
        {
            tips.SetToolTip(row.RenameButton, "重命名分组");
            row.RenameButton.Click += (s, e) => { if (RenameGroupRequested != null) RenameGroupRequested(row.Item.Name); };
        }
        if (row.DeleteButton != null)
        {
            tips.SetToolTip(row.DeleteButton, "删除分组（保留音频）");
            row.DeleteButton.Click += (s, e) => { if (DeleteGroupRequested != null) DeleteGroupRequested(row.Item.Name); };
        }

        if (row.Item.Kind != GroupFilterKind.All)
        {
            AudioFileDrop.Enable(row,
                (s, e) =>
                {
                    bool allowed = CanAcceptFileDrop != null && CanAcceptFileDrop();
                    e.Effect = AudioFileDrop.CopyEffect(e, allowed);
                    row.SetDropHighlight(e.Effect == DragDropEffects.Copy);
                },
                (s, e) =>
                {
                    row.SetDropHighlight(false);
                    if (FilesDroppedOnGroup != null) FilesDroppedOnGroup(e, row.Item.Name);
                },
                (s, e) => row.SetDropHighlight(false));
        }
    }

    private void UpdateGroupDragFeedback(Point screen)
    {
        if (draggingRow == null) return;
        var customRows = rows.Where(r => r.Item.Kind == GroupFilterKind.Custom).ToList();
        if (customRows.Count == 0) { SetGroupPlaceholder(Rectangle.Empty); return; }
        int rowHeight = StudioTheme.S(34);
        int stride = GroupRowStride;
        int minTop = customStartY;
        int maxTop = customStartY + Math.Max(0, (customRows.Count - 1) * stride);
        Point local = content.PointToClient(screen);
        int desiredTop = Math.Max(minTop, Math.Min(maxTop, local.Y - dragPointerOffsetY));
        draggingRow.Top = desiredTop;
        groupAnimY[draggingRow] = desiredTop;

        int nextTarget = Math.Max(0, Math.Min(customRows.Count - 1, (int)Math.Round((desiredTop - customStartY) / (double)stride)));
        dragTargetCustomIndex = nextTarget;
        SetGroupPlaceholder(new Rectangle(StudioTheme.S(4), customStartY + nextTarget * stride + StudioTheme.S(1),
            Math.Max(1, draggingRow.Width - StudioTheme.S(8)), Math.Max(1, rowHeight - StudioTheme.S(2))));
        if (!groupAnimTimer.Enabled) groupAnimTimer.Start();
    }

    private void TickGroupAnimation()
    {
        var customRows = rows.Where(r => r.Item.Kind == GroupFilterKind.Custom).ToList();
        if (customRows.Count == 0) { groupAnimTimer.Stop(); return; }
        int stride = GroupRowStride;
        bool moving = false;
        const float alpha = 0.28f;
        for (int i = 0; i < customRows.Count; i++)
        {
            GroupRow row = customRows[i];
            if (groupDragging && row == draggingRow) continue;
            int visualIndex = i;
            if (groupDragging && dragSourceCustomIndex >= 0 && dragTargetCustomIndex >= 0)
            {
                if (i < dragSourceCustomIndex && i >= dragTargetCustomIndex) visualIndex = i + 1;
                else if (i > dragSourceCustomIndex && i <= dragTargetCustomIndex) visualIndex = i - 1;
            }
            float targetY = customStartY + visualIndex * stride;
            float currentY;
            if (!groupAnimY.TryGetValue(row, out currentY)) currentY = row.Top;
            float diff = targetY - currentY;
            if (Math.Abs(diff) < 0.75f) currentY = targetY;
            else { currentY += diff * alpha; moving = true; }
            groupAnimY[row] = currentY;
            int rounded = (int)Math.Round(currentY);
            if (row.Top != rounded) row.Top = rounded;
        }
        if (!groupDragging && !moving)
        {
            groupAnimTimer.Stop();
            groupAnimY.Clear();
        }
    }

    private void ApplyPostGroupSettleAnimation()
    {
        if (!hasSettlingGroup) return;
        hasSettlingGroup = false;
        var row = rows.FirstOrDefault(r => r.Item.Kind == GroupFilterKind.Custom && AppPreferences.SameGroup(r.Item.Name, settlingGroupName));
        if (row == null) return;
        int startTop = (int)Math.Round(settlingGroupStartY);
        if (Math.Abs(row.Top - startTop) < 2) return;
        groupAnimY.Clear();
        foreach (var item in rows.Where(r => r.Item.Kind == GroupFilterKind.Custom)) groupAnimY[item] = item.Top;
        groupAnimY[row] = settlingGroupStartY;
        row.Top = startTop;
        row.BringToFront();
        groupAnimTimer.Start();
    }

    private void StartGroupSettleInPlace(GroupRow row, float releasedY)
    {
        if (row == null || !rows.Contains(row)) return;
        groupAnimY.Clear();
        foreach (var item in rows.Where(r => r.Item.Kind == GroupFilterKind.Custom)) groupAnimY[item] = item.Top;
        groupAnimY[row] = releasedY;
        row.Top = (int)Math.Round(releasedY);
        row.BringToFront();
        groupAnimTimer.Start();
    }

    private void SetGroupPlaceholder(Rectangle bounds)
    {
        if (content.PlaceholderBounds == bounds) return;
        content.PlaceholderBounds = bounds;
        content.Invalidate();
    }

    internal void CancelGroupDrag()
    {
        groupAnimTimer.Stop();
        if (draggingRow != null)
        {
            draggingRow.SetDragging(false);
            if (draggingRow.Capture) draggingRow.Capture = false;
            draggingRow = null;
        }
        dragSourceCustomIndex = -1;
        dragTargetCustomIndex = -1;
        groupDragging = false;
        Cursor = Cursors.Default;
        SetGroupPlaceholder(Rectangle.Empty);
    }

    internal bool HitTestCueDropTarget(Point screenPoint, out string targetGroup)
    {
        targetGroup = "";
        if (!Visible) return false;
        Point scrollPoint = scroll.PointToClient(screenPoint);
        if (!scroll.ClientRectangle.Contains(scrollPoint)) return false;
        Point contentPoint = content.PointToClient(screenPoint);
        foreach (var row in rows)
        {
            if (row.Item.Kind == GroupFilterKind.All) continue;
            if (row.Bounds.Contains(contentPoint))
            {
                targetGroup = row.Item.Kind == GroupFilterKind.Ungrouped ? "" : row.Item.Name;
                return true;
            }
        }
        return false;
    }

    internal void SetCueDropHighlight(bool active, string targetGroup)
    {
        string normalized = AppPreferences.NormalizeGroupName(targetGroup);
        if (cueDropActive == active && AppPreferences.SameGroup(cueDropTarget, normalized)) return;
        cueDropActive = active;
        cueDropTarget = normalized;
        foreach (var row in rows)
            row.SetDropHighlight(active && IsCueDropMatch(row.Item, normalized));
    }

    private static bool IsCueDropMatch(Entry item, string targetGroup)
    {
        if (item.Kind == GroupFilterKind.Ungrouped) return targetGroup.Length == 0;
        if (item.Kind == GroupFilterKind.Custom) return targetGroup.Length > 0 && AppPreferences.SameGroup(item.Name, targetGroup);
        return false;
    }

    private int ArrangeRows(int width)
    {
        int y = StudioTheme.S(4);
        int rowHeight = StudioTheme.S(34);
        int gap = StudioTheme.S(2);
        content.DividerY = -1;
        bool dividerDrawn = false;
        foreach (var row in rows)
        {
            if (row.Item.Kind == GroupFilterKind.Custom && !dividerDrawn)
            {
                y += StudioTheme.S(4);
                content.DividerY = y;
                y += StudioTheme.S(7);
                customStartY = y;
                dividerDrawn = true;
            }
            if (row.Item.Kind == GroupFilterKind.Custom && (groupDragging || groupAnimTimer.Enabled))
                row.Width = width;
            else
                row.SetBounds(0, y, width, rowHeight);
            y += rowHeight + gap;
        }
        return Math.Max(scroll.Height, y + StudioTheme.S(4));
    }
}

internal sealed class GroupNameDialog : Form
{
    private readonly StudioInput nameInput = new StudioInput("分组名称", "例如：开场BGM、整活音效、三角洲");
    private readonly Label feedback = Brand.Text("", StudioTheme.Small, StudioTheme.CoralHover);
    private bool saving;
    internal Func<string, Task> Submit { get; set; }

    internal GroupNameDialog(string title, string subtitle, string initialName, string confirmText)
    {
        Text = title + " · MusicCue";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        ForeColor = StudioTheme.Text;
        BackColor = StudioTheme.Card;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = StudioTheme.SizeAt(436, 224);
        MinimumSize = Size;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        StudioTheme.AttachDarkFrame(this);

        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = StudioTheme.Insets(22, 14, 22, 12) };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(58)));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(CueEditor.FooterHeight)));
        frame.Controls.Add(CueEditor.CreateHeader(title, subtitle), 0, 0);

        var body = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = StudioTheme.Insets(0, 12, 0, 0) };
        nameInput.Input.MaxLength = AppPreferences.MaxGroupNameLength;
        nameInput.Input.Text = initialName ?? "";
        var field = CueEditor.Group("分组名称", nameInput, Padding.Empty);
        body.Controls.Add(field);
        frame.Controls.Add(body, 0, 1);

        feedback.AutoSize = false;
        feedback.Dock = DockStyle.Fill;
        feedback.TextAlign = ContentAlignment.MiddleLeft;
        feedback.AutoEllipsis = true;
        feedback.Margin = StudioTheme.Insets(2, 0, 10, 0);

        var confirm = new ModernButton(confirmText, StudioGlyph.None) { Width = StudioTheme.S(96), Primary = true };
        var cancel = new ModernButton("取消", StudioGlyph.None) { Width = StudioTheme.S(80), Ghost = true, DialogResult = DialogResult.Cancel };
        confirm.Click += async (s, e) => await Confirm();
        frame.Controls.Add(CueEditor.CreateFooter(cancel, confirm, feedback), 0, 2);
        Controls.Add(frame);
        AcceptButton = confirm;
        CancelButton = cancel;
        Shown += (s, e) => { nameInput.Input.Focus(); nameInput.Input.SelectAll(); };
    }

    private async Task Confirm()
    {
        if (saving) return;
        saving = true;
        try
        {
            feedback.Text = "";
            if (Submit != null) await Submit(nameInput.Input.Text);
            saving = false;
            if (IsDisposed) return;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (CueException error) { feedback.Text = error.Message; }
        catch (Exception) { feedback.Text = "无法保存分组，请检查设置后重试。"; }
        finally { saving = false; }
    }
}
