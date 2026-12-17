using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class CueWindow
{
    private sealed class CueListCanvas : Panel
    {
        internal Rectangle PlaceholderBounds = Rectangle.Empty;

        internal CueListCanvas()
        {
            BackColor = StudioTheme.Canvas;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (PlaceholderBounds.Width <= 0 || PlaceholderBounds.Height <= 0) return;
            StudioDropHint.DrawOutline(e.Graphics, PlaceholderBounds, StudioTheme.Surface, StudioTheme.GhostBorder);
        }
    }

    private readonly Label status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = Padding.Empty, Font = StudioTheme.Small };
    private readonly Label engine = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true, ForeColor = StudioTheme.Muted, Font = StudioTheme.Small, Margin = Padding.Empty };
    private readonly GroupSidebar groupSidebar = new GroupSidebar { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Control listHeading = new Control { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "声音列表" };
    private string visibleCueCount = "0";
    private readonly DarkScrollPanel scrollRows = new DarkScrollPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly CueListCanvas rowContent = new CueListCanvas { Margin = Padding.Empty };
    private readonly Dictionary<int, StudioRow> rows = new Dictionary<int, StudioRow>();
    private readonly List<int> visibleRowOrder = new List<int>();
    private readonly Dictionary<int, float> rowAnimY = new Dictionary<int, float>();
    private readonly StudioEmptyState emptyState = new StudioEmptyState();
    private readonly StudioDropHint dropHint = new StudioDropHint();
    private readonly Timer dropLeaveTimer = new Timer { Interval = 40 };
    private readonly Timer dragScrollTimer = new Timer { Interval = 32 };
    private readonly Timer dragAnimTimer = new Timer { Interval = 16 };
    private readonly StudioInput search = new StudioInput("搜索声音", "搜索音频或快捷键", StudioGlyph.Search);
    private ModernButton addLocal;
    private GroupFilterKind activeGroupKind = GroupFilterKind.All;
    private string activeGroupName = "";
    private bool importingUrl;
    private bool openingSettings;
    private bool managingGroup;
    private int dragCueId;
    private int dragSourceIndex = -1;
    private int dragTargetIndex = -1;
    private int dragPointerOffsetY;
    private StudioRow dragSourceRow;
    private Point dragCueDownScreen;
    private bool draggingCue;
    private bool cueDropToGroup;
    private string cueDropTargetGroup = "";
    private int dragScrollDelta;
    private int settlingCueId;
    private float settlingStartY;
    private bool hasSettlingStart;
    private readonly ToolTip tips = new ToolTip { InitialDelay = 360 };
    private readonly Timer studioTimer = new Timer { Interval = StudioTheme.AnimationTick };
    private readonly HashSet<string> disabledShortcuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly string disabledSettings;
    private bool recording;
    private bool lastPlaying, lastRecording;
    private SpeechMixMode lastSpeechMode = SpeechMixMode.Normal;
    private int lastBindingCount = -1, lastEnabledCount = -1;
    private Color statusColor;
    private long lastFeedback;

    private void BuildStudioUi()
    {
        SuspendLayout();
        Text = "MusicCue · 直播音频快捷键";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        ForeColor = StudioTheme.Text;
        BackColor = StudioTheme.Canvas;
        AutoScaleMode = AutoScaleMode.None;
        var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(StudioTheme.S(1080), Math.Max(1, workArea.Width - StudioTheme.S(32))),
            Math.Min(StudioTheme.S(560), Math.Max(1, workArea.Height - StudioTheme.S(64))));
        MinimumSize = new Size(Math.Min(Width, StudioTheme.S(815)), Math.Min(Height, StudioTheme.S(380)));
        StartPosition = FormStartPosition.CenterScreen;
        StudioTheme.AttachDarkFrame(this);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = StudioTheme.Insets(24, 13, 24, 0), Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(79)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(StudioTheme.FooterHeight)));
        layout.Controls.Add(StudioHeader(), 0, 0);

        var toolbar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        addLocal = ActionButton("添加本地音频", StudioGlyph.Add, () => Edit(0), 154);
        addLocal.Primary = true;
        addLocal.Location = StudioTheme.PointAt(0, 11);
        var addUrl = ActionButton("从链接导入", StudioGlyph.Link, ImportAudioUrl, 128);
        addUrl.Location = StudioTheme.PointAt(164, 11);
        search.Width = StudioTheme.S(224);
        toolbar.Resize += (s, e) => search.Location = new Point(toolbar.ClientSize.Width - search.Width, StudioTheme.S(11));
        search.Input.TextChanged += (s, e) => RefreshList(0);
        toolbar.Controls.AddRange(new Control[] { addLocal, addUrl, search });
        layout.Controls.Add(toolbar, 0, 1);

        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = StudioTheme.Insets(0, 0, 0, 8), Padding = Padding.Empty };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, StudioTheme.S(188)));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        groupSidebar.Margin = StudioTheme.Insets(0, 2, 12, 0);
        groupSidebar.GroupSelected += SelectGroup;
        groupSidebar.CreateGroupRequested += () => PromptCreateGroup();
        groupSidebar.RenameGroupRequested += name => PromptRenameGroup(name);
        groupSidebar.DeleteGroupRequested += async name => await HandleTrayAction(() => DeleteGroup(name));
        groupSidebar.GroupReordered += async (name, slot) => await HandleTrayAction(() => ReorderGroup(name, slot));
        groupSidebar.CanAcceptFileDrop += () => CanDropAudio;
        groupSidebar.FilesDroppedOnGroup += (args, group) => DropAudioFiles(args, group);
        workspace.Controls.Add(groupSidebar, 0, 0);

        var rightPane = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, Padding = Padding.Empty };
        rightPane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rightPane.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(32)));
        rightPane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        listHeading.Paint += PaintListHeading;
        rightPane.Controls.Add(listHeading, 0, 0);
        scrollRows.AccessibleName = "声音列表";
        scrollRows.Mount(rowContent, ArrangeRows);
        var list = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        dropHint.Dock = DockStyle.Fill;
        list.Controls.Add(scrollRows);
        list.Controls.Add(dropHint);
        dropHint.BringToFront();
        rightPane.Controls.Add(list, 0, 1);
        workspace.Controls.Add(rightPane, 1, 0);
        layout.Controls.Add(workspace, 0, 2);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        footer.Controls.Add(status, 0, 0);
        footer.Controls.Add(engine, 1, 0);
        footer.Paint += (s, e) => { e.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), 0, 0, footer.Width, 0); };
        layout.Controls.Add(footer, 0, 3);
        Controls.Add(layout);
        AudioFileDrop.Enable(this, OnAudioDragEnter, OnAudioDragDrop, OnAudioDragLeave);
        AudioFileDrop.Enable(emptyState, OnAudioDragEnter, OnAudioDragDrop, OnAudioDragLeave);
        dropLeaveTimer.Tick += (s, e) => SetDropHint(false);
        dragScrollTimer.Tick += (s, e) => TickCueDragAutoScroll();
        dragAnimTimer.Tick += (s, e) => TickCueDragAnimation();
        studioTimer.Tick += (s, e) => PollStudioUi();
        VisibleChanged += (s, e) => { if (!Visible) { SetDropHint(false); CancelCueDrag(); } UpdateUiRefresh(); };
        Resize += (s, e) => UpdateUiRefresh();
        Disposed += (s, e) => { dragScrollTimer.Dispose(); dragAnimTimer.Dispose(); };
        ResumeLayout();
    }

    private Control StudioHeader()
    {
        var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var mark = new BrandMark { Location = StudioTheme.PointAt(0, 10), Size = StudioTheme.SizeAt(49, 49), BackColor = StudioTheme.Canvas };
        var name = Brand.Text("MusicCue", StudioTheme.Display, StudioTheme.Text);
        name.Location = StudioTheme.PointAt(60, 4);
        var caption = Brand.Text("直播音频快捷键", StudioTheme.Small, StudioTheme.Muted);
        caption.Location = StudioTheme.PointAt(64, 43);
        var panic = ActionButton("全部停止", StudioGlyph.Stop, StopRequested, 157);
        panic.Danger = true;
        panicButton = panic;
        UpdatePanicButton();
        var settings = new ModernButton("设置", StudioGlyph.Settings) { Width = StudioTheme.S(86) };
        tips.SetToolTip(settings, "窗口设置");
        settings.Click += (s, e) => OpenSettingsDialog();
        int badgeX = 0;
        header.Resize += (s, e) => {
            settings.Location = new Point(header.ClientSize.Width - settings.Width, StudioTheme.S(17));
            panic.Location = new Point(settings.Left - panic.Width - StudioTheme.S(9), StudioTheme.S(17));
            badgeX = panic.Left - StudioTheme.S(130);
            header.Invalidate();
        };
        header.Controls.AddRange(new Control[] { mark, name, caption, panic, settings });
        header.Paint += (s, e) => {
            var badge = new Rectangle(badgeX, StudioTheme.S(22), StudioTheme.S(114), StudioTheme.S(28));
            StudioTheme.Shape(e.Graphics, badge, 8, StudioTheme.Playing, StudioTheme.Border);
            var state = e.Graphics.Save();
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.FillEllipse(StudioTheme.Brush(StudioTheme.Green), badge.X + StudioTheme.S(10), badge.Y + (badge.Height - StudioTheme.S(6)) / 2, StudioTheme.S(6), StudioTheme.S(6));
            e.Graphics.Restore(state);
            TextRenderer.DrawText(e.Graphics, "托盘运行中", StudioTheme.Small, new Rectangle(badge.X + StudioTheme.S(22), badge.Y, badge.Width - StudioTheme.S(23), badge.Height), StudioTheme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            e.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), 0, header.Height - 1, header.Width, header.Height - 1);
        };
        return header;
    }

    private void OpenSettingsDialog()
    {
        if (openingSettings || editing || confirmingRemoval || importingUrl || exiting || shutdownPending) return;
        openingSettings = true;
        SetDropHint(false);
        try
        {
            bool? startup = null;
            try { startup = StartupRegistration.Targets(StartupRegistration.Current(), Application.ExecutablePath); }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (IOException) { }
            List<AudioDeviceChoice> devices;
            try { devices = LocalPlayer.Devices(); }
            catch (System.Runtime.InteropServices.COMException)
            {
                devices = new List<AudioDeviceChoice> { new AudioDeviceChoice("", "不使用此路"), new AudioDeviceChoice(AudioRouting.Default, "Windows 默认输出") };
            }
            List<AudioDeviceChoice> micDevices;
            try { micDevices = WasapiMicrophoneMonitor.Devices(); }
            catch (System.Runtime.InteropServices.COMException)
            {
                micDevices = new List<AudioDeviceChoice> { new AudioDeviceChoice("", "Windows 默认麦克风") };
            }
            using (var dialog = new SettingsDialog(routing, preferences, devices, startup,
                SuspendHotkeysForRecording, PanicConflict, SaveSettings, null, micDevices, createSpeechMonitor)) dialog.ShowDialog(this);
        }
        finally
        {
            openingSettings = false;
            if (!IsDisposed && !exiting && !shutdownPending) SuspendHotkeysForRecording(false);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && Visible && ContainsFocus)
        {
            if (draggingCue)
            {
                CancelCueDrag();
                return true;
            }
            if (search.ContainsFocus)
            {
                search.Input.Clear();
                if (!addLocal.Focus()) ActiveControl = null;
            }
            else StopFromAction();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private async void StopFromAction() { await HandleTrayAction(StopRequested); }
    private ModernButton ActionButton(string title, StudioGlyph icon, Func<Task> action, int width)
    {
        var button = new ModernButton(title, icon) { Width = StudioTheme.S(width) };
        button.Click += async (s, e) => await HandleTrayAction(action);
        return button;
    }

    internal bool UiRefreshRunning { get { return studioTimer.Enabled; } }
    private void UpdateUiRefresh()
    {
        if (IsDisposed || Disposing || !Visible || WindowState == FormWindowState.Minimized)
        {
            studioTimer.Stop();
            return;
        }
        PollStudioUi();
        studioTimer.Start();
    }

    internal GroupFilterKind ActiveGroupKind { get { return activeGroupKind; } }
    internal string ActiveGroupName { get { return activeGroupName; } }

    internal string ActiveGroupForNewCue()
    {
        return activeGroupKind == GroupFilterKind.Custom ? CanonicalGroupName(activeGroupName) : "";
    }

    internal void SelectGroup(GroupFilterKind kind, string name = "")
    {
        string normalized = kind == GroupFilterKind.Custom ? CanonicalGroupName(name) : "";
        if (kind == GroupFilterKind.Custom && normalized.Length == 0) kind = GroupFilterKind.All;
        if (activeGroupKind == kind && AppPreferences.SameGroup(activeGroupName, normalized)) return;
        activeGroupKind = kind;
        activeGroupName = normalized;
        RefreshList(0);
    }

    private void PromptCreateGroup()
    {
        if (managingGroup || editing || openingSettings || confirmingRemoval || importingUrl || exiting || shutdownPending) return;
        managingGroup = true;
        try
        {
            using (var dialog = new GroupNameDialog("新建分组", "像文件夹一样整理直播音效，所有热键全局生效", "", "创建分组"))
            {
                dialog.Submit = CreateGroup;
                dialog.ShowDialog(this);
            }
        }
        finally { managingGroup = false; }
    }

    private void PromptRenameGroup(string oldName)
    {
        if (managingGroup || editing || openingSettings || confirmingRemoval || importingUrl || exiting || shutdownPending) return;
        managingGroup = true;
        try
        {
            using (var dialog = new GroupNameDialog("重命名分组", "分组内的所有声音会自动跟随改名", oldName, "保存名称"))
            {
                dialog.Submit = next => RenameGroup(oldName, next);
                dialog.ShowDialog(this);
            }
        }
        finally { managingGroup = false; }
    }

    private bool MatchesActiveGroup(Cue cue)
    {
        string group = CanonicalGroupName(cue.Group);
        if (activeGroupKind == GroupFilterKind.All) return true;
        if (activeGroupKind == GroupFilterKind.Ungrouped) return group.Length == 0;
        return AppPreferences.SameGroup(group, activeGroupName);
    }

    private List<int> VisibleCueIds()
    {
        string filter = search.Input.Text.Trim();
        var list = new List<int>(cueOrder.Count);
        foreach (int id in cueOrder)
        {
            Cue cue;
            if (!bindings.TryGetValue(id, out cue)) continue;
            if (!MatchesActiveGroup(cue)) continue;
            if (filter.Length > 0 && !MatchesCueSearch(cue, filter)) continue;
            list.Add(id);
        }
        return list;
    }

    private void RefreshGroupSidebar()
    {
        int total = bindings.Count;
        int ungrouped = bindings.Values.Count(cue => CanonicalGroupName(cue.Group).Length == 0);
        var entries = new List<GroupSidebar.Entry>(preferences.Groups.Count + 2)
        {
            new GroupSidebar.Entry { Kind = GroupFilterKind.All, Name = "", DisplayName = AppPreferences.AllGroupLabel, Count = total },
            new GroupSidebar.Entry { Kind = GroupFilterKind.Ungrouped, Name = "", DisplayName = AppPreferences.UngroupedLabel, Count = ungrouped }
        };
        foreach (string group in preferences.Groups)
        {
            int count = bindings.Values.Count(cue => AppPreferences.SameGroup(cue.Group, group));
            entries.Add(new GroupSidebar.Entry { Kind = GroupFilterKind.Custom, Name = group, DisplayName = group, Count = count });
        }
        groupSidebar.Bind(entries, activeGroupKind, activeGroupName);
    }

    private string CurrentHeadingTitle()
    {
        if (activeGroupKind == GroupFilterKind.Ungrouped) return AppPreferences.UngroupedLabel;
        if (activeGroupKind == GroupFilterKind.Custom && activeGroupName.Length > 0) return activeGroupName;
        return AppPreferences.AllGroupLabel;
    }

    private void RefreshList(int selected)
    {
        CancelCueDrag();
        RefreshGroupSidebar();
        int previousOffset = scrollRows.ContentOffset;
        string filter = search.Input.Text.Trim();
        var groupPoolCount = bindings.Values.Count(MatchesActiveGroup);
        var visibleIds = VisibleCueIds();
        rowContent.SuspendLayout();
        try
        {
            foreach (var row in rows.Values) row.Dispose();
            rows.Clear();
            visibleRowOrder.Clear();
            rowContent.Controls.Clear();
            foreach (int id in visibleIds)
            {
                var cue = bindings[id];
                bool missing = !File.Exists(cue.LocalFile);
                string groupBadge = activeGroupKind == GroupFilterKind.All ? CanonicalGroupName(cue.Group) : null;
                var row = new StudioRow(cue, !missing && cue.Key != 0 && !IsUserDisabled(cue), enabled.Contains(id), missing, groupBadge);
                row.Play.Click += (s, e) => { if (local.IsPlayingCue(cue)) StopCue(cue); else QueuePlayback(cue); };
                row.Edit.Click += async (s, e) => await HandleTrayAction(() => Edit(id));
                row.MouseDoubleClick += async (s, e) => {
                    if (e.Button == MouseButtons.Left && row.GetChildAtPoint(e.Location) == null)
                        await HandleTrayAction(() => Edit(id));
                };
                row.Delete.Click += async (s, e) => await HandleTrayAction(() => ConfirmRemoveBinding(id));
                row.Switch.Click += async (s, e) => await HandleTrayAction(() => ToggleBinding(id));
                AttachCueDrag(id, row);
                tips.SetToolTip(row.Play, "试播 / 停止");
                tips.SetToolTip(row.Edit, "编辑绑定");
                tips.SetToolTip(row.Delete, "移除绑定（不删除音频）");
                tips.SetToolTip(row.Switch, missing ? "找不到本地音频，请重新选择文件。" : row.Switch.AccessibleDescription);
                AudioFileDrop.Enable(row, OnAudioDragEnter, OnAudioDragDrop, OnAudioDragLeave);
                rowContent.Controls.Add(row);
                rows.Add(id, row);
                visibleRowOrder.Add(id);
            }
            if (rows.Count == 0)
            {
                if (bindings.Count == 0 && filter.Length == 0)
                    emptyState.SetMode(true);
                else if (filter.Length > 0)
                    emptyState.SetMode(false);
                else if (activeGroupKind == GroupFilterKind.Custom)
                    emptyState.SetMode(true, "分组「" + activeGroupName + "」还没有声音", "可直接拖动音频到左侧分组，或点击「添加本地音频」添加到此分组");
                else
                    emptyState.SetMode(true, "「" + AppPreferences.UngroupedLabel + "」为空", "所有音频都已归类到分组中；拖入此项可取消分组");
                rowContent.Controls.Add(emptyState);
            }
            scrollRows.Reflow();
            scrollRows.ScrollTo(previousOffset);
            ApplyPostDropSettleAnimation();
            visibleCueCount = (filter.Length > 0 ? rows.Count + " / " : "") + groupPoolCount;
            listHeading.AccessibleName = CurrentHeadingTitle() + " " + visibleCueCount;
            listHeading.Invalidate();
            PollStudioUi();
        }
        finally { rowContent.ResumeLayout(); }
    }

    private static int CueRowStride { get { return StudioTheme.S(StudioTheme.RowHeight) + StudioTheme.S(StudioTheme.RowGap); } }

    private void AttachCueDrag(int id, StudioRow row)
    {
        row.MouseDown += (s, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (row.GetChildAtPoint(e.Location) != null) return;
            dragAnimTimer.Stop();
            rowAnimY.Clear();
            dragCueId = id;
            dragSourceRow = row;
            dragSourceIndex = visibleRowOrder.IndexOf(id);
            dragTargetIndex = dragSourceIndex;
            dragPointerOffsetY = e.Location.Y;
            dragCueDownScreen = row.PointToScreen(e.Location);
            draggingCue = false;
            cueDropToGroup = false;
            cueDropTargetGroup = "";
        };
        row.MouseMove += (s, e) =>
        {
            if (dragSourceRow != row || (Control.MouseButtons & MouseButtons.Left) == 0) return;
            Point screen = row.PointToScreen(e.Location);
            if (!draggingCue)
            {
                int threshold = StudioTheme.S(6);
                if (Math.Abs(screen.X - dragCueDownScreen.X) < threshold && Math.Abs(screen.Y - dragCueDownScreen.Y) < threshold)
                    return;
                draggingCue = true;
                row.SetDragging(true);
                row.BringToFront();
                row.Capture = true;
                rowAnimY.Clear();
                foreach (int visibleId in visibleRowOrder)
                    rowAnimY[visibleId] = rows[visibleId].Top;
                Cursor = Cursors.SizeAll;
                dragAnimTimer.Start();
            }
            UpdateCueDragFeedback(screen);
        };
        row.MouseUp += async (s, e) =>
        {
            if (e.Button != MouseButtons.Left || dragSourceRow != row) return;
            bool wasDragging = draggingCue;
            int movedId = dragCueId;
            int sourceIdx = dragSourceIndex;
            int targetIdx = dragTargetIndex;
            bool toGroup = cueDropToGroup;
            string targetGroup = cueDropTargetGroup;
            float releasedY = row.Top;
            CancelCueDrag();
            if (!wasDragging) return;
            if (toGroup)
            {
                await HandleTrayAction(() => MoveCueToGroup(movedId, targetGroup));
                return;
            }
            if (targetIdx >= 0 && sourceIdx >= 0 && targetIdx != sourceIdx)
            {
                settlingCueId = movedId;
                settlingStartY = releasedY;
                hasSettlingStart = true;
                int targetSlot = targetIdx > sourceIdx ? targetIdx + 1 : targetIdx;
                await HandleTrayAction(() => ReorderCue(movedId, targetSlot));
                return;
            }
            StartCueSettleInPlace(movedId, releasedY);
        };
        row.MouseCaptureChanged += (s, e) =>
        {
            if (dragSourceRow == row && draggingCue && !row.Capture)
            {
                int movedId = dragCueId;
                float releasedY = row.Top;
                CancelCueDrag();
                StartCueSettleInPlace(movedId, releasedY);
            }
        };
    }

    private void UpdateCueDragFeedback(Point screen)
    {
        if (dragSourceRow == null || visibleRowOrder.Count == 0) return;
        string targetGroup;
        if (groupSidebar.HitTestCueDropTarget(screen, out targetGroup))
        {
            cueDropToGroup = true;
            cueDropTargetGroup = targetGroup;
            dragTargetIndex = dragSourceIndex;
            SetCuePlaceholder(Rectangle.Empty);
            groupSidebar.SetCueDropHighlight(true, targetGroup);
            dragScrollDelta = 0;
            dragScrollTimer.Stop();
            return;
        }

        cueDropToGroup = false;
        cueDropTargetGroup = "";
        groupSidebar.SetCueDropHighlight(false, "");

        Point scrollPt = scrollRows.PointToClient(screen);
        int edge = StudioTheme.S(28);
        if (scrollRows.ClientRectangle.Contains(scrollPt))
        {
            if (scrollPt.Y < edge) dragScrollDelta = -StudioTheme.S(14);
            else if (scrollPt.Y > scrollRows.Height - edge) dragScrollDelta = StudioTheme.S(14);
            else dragScrollDelta = 0;
        }
        else dragScrollDelta = 0;
        if (dragScrollDelta != 0) dragScrollTimer.Start();
        else dragScrollTimer.Stop();

        int rowHeight = StudioTheme.S(StudioTheme.RowHeight);
        int stride = CueRowStride;
        int maxTop = Math.Max(0, (visibleRowOrder.Count - 1) * stride);
        Point local = rowContent.PointToClient(screen);
        int desiredTop = Math.Max(0, Math.Min(maxTop, local.Y - dragPointerOffsetY));
        dragSourceRow.Top = desiredTop;
        rowAnimY[dragCueId] = desiredTop;

        int nextTarget = Math.Max(0, Math.Min(visibleRowOrder.Count - 1, (int)Math.Round(desiredTop / (double)stride)));
        dragTargetIndex = nextTarget;
        SetCuePlaceholder(new Rectangle(0, nextTarget * stride, dragSourceRow.Width, rowHeight));
        if (!dragAnimTimer.Enabled) dragAnimTimer.Start();
    }

    private void TickCueDragAutoScroll()
    {
        if (!draggingCue || dragScrollDelta == 0) { dragScrollTimer.Stop(); return; }
        scrollRows.ScrollTo(scrollRows.ContentOffset + dragScrollDelta);
        UpdateCueDragFeedback(Cursor.Position);
    }

    private void TickCueDragAnimation()
    {
        if (rows.Count == 0) { dragAnimTimer.Stop(); return; }
        int stride = CueRowStride;
        bool moving = false;
        const float alpha = 0.28f;
        for (int i = 0; i < visibleRowOrder.Count; i++)
        {
            int id = visibleRowOrder[i];
            if (draggingCue && id == dragCueId) continue;
            StudioRow row;
            if (!rows.TryGetValue(id, out row)) continue;
            int visualIndex = i;
            if (draggingCue && dragSourceIndex >= 0 && dragTargetIndex >= 0)
            {
                if (i < dragSourceIndex && i >= dragTargetIndex) visualIndex = i + 1;
                else if (i > dragSourceIndex && i <= dragTargetIndex) visualIndex = i - 1;
            }
            float targetY = visualIndex * stride;
            float currentY;
            if (!rowAnimY.TryGetValue(id, out currentY)) currentY = row.Top;
            float diff = targetY - currentY;
            if (Math.Abs(diff) < 0.75f)
            {
                currentY = targetY;
            }
            else
            {
                currentY += diff * alpha;
                moving = true;
            }
            rowAnimY[id] = currentY;
            int rounded = (int)Math.Round(currentY);
            if (row.Top != rounded) row.Top = rounded;
        }
        if (!draggingCue && !moving)
        {
            dragAnimTimer.Stop();
            rowAnimY.Clear();
        }
    }

    private void ApplyPostDropSettleAnimation()
    {
        if (!hasSettlingStart) return;
        hasSettlingStart = false;
        StudioRow row;
        if (!rows.TryGetValue(settlingCueId, out row)) return;
        int finalTop = row.Top;
        int startTop = (int)Math.Round(settlingStartY);
        if (Math.Abs(finalTop - startTop) < 2) return;
        rowAnimY.Clear();
        foreach (int id in visibleRowOrder) rowAnimY[id] = rows[id].Top;
        rowAnimY[settlingCueId] = settlingStartY;
        row.Top = startTop;
        row.BringToFront();
        dragAnimTimer.Start();
    }

    private void StartCueSettleInPlace(int movedId, float releasedY)
    {
        StudioRow row;
        if (!rows.TryGetValue(movedId, out row)) return;
        rowAnimY.Clear();
        foreach (int id in visibleRowOrder) rowAnimY[id] = rows[id].Top;
        rowAnimY[movedId] = releasedY;
        row.Top = (int)Math.Round(releasedY);
        row.BringToFront();
        dragAnimTimer.Start();
    }

    private void SetCuePlaceholder(Rectangle bounds)
    {
        if (rowContent.PlaceholderBounds == bounds) return;
        rowContent.PlaceholderBounds = bounds;
        rowContent.Invalidate();
    }

    private void CancelCueDrag()
    {
        dragScrollTimer.Stop();
        dragAnimTimer.Stop();
        dragScrollDelta = 0;
        if (dragSourceRow != null)
        {
            dragSourceRow.SetDragging(false);
            if (dragSourceRow.Capture) dragSourceRow.Capture = false;
            dragSourceRow = null;
        }
        dragCueId = 0;
        dragSourceIndex = -1;
        dragTargetIndex = -1;
        draggingCue = false;
        cueDropToGroup = false;
        cueDropTargetGroup = "";
        groupSidebar.SetCueDropHighlight(false, "");
        SetCuePlaceholder(Rectangle.Empty);
        Cursor = Cursors.Default;
    }

    private static bool MatchesCueSearch(Cue cue, string filter)
    {
        string original = Path.GetFileName(cue.LocalFile);
        return SongName(cue).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            original.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            Shortcut(cue).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            (cue.Group ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void PaintListHeading(object sender, PaintEventArgs args)
    {
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        string title = CurrentHeadingTitle();
        int maxTitleWidth = Math.Max(StudioTheme.S(60), listHeading.Width - StudioTheme.S(230));
        int measured = TextRenderer.MeasureText(args.Graphics, title, StudioTheme.Strong, Size.Empty, TextFormatFlags.NoPadding).Width;
        int titleWidth = Math.Min(maxTitleWidth, measured);
        TextRenderer.DrawText(args.Graphics, title, StudioTheme.Strong, new Rectangle(StudioTheme.S(3), 0, titleWidth + StudioTheme.S(1), listHeading.Height), StudioTheme.Text, flags | TextFormatFlags.EndEllipsis);
        int capWidth = Math.Max(StudioTheme.S(26), TextRenderer.MeasureText(args.Graphics, visibleCueCount, StudioTheme.KeyFont, Size.Empty, TextFormatFlags.NoPadding).Width + StudioTheme.S(14));
        var badge = new Rectangle(titleWidth + StudioTheme.S(13), (listHeading.Height - StudioTheme.S(20)) / 2, capWidth, StudioTheme.S(20));
        StudioTheme.Shape(args.Graphics, badge, 6, StudioTheme.Surface, StudioTheme.Border);
        TextRenderer.DrawText(args.Graphics, visibleCueCount, StudioTheme.KeyFont, badge, StudioTheme.Secondary, flags | TextFormatFlags.HorizontalCenter);
        if (rows.Count > 0)
        {
            const string hint = "拖动行可排序或移入左侧分组";
            int hintLeft = badge.Right + StudioTheme.S(12);
            int hintWidth = listHeading.Width - hintLeft - StudioTheme.S(2);
            if (hintWidth >= StudioTheme.S(140))
                TextRenderer.DrawText(args.Graphics, hint, StudioTheme.Small, new Rectangle(hintLeft, 0, hintWidth, listHeading.Height),
                    StudioTheme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    private int ArrangeRows(int width)
    {
        int y = 0;
        int rowHeight = StudioTheme.S(StudioTheme.RowHeight);
        int gap = StudioTheme.S(StudioTheme.RowGap);
        foreach (int id in visibleRowOrder)
        {
            StudioRow row = rows[id];
            if (draggingCue || dragAnimTimer.Enabled) row.Width = width;
            else row.SetBounds(0, y, width, rowHeight);
            y += rowHeight + gap;
        }
        if (rows.Count != 0) return y - gap;
        int height = scrollRows.Height;
        emptyState.SetBounds(0, 0, width, height);
        return height;
    }

    private void PollStudioUi()
    {
        if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return;
        bool playing = local.IsPlaying;
        SpeechMixMode currentSpeech = playing ? local.SpeechMode : SpeechMixMode.Normal;
        if (playing || lastPlaying)
        {
            double seconds = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            double glow = (1 + Math.Sin(seconds * 5)) / 2;
            foreach (var row in rows.Values)
            {
                bool active = playing && local.IsPlayingCue(row.Cue);
                row.SetPlaying(active, active ? local.Fraction(row.Cue) : 0, glow);
            }
        }
        if (lastBindingCount != bindings.Count || lastEnabledCount != enabled.Count || lastPlaying != playing ||
            lastRecording != recording || lastSpeechMode != currentSpeech)
        {
            lastBindingCount = bindings.Count;
            lastEnabledCount = enabled.Count;
            lastRecording = recording;
            lastSpeechMode = currentSpeech;
            string playText = !playing ? "音频待命" :
                (currentSpeech == SpeechMixMode.Pause ? "人声暂停中" :
                 currentSpeech == SpeechMixMode.Duck ? "人声压低中" : "音频播放中");
            engine.Text = lastBindingCount + " 条绑定  /  " + playText + "  /  " +
                (recording ? "录制快捷键" : "热键 " + lastEnabledCount + "/" + lastBindingCount);
        }
        lastPlaying = playing;
        if (lastFeedback != 0)
        {
            double age = (Stopwatch.GetTimestamp() - lastFeedback) * 1000.0 / Stopwatch.Frequency;
            status.ForeColor = StudioTheme.Blend(StudioTheme.Muted, statusColor, Math.Max(.26, Math.Min(1, age / 145)));
            if (age >= 145) lastFeedback = 0;
        }
    }

    private void LoadDisabled()
    {
        try
        {
            if (!File.Exists(disabledSettings)) return;
            foreach (string line in File.ReadAllLines(disabledSettings))
            {
                string key = line.Trim();
                if (key.Length > 0 && key.Length <= 40) disabledShortcuts.Add(key);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private bool IsUserDisabled(Cue cue) { return disabledShortcuts.Contains(Shortcut(cue)); }
    private void SaveDisabled()
    {
        if (disabledShortcuts.Count == 0 && !File.Exists(disabledSettings)) return;
        string pending = disabledSettings + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(disabledSettings)));
            File.WriteAllLines(pending, disabledShortcuts.OrderBy(key => key, StringComparer.OrdinalIgnoreCase));
            if (File.Exists(disabledSettings)) File.Replace(pending, disabledSettings, null);
            else File.Move(pending, disabledSettings);
        }
        catch (Exception) { throw new CueException("无法保存快捷键启用状态，请检查目录权限。"); }
        finally { try { File.Delete(pending); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    internal Task ToggleBinding(int id) { return SerializePlayback(() => { ToggleBindingCore(id); return Task.CompletedTask; }); }

    private void ToggleBindingCore(int id)
    {
        Cue cue;
        if (!bindings.TryGetValue(id, out cue)) return;
        string chord = Shortcut(cue);
        if (enabled.Contains(id))
        {
            StopBindingPlayback(id, cue);
            disabledShortcuts.Add(chord);
            try { SaveDisabled(); } catch { disabledShortcuts.Remove(chord); throw; }
            UnregisterHotKey(Handle, id);
            enabled.Remove(id);
            SetStatus("已禁用  " + chord, false);
        }
        else
        {
            if (!File.Exists(cue.LocalFile)) throw new CueException("找不到本地音频，请重新选择文件。");
            if (cue.Key == 0) throw new CueException("请编辑此条绑定并分配快捷键。");
            if (IsPanicChord(cue.Modifiers, cue.Key)) throw new CueException("此快捷键已用于全局急停。");
            if (enabled.Any(other => SameKey(bindings[other], cue))) throw new CueException("此快捷键已分配给另一条绑定。");
            if (recording || !Register(id, cue)) throw new CueException(chord + " 已被占用或无法注册。");
            if (disabledShortcuts.Remove(chord))
            {
                try { SaveDisabled(); } catch { disabledShortcuts.Add(chord); UnregisterHotKey(Handle, id); throw; }
            }
            enabled.Add(id);
            SetStatus("已启用  " + chord, false);
        }
        RefreshList(id);
    }

    private void SuspendHotkeysForRecording(bool suspend)
    {
        if (recording == suspend || IsDisposed || exiting || shutdownPending) return;
        recording = suspend;
        if (suspend)
        {
            UnregisterPanic();
            foreach (int id in held.Keys.ToArray()) ReleaseHeld(id);
            foreach (int id in enabled) UnregisterHotKey(Handle, id);
            return;
        }
        foreach (int id in enabled.ToArray())
            if (!Register(id, bindings[id])) enabled.Remove(id);
        RestorePanicRegistration();
        RefreshList(0);
    }

    private string CheckShortcut(int id, uint mods, uint key)
    {
        if (key == 0) return "";
        if (IsPanicChord(mods, key)) return "此快捷键已用于全局急停。";
        var chord = new Cue { Modifiers = mods, Key = key };
        if (bindings.Any(p => p.Key != id && SameKey(p.Value, chord))) return "此快捷键已分配给另一条绑定。";
        if (recording || (id != 0 && enabled.Contains(id) && SameKey(bindings[id], chord))) return "";
        int probe = AllocateId();
        if (!Register(probe, chord)) return "此快捷键已被 Windows 或其他程序占用。";
        UnregisterHotKey(Handle, probe);
        return "";
    }
}
