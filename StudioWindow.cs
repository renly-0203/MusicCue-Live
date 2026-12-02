using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

internal sealed partial class CueWindow
{
    private readonly Label status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = Padding.Empty, Font = StudioTheme.Small };
    private readonly Label engine = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true, ForeColor = StudioTheme.Muted, Font = StudioTheme.Small, Margin = Padding.Empty };
    private readonly Control listHeading = new Control { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "声音列表" };
    private string visibleCueCount = "0";
    private readonly DarkScrollPanel scrollRows = new DarkScrollPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel rowContent = new Panel { Margin = Padding.Empty };
    private readonly Dictionary<int, StudioRow> rows = new Dictionary<int, StudioRow>();
    private readonly StudioEmptyState emptyState = new StudioEmptyState();
    private readonly StudioDropHint dropHint = new StudioDropHint();
    private readonly Timer dropLeaveTimer = new Timer { Interval = 40 };
    private readonly StudioInput search = new StudioInput("搜索声音", "搜索音频或快捷键", StudioGlyph.Search);
    private ModernButton addLocal;
    private readonly ToolTip tips = new ToolTip { InitialDelay = 360 };
    private readonly ContextMenuStrip studioSettingsMenu = new StudioContextMenu(true);
    private readonly Timer studioTimer = new Timer { Interval = StudioTheme.AnimationTick };
    private readonly HashSet<string> disabledShortcuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly string disabledSettings;
    private bool recording;
    private bool lastPlaying, lastRecording;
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
        ClientSize = new Size(Math.Min(StudioTheme.S(958), Math.Max(1, workArea.Width - StudioTheme.S(32))),
            Math.Min(StudioTheme.S(538), Math.Max(1, workArea.Height - StudioTheme.S(64))));
        MinimumSize = new Size(Math.Min(Width, StudioTheme.S(815)), Math.Min(Height, StudioTheme.S(380)));
        StartPosition = FormStartPosition.CenterScreen;
        StudioTheme.AttachDarkFrame(this);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = StudioTheme.Insets(24, 13, 24, 0), Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(79)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(32)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(StudioTheme.FooterHeight)));
        layout.Controls.Add(StudioHeader(), 0, 0);

        var toolbar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        addLocal = ActionButton("添加本地音频", StudioGlyph.Add, () => Edit(0, true), 154);
        addLocal.Primary = true;
        addLocal.Location = StudioTheme.PointAt(0, 11);
        var addPlayer = ActionButton("绑定播放器", StudioGlyph.Link, () => Edit(0, false), 128);
        addPlayer.Location = StudioTheme.PointAt(164, 11);
        search.Width = StudioTheme.S(224);
        toolbar.Resize += (s, e) => search.Location = new Point(toolbar.ClientSize.Width - search.Width, StudioTheme.S(11));
        search.Input.TextChanged += (s, e) => RefreshList(0);
        toolbar.Controls.AddRange(new Control[] { addLocal, addPlayer, search });
        layout.Controls.Add(toolbar, 0, 1);

        listHeading.Paint += PaintListHeading;
        layout.Controls.Add(listHeading, 0, 2);
        scrollRows.AccessibleName = "声音列表";
        scrollRows.Mount(rowContent, ArrangeRows);
        var list = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        dropHint.Dock = DockStyle.Fill;
        list.Controls.Add(scrollRows);
        list.Controls.Add(dropHint);
        dropHint.BringToFront();
        layout.Controls.Add(list, 0, 3);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        footer.Controls.Add(status, 0, 0);
        footer.Controls.Add(engine, 1, 0);
        footer.Paint += (s, e) => { e.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), 0, 0, footer.Width, 0); };
        layout.Controls.Add(footer, 0, 4);
        Controls.Add(layout);
        AudioFileDrop.Enable(this, OnAudioDragEnter, OnAudioDragDrop, OnAudioDragLeave);
        AudioFileDrop.Enable(emptyState, OnAudioDragEnter, OnAudioDragDrop, OnAudioDragLeave);
        dropLeaveTimer.Tick += (s, e) => SetDropHint(false);
        studioTimer.Tick += (s, e) => PollStudioUi();
        VisibleChanged += (s, e) => { if (!Visible) SetDropHint(false); UpdateUiRefresh(); };
        Resize += (s, e) => UpdateUiRefresh();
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
        var settings = new ModernButton("", StudioGlyph.Settings, "设置") { Size = StudioTheme.SizeAt(39, StudioTheme.InputHeight) };
        tips.SetToolTip(settings, "窗口设置");
        ConfigureStudioMenu(settings);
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

    private void ConfigureStudioMenu(Control anchor)
    {
        var padding = StudioTheme.Insets(5, 6, 12, 6);
        var pin = new ToolStripMenuItem("置顶窗口") { ForeColor = StudioTheme.Text, Padding = padding };
        pin.Click += (s, e) => { TopMost = !TopMost; SaveWindowPreferences(); };
        var clear = new ToolStripMenuItem("清空搜索") { ForeColor = StudioTheme.Text, Padding = padding };
        clear.Click += (s, e) => search.Input.Clear();
        var output = new ToolStripMenuItem("音频输出…") { ForeColor = StudioTheme.Text, Padding = padding };
        output.Click += (s, e) => BeginInvoke((MethodInvoker)OpenAudioAfterMenu);
        var globalPanic = new ToolStripMenuItem("全局急停热键…") { ForeColor = StudioTheme.Text, Padding = padding };
        globalPanic.Click += (s, e) => BeginInvoke((MethodInvoker)OpenPanicSettings);
        var startup = new ToolStripMenuItem("开机自动启动") { ForeColor = StudioTheme.Text, Padding = padding };
        startup.Click += (s, e) => {
            try
            {
                StartupRegistration.Set(Application.ExecutablePath, !startup.Checked, true);
                startup.Checked = !startup.Checked;
                SetStatus(startup.Checked ? "已启用开机自动启动。" : "已关闭开机自动启动。", false);
            }
            catch (Exception) { SetStatus("无法更新开机自动启动。请检查当前用户的注册表权限。", true); }
        };
        var updates = new ToolStripMenuItem("检查更新…") { ForeColor = StudioTheme.Text, Padding = padding };
        updates.Click += (s, e) => BeginInvoke((MethodInvoker)OpenUpdateDialog);
        studioSettingsMenu.Items.AddRange(new ToolStripItem[] { output, pin, clear, globalPanic, startup, updates });
        studioSettingsMenu.Opening += (s, e) => {
            pin.Checked = TopMost;
            try { startup.Checked = StartupRegistration.Targets(StartupRegistration.Current(), Application.ExecutablePath); startup.Enabled = true; }
            catch (Exception) { startup.Checked = false; startup.Enabled = false; }
        };
        anchor.Click += (s, e) => studioSettingsMenu.Show(anchor, new Point(anchor.Width - StudioTheme.S(155), anchor.Height + StudioTheme.S(3)));
    }

    private void OpenUpdateDialog()
    {
        if (IsDisposed || exiting || !Visible || !Enabled) return;
        using (var dialog = new UpdateDialog()) dialog.ShowDialog(this);
    }

    private async void OpenAudioAfterMenu()
    {
        if (IsDisposed || exiting || !Visible) return;
        if (studioSettingsMenu.Visible) studioSettingsMenu.Close();
        await HandleTrayAction(ConfigureAudio);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && Visible && ContainsFocus)
        {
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

    private void RefreshList(int selected)
    {
        int previousOffset = scrollRows.ContentOffset;
        string filter = search.Input.Text.Trim();
        rowContent.SuspendLayout();
        try
        {
            foreach (var row in rows.Values) row.Dispose();
            rows.Clear();
            rowContent.Controls.Clear();
            foreach (var pair in bindings.OrderBy(pair => pair.Key))
            {
                var cue = pair.Value;
                if (filter.Length > 0 && !MatchesCueSearch(cue, filter)) continue;
                int id = pair.Key;
                bool missing = cue.LocalFile != null && !File.Exists(cue.LocalFile);
                var row = new StudioRow(cue, !missing && cue.Key != 0 && !IsUserDisabled(cue), enabled.Contains(id), missing);
                row.Play.Click += (s, e) => { if (IsPlayingCue(cue)) StopCue(cue); else QueuePlayback(cue); };
                row.Edit.Click += async (s, e) => await HandleTrayAction(() => Edit(id, null));
                row.MouseDoubleClick += async (s, e) => {
                    if (e.Button == MouseButtons.Left && row.GetChildAtPoint(e.Location) == null)
                        await HandleTrayAction(() => Edit(id, null));
                };
                row.Delete.Click += async (s, e) => await HandleTrayAction(() => ConfirmRemoveBinding(id));
                row.Switch.Click += async (s, e) => await HandleTrayAction(() => ToggleBinding(id));
                tips.SetToolTip(row.Play, "试播 / 停止");
                tips.SetToolTip(row.Edit, "编辑绑定");
                tips.SetToolTip(row.Delete, "移除绑定（不删除音频）");
                tips.SetToolTip(row.Switch, missing ? "找不到本地音频，请重新选择文件。" : row.Switch.AccessibleDescription);
                AudioFileDrop.Enable(row, OnAudioDragEnter, OnAudioDragDrop, OnAudioDragLeave);
                rowContent.Controls.Add(row);
                rows.Add(id, row);
            }
            if (rows.Count == 0)
            {
                emptyState.SetMode(bindings.Count == 0 && filter.Length == 0);
                rowContent.Controls.Add(emptyState);
            }
            scrollRows.Reflow();
            scrollRows.ScrollTo(previousOffset);
            visibleCueCount = (filter.Length > 0 ? rows.Count + " / " : "") + bindings.Count;
            listHeading.AccessibleName = "声音列表 " + visibleCueCount;
            listHeading.Invalidate();
            PollStudioUi();
        }
        finally { rowContent.ResumeLayout(); }
    }

    private static bool MatchesCueSearch(Cue cue, string filter)
    {
        string original = cue.LocalFile == null ? cue.Track.SongLabel : Path.GetFileName(cue.LocalFile);
        return SongName(cue).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            original.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            Shortcut(cue).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void PaintListHeading(object sender, PaintEventArgs args)
    {
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        const string title = "声音列表";
        int titleWidth = TextRenderer.MeasureText(args.Graphics, title, StudioTheme.Strong, Size.Empty, TextFormatFlags.NoPadding).Width;
        TextRenderer.DrawText(args.Graphics, title, StudioTheme.Strong, new Rectangle(StudioTheme.S(3), 0, titleWidth + StudioTheme.S(1), listHeading.Height), StudioTheme.Text, flags);
        int capWidth = Math.Max(StudioTheme.S(26), TextRenderer.MeasureText(args.Graphics, visibleCueCount, StudioTheme.KeyFont, Size.Empty, TextFormatFlags.NoPadding).Width + StudioTheme.S(14));
        var badge = new Rectangle(titleWidth + StudioTheme.S(13), (listHeading.Height - StudioTheme.S(20)) / 2, capWidth, StudioTheme.S(20));
        StudioTheme.Shape(args.Graphics, badge, 6, StudioTheme.Surface, StudioTheme.Border);
        TextRenderer.DrawText(args.Graphics, visibleCueCount, StudioTheme.KeyFont, badge, StudioTheme.Secondary, flags | TextFormatFlags.HorizontalCenter);
    }

    private int ArrangeRows(int width)
    {
        int y = 0;
        foreach (var row in rows.Values)
        {
            row.SetBounds(0, y, width, StudioTheme.S(StudioTheme.RowHeight));
            y += StudioTheme.S(StudioTheme.RowHeight) + StudioTheme.S(StudioTheme.RowGap);
        }
        if (rows.Count != 0) return y - StudioTheme.S(StudioTheme.RowGap);
        int height = scrollRows.Height;
        emptyState.SetBounds(0, 0, width, height);
        return height;
    }

    private bool IsPlayingCue(Cue cue)
    {
        if (cue.LocalFile != null) return local.IsPlayingCue(cue);
        if (activeCue == null || !SameKey(activeCue, cue)) return false;
        try
        {
            if (activeSession == null) return false;
            var info = activeSession.GetPlaybackInfo();
            return info != null && info.PlaybackStatus == Playback.Playing;
        }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    private double CueFraction(Cue cue)
    {
        try
        {
            double start = cue.FollowPlayerPosition ? 0 : cue.StartMilliseconds;
            double end, position;
            if (cue.LocalFile != null)
                return local.Fraction(cue);
            else
            {
                var timeline = activeSession.GetTimelineProperties();
                end = cue.StopMilliseconds.HasValue ? cue.StopMilliseconds.Value : timeline.EndTime.TotalMilliseconds;
                position = SystemMedia.EstimatedPosition(timeline, activeSession.GetPlaybackInfo());
            }
            return end > start ? Math.Max(0, Math.Min(1, (position - start) / (end - start))) : 0;
        }
        catch (System.Runtime.InteropServices.COMException) { return 0; }
    }

    private void PollStudioUi()
    {
        if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return;
        bool playing = local.IsPlaying || (activeCue != null && IsPlayingCue(activeCue));
        if (playing || lastPlaying)
        {
            double seconds = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            double glow = (1 + Math.Sin(seconds * 5)) / 2;
            foreach (var row in rows.Values)
            {
                bool active = playing && IsPlayingCue(row.Cue);
                row.SetPlaying(active, active ? CueFraction(row.Cue) : 0, glow);
            }
        }
        if (lastBindingCount != bindings.Count || lastEnabledCount != enabled.Count || lastPlaying != playing || lastRecording != recording)
        {
            lastBindingCount = bindings.Count;
            lastEnabledCount = enabled.Count;
            lastRecording = recording;
            engine.Text = lastBindingCount + " 条绑定  /  " + (playing ? "音频播放中" : "音频待命") + "  /  " +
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

    internal Task ToggleBinding(int id) { return SerializePlayback(() => ToggleBindingCore(id)); }

    private async Task ToggleBindingCore(int id)
    {
        Cue cue;
        if (!bindings.TryGetValue(id, out cue)) return;
        string chord = Shortcut(cue);
        if (enabled.Contains(id))
        {
            await StopBindingPlayback(id, cue);
            disabledShortcuts.Add(chord);
            try { SaveDisabled(); } catch { disabledShortcuts.Remove(chord); throw; }
            UnregisterHotKey(Handle, id);
            enabled.Remove(id);
            SetStatus("已禁用  " + chord, false);
        }
        else
        {
            if (cue.LocalFile != null && !File.Exists(cue.LocalFile)) throw new CueException("找不到本地音频，请重新选择文件。");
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
        if (recording == suspend) return;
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

    private async Task ConfigureAudio()
    {
        if (editing || configuringAudio || confirmingRemoval || exiting) return;
        configuringAudio = true;
        try
        {
            using (var dialog = new AudioRouteDialog(routing, LocalPlayer.Devices()))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                await StopRequested();
                dialog.Routing.Save(settingsDirectory);
                routing = dialog.Routing;
                local.SetRouting(routing);
                SetStatus("已更新本地音频输出", false);
            }
        }
        finally { configuringAudio = false; }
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
