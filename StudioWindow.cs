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
    private bool importingUrl;
    private bool openingSettings;
    private readonly ToolTip tips = new ToolTip { InitialDelay = 360 };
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
            using (var dialog = new SettingsDialog(routing, preferences, devices, startup,
                SuspendHotkeysForRecording, PanicConflict, SaveSettings)) dialog.ShowDialog(this);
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
                bool missing = !File.Exists(cue.LocalFile);
                var row = new StudioRow(cue, !missing && cue.Key != 0 && !IsUserDisabled(cue), enabled.Contains(id), missing);
                row.Play.Click += (s, e) => { if (local.IsPlayingCue(cue)) StopCue(cue); else QueuePlayback(cue); };
                row.Edit.Click += async (s, e) => await HandleTrayAction(() => Edit(id));
                row.MouseDoubleClick += async (s, e) => {
                    if (e.Button == MouseButtons.Left && row.GetChildAtPoint(e.Location) == null)
                        await HandleTrayAction(() => Edit(id));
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
        string original = Path.GetFileName(cue.LocalFile);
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

    private void PollStudioUi()
    {
        if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return;
        bool playing = local.IsPlaying;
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
