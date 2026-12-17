using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class CueEditor : Form
{
    private readonly StudioInput file = new StudioInput("音频文件", "选择本地音频文件");
    private readonly StudioSelect groupSelect = new StudioSelect("所属分组");
    private readonly List<string> groupChoices = new List<string>();
    private readonly StudioSelect trigger = new StudioSelect("按键触发");
    private readonly StudioSelect mix = new StudioSelect("混音方式");
    private readonly StudioSelect loop = new StudioSelect("循环方式");
    private readonly StudioInput displayName = new StudioInput("显示名称 · 可选", "留空则使用默认名称");
    private readonly StudioInput fadeIn = new StudioInput("淡入毫秒", "80", numeric: true);
    private readonly StudioInput fadeOut = new StudioInput("淡出毫秒", "80", numeric: true);
    private readonly VolumeSlider volume = new VolumeSlider();
    private readonly Waveform waveform = new Waveform();
    private CancellationTokenSource waveformWork;
    private readonly ToolTip editorTips = new ToolTip();
    private Cue previewing;
    private Cue previewStarting;
    private double? localDuration;
    private ModernButton audition;
    private System.Windows.Forms.Timer previewIndicator;
    private long previewIndicatorStarted;
    private bool editingRange;
    private readonly StudioInput start = new StudioInput("起点", "00:00.0", numeric: true);
    private readonly StudioInput stop = new StudioInput("结束点", "留空至曲末", numeric: true);
    private readonly Label feedback = Brand.Text("", StudioTheme.Small, StudioTheme.CoralHover);
    private readonly HotkeyRecorderBox recorder;
    internal Func<Cue, Task<int>> Submit { get; set; }
    private bool saving;
    internal Action<bool> RecordState { get; set; }
    internal Func<uint, uint, string> CheckConflict { get; set; }
    internal Func<Cue, Task> Preview { get; set; }
    internal Action<Cue> StopPreview { get; set; }
    internal Func<Cue, bool> IsPreviewPlaying { get; set; }

    internal CueEditor(Cue previous, uint suggested, string initialFile = null, string initialName = null, WaveformData initialWaveform = null,
        IEnumerable<string> groups = null, string defaultGroup = null)
    {
        string title = previous != null ? "编辑快捷键" : "添加本地音频";
        Text = title + " · MusicCue";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        ForeColor = StudioTheme.Text;
        BackColor = StudioTheme.Card;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = StudioTheme.SizeAt(650, 762);
        Rectangle screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(ClientSize.Width, Math.Max(1, screen.Width - StudioTheme.S(32))),
            Math.Min(ClientSize.Height, Math.Max(1, screen.Height - StudioTheme.S(64))));
        MinimumSize = new Size(Math.Min(Width, StudioTheme.S(478)), Math.Min(Height, StudioTheme.S(385)));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        StudioTheme.AttachDarkFrame(this);

        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = StudioTheme.Insets(24, 14, 24, 13) };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(FooterHeight)));
        frame.Controls.Add(CreateHeader(title, previous == null ? "本地文件" : CueWindow.SongName(previous)), 0, 0);
        var scroll = new DarkScrollPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "音频绑定表单" };
        var form = new TableLayoutPanel { ColumnCount = 1, Margin = Padding.Empty, Padding = StudioTheme.Insets(0, 9, 0, 0) };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.Controls.Add(scroll, 0, 1);
        displayName.Input.Text = previous == null ? (initialName ?? "") : previous.Name ?? "";

        file.Input.ReadOnly = true;
        file.Input.Text = initialFile ?? (previous == null ? "" : previous.LocalFile);
        var browse = new ModernButton("选择文件", StudioGlyph.None) { Dock = DockStyle.Fill };
        browse.Click += (s, e) => Browse();
        form.Controls.Add(Group("音频文件", Pair(file, browse, 106)));
        loop.Items.AddRange(new object[] { "单次播放", "循环播放" });
        loop.SelectedIndex = previous != null && previous.Loop ? 1 : 0;
        form.Controls.Add(Halves(Group("显示名称 · 可选", displayName), Group("循环方式", loop)));
        string selectedGroup = AppPreferences.NormalizeGroupName(previous != null ? previous.Group : defaultGroup);
        groupChoices.Add("");
        groupSelect.Items.Add(AppPreferences.UngroupedLabel);
        if (groups != null)
        {
            foreach (string raw in groups)
            {
                string g = AppPreferences.NormalizeGroupName(raw);
                if (g.Length == 0 || groupChoices.Exists(existing => AppPreferences.SameGroup(existing, g))) continue;
                groupChoices.Add(g);
                groupSelect.Items.Add(g);
            }
        }
        if (selectedGroup.Length > 0 && !groupChoices.Exists(existing => AppPreferences.SameGroup(existing, selectedGroup)))
        {
            groupChoices.Add(selectedGroup);
            groupSelect.Items.Add(selectedGroup);
        }
        int selectedGroupIndex = selectedGroup.Length == 0 ? 0 :
            Math.Max(0, groupChoices.FindIndex(existing => AppPreferences.SameGroup(existing, selectedGroup)));
        groupSelect.SelectedIndex = selectedGroupIndex;
        form.Controls.Add(Group("所属分组", groupSelect));
        loop.SelectedIndexChanged += (s, e) => CancelPreview();
        file.Input.TextChanged += (s, e) => { CancelPreview(); ReloadWaveform(); };
        var waveHeading = new Panel { Height = StudioTheme.S(31), Dock = DockStyle.Top, Margin = Padding.Empty };
        var caption = Brand.Text("片段波形", StudioTheme.Strong, StudioTheme.Text);
        audition = new ModernButton("试听", StudioGlyph.Play, "试听选区") { Width = StudioTheme.S(84), Height = StudioTheme.S(26), Font = StudioTheme.Small };
        editorTips.SetToolTip(audition, "试听选区；焦点在波形时也可按空格");
        editorTips.SetToolTip(waveform, "拖动两个标记调整选区。方向键微调；Shift + 方向键调整结束点。");
        waveHeading.Layout += (s, e) => {
            audition.Location = new Point(waveHeading.ClientSize.Width - audition.Width, 0);
            caption.Location = new Point(0, (audition.Height - caption.Height) / 2);
        };
        audition.Click += async (s, e) => await TogglePreview();
        waveHeading.Controls.AddRange(new Control[] { caption, audition });
        form.Controls.Add(waveHeading);
        waveform.Dock = DockStyle.Top;
        waveform.Margin = StudioTheme.Insets(0, 0, 0, 10);
        waveform.Changed += (from, to) => {
            editingRange = true;
            start.Input.Text = StudioTheme.DisplayTime(from);
            stop.Input.Text = to.HasValue ? StudioTheme.DisplayTime(to.Value) : "";
            editingRange = false;
        };
        waveform.Preview += async () => await TogglePreview();
        form.Controls.Add(waveform);

        start.Input.Text = previous == null ? "00:00.0" : StudioTheme.DisplayTime(previous.StartMilliseconds);
        stop.Input.Text = previous != null && previous.StopMilliseconds.HasValue ? StudioTheme.DisplayTime(previous.StopMilliseconds.Value) : "";
        var timingGrid = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty };
        timingGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        timingGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        timingGrid.Controls.Add(Group("起点", start, StudioTheme.Insets(0, 0, 8, CompactGap)), 0, 0);
        timingGrid.Controls.Add(Group("结束点 · 可选", stop, StudioTheme.Insets(8, 0, 0, CompactGap)), 1, 0);
        form.Controls.Add(timingGrid);
        start.Input.TextChanged += (s, e) => { CancelPreview(); RefreshRange(); };
        stop.Input.TextChanged += (s, e) => { CancelPreview(); RefreshRange(); };
        RefreshRange();

        trigger.Items.AddRange(new object[] { "切换播停", "连按重播", "按住播放" });
        trigger.SelectedIndex = previous == null ? 0 : (int)previous.Trigger;
        mix.Items.AddRange(new object[] { "互斥：停止其他音频", "叠加：保留正在播放的音频" });
        mix.SelectedIndex = previous != null && previous.Overlay ? 1 : 0;
        form.Controls.Add(Halves(Group("按键触发", trigger), Group("混音方式", mix)));
        volume.Level = previous == null ? 100 : previous.VolumePercent;
        volume.ValueChanged += (s, e) => CancelPreview();
        fadeIn.Input.Text = (previous == null ? 80 : previous.FadeInMs).ToString();
        fadeOut.Input.Text = (previous == null ? 80 : previous.FadeOutMs).ToString();
        form.Controls.Add(Group("独立音量", volume, fieldHeight: 27));
        form.Controls.Add(Halves(Group("淡入 · ms", fadeIn), Group("淡出 · ms", fadeOut)));

        recorder = new HotkeyRecorderBox(previous == null ? 3U : previous.Modifiers, previous == null ? suggested : previous.Key);
        var clear = new ModernButton("", StudioGlyph.Clear, "清除快捷键") { Dock = DockStyle.Fill };
        clear.Click += (s, e) => { recorder.EndRecording(); recorder.Assign(0, 0); };
        recorder.ValueChanged += (s, e) => UpdateConflict();
        recorder.CaptureRejected += message => feedback.Text = message;
        recorder.RecordingChanged += (s, e) => {
            if (RecordState != null) RecordState(recorder.Recording);
            UpdateConflict();
        };
        form.Controls.Add(Group("全局快捷键", Pair(recorder, clear, 42), StudioTheme.Insets(0, 0, 0, 4)));
        feedback.AutoSize = false;
        feedback.Dock = DockStyle.Fill;
        feedback.TextAlign = ContentAlignment.MiddleLeft;
        feedback.AutoEllipsis = true;
        feedback.Margin = StudioTheme.Insets(2, 0, 12, 0);
        feedback.MinimumSize = Size.Empty;
        feedback.MaximumSize = Size.Empty;
        scroll.Mount(form, width => form.GetPreferredSize(new Size(width, 0)).Height);
        form.Layout += (sender, args) => scroll.Reflow();

        var save = new ModernButton("保存绑定", StudioGlyph.None) { Width = StudioTheme.S(112), Primary = true };
        var cancel = new ModernButton("取消", StudioGlyph.None) { Width = StudioTheme.S(85), Ghost = true, DialogResult = DialogResult.Cancel };
        save.Click += async (sender, args) => await Save();
        frame.Controls.Add(CreateFooter(cancel, save, feedback), 0, 2);
        Controls.Add(frame);
        AudioFileDrop.Enable(this, OnAudioDragEnter, OnAudioDragDrop);
        feedback.TextChanged += (sender, args) => editorTips.SetToolTip(feedback, feedback.Text);
        AcceptButton = save;
        CancelButton = cancel;
        Shown += (s, e) => {
            UpdateConflict();
            if (initialWaveform == null || !string.Equals(file.Input.Text, initialFile, StringComparison.OrdinalIgnoreCase))
                ReloadWaveform();
        };
        FormClosing += (s, e) => { if (saving && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; DialogResult = DialogResult.None; } };
        FormClosed += (s, e) => {
            if (previewIndicator != null) previewIndicator.Stop();
            recorder.EndRecording();
            if (waveformWork != null) waveformWork.Cancel();
            CancelPreview();
        };
        Disposed += (s, e) => { if (previewIndicator != null) previewIndicator.Dispose(); editorTips.Dispose(); };
        if (initialWaveform != null)
        {
            localDuration = initialWaveform.Duration;
            waveform.SetWave(initialWaveform);
            RefreshRange();
        }
    }

    private static Control Halves(Control left, Control right)
    {
        var panel = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        left.Margin = StudioTheme.Insets(0, 0, 8, CompactGap);
        right.Margin = StudioTheme.Insets(8, 0, 0, CompactGap);
        panel.Controls.Add(left, 0, 0); panel.Controls.Add(right, 1, 0);
        return panel;
    }

    private async void ReloadWaveform()
    {
        if (waveformWork != null) waveformWork.Cancel();
        localDuration = null;
        waveform.SetWave(null);
        string path = file.Input.Text;
        if (!File.Exists(path)) { waveform.Message = "选择音频以显示波形"; waveform.Invalidate(); return; }
        waveform.Message = "正在解析波形…";
        waveform.Invalidate();
        var work = new CancellationTokenSource();
        waveformWork = work;
        try
        {
            var value = await Task.Run(() => WaveformData.Read(path, 700, work.Token), work.Token);
            if (!work.IsCancellationRequested && !IsDisposed) { localDuration = value.Duration; waveform.SetWave(value); RefreshRange(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!work.IsCancellationRequested && !IsDisposed) { waveform.Message = "无法解析此音频的波形"; waveform.Invalidate(); } }
        finally { if (waveformWork == work) waveformWork = null; work.Dispose(); }
    }

    private void RefreshRange()
    {
        if (editingRange) return;
        var from = Cue.ParseTime(start.Input.Text);
        if (from.HasValue) waveform.SetRange(from.Value, Cue.ParseTime(stop.Input.Text));
    }

    private async Task TogglePreview()
    {
        if (previewing != null && (ReferenceEquals(previewing, previewStarting) ||
            (IsPreviewPlaying != null && IsPreviewPlaying(previewing))))
        {
            CancelPreview();
            return;
        }
        if (Preview == null) return;
        Cue cue = null;
        try
        {
            feedback.Text = "";
            cue = Draft(true);
            cue.Overlay = true;
            previewing = previewStarting = cue;
            await Preview(cue);
            if (IsDisposed || !ReferenceEquals(previewing, cue)) return;
            if (previewIndicator == null)
            {
                previewIndicator = new System.Windows.Forms.Timer { Interval = 100 };
                previewIndicator.Tick += (sender, args) => RefreshAudition();
            }
            previewIndicatorStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            previewIndicator.Start();
            RefreshAudition();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!IsDisposed && (cue == null || ReferenceEquals(previewing, cue)))
            {
                CancelPreview();
                feedback.Text = error is CueException ? error.Message : "试听失败，请检查音频文件或输出设备。";
            }
        }
        finally { if (ReferenceEquals(previewStarting, cue)) previewStarting = null; }
    }

    private void CancelPreview()
    {
        var cue = previewing;
        if (cue == null) return;
        previewing = null;
        if (StopPreview != null) StopPreview(cue);
        RefreshAudition();
    }

    internal void ShowPreviewFailure(Cue cue, CueException error)
    {
        if (IsDisposed || !ReferenceEquals(previewing, cue)) return;
        CancelPreview();
        feedback.Text = error.Message;
    }

    private void RefreshAudition()
    {
        if (audition == null || audition.IsDisposed) return;
        bool active = previewing != null && IsPreviewPlaying != null && IsPreviewPlaying(previewing);
        if (previewIndicator != null && !active && (previewing == null || IsPreviewPlaying == null || audition.ActiveAccent ||
            System.Diagnostics.Stopwatch.GetTimestamp() - previewIndicatorStarted >= System.Diagnostics.Stopwatch.Frequency * 3))
            previewIndicator.Stop();
        if (audition.ActiveAccent == active) return;
        audition.ActiveAccent = active;
        audition.Glyph = active ? StudioGlyph.Stop : StudioGlyph.Play;
        audition.Accent = active ? (Color?)StudioTheme.Green : null;
        audition.Text = active ? "停止" : "试听";
        audition.AccessibleName = active ? "停止试听" : "试听选区";
        audition.Invalidate();
    }

    internal static Control CreateHeader(string title, string subtitle)
    {
        var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var mark = new BrandMark { Size = StudioTheme.SizeAt(43, 43), Location = StudioTheme.PointAt(0, 5), BackColor = StudioTheme.Card };
        var name = Brand.Text(title, StudioTheme.DialogTitle, StudioTheme.Text);
        name.Location = StudioTheme.PointAt(55, 3);
        var sub = Brand.Text(subtitle, StudioTheme.Small, StudioTheme.Muted);
        sub.Location = StudioTheme.PointAt(57, 34);
        header.Controls.AddRange(new Control[] { mark, name, sub });
        header.Paint += (s, e) => { e.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), 0, header.Height - 1, header.Width, header.Height - 1); };
        return header;
    }

    private const int CompactGap = 11;
    internal const int FooterHeight = 59;

    internal static Control CreateFooter(ModernButton cancel, ModernButton confirm, Label feedback = null)
    {
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = StudioTheme.Insets(0, 1, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        if (feedback != null) footer.Controls.Add(feedback, 0, 0);
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.Paint += (sender, args) => args.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), 0, 0, footer.Width, 0);
        var actions = new FlowLayoutPanel { Anchor = AnchorStyles.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        confirm.Margin = StudioTheme.Insets(9, 0, 0, 0);
        actions.Controls.Add(confirm);
        actions.Controls.Add(cancel);
        footer.Controls.Add(actions, 1, 0);
        return footer;
    }

    internal static Control Group(string title, Control field, Padding? margin = null, int fieldHeight = StudioTheme.InputHeight)
    {
        var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Top, AutoSize = true, Margin = margin ?? StudioTheme.Insets(0, 0, 0, CompactGap) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(20)));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(fieldHeight)));
        panel.Controls.Add(Brand.Text(title, StudioTheme.Strong, StudioTheme.Text), 0, 0);
        field.Dock = DockStyle.Fill;
        field.Margin = Padding.Empty;
        panel.Controls.Add(field, 0, 1);
        return panel;
    }

    internal static Control Pair(Control left, Control right, int rightWidth)
    {
        var panel = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, StudioTheme.S(rightWidth) + StudioTheme.S(8)));
        left.Dock = right.Dock = DockStyle.Fill;
        left.Margin = Padding.Empty; right.Margin = StudioTheme.Insets(8, 0, 0, 0);
        panel.Controls.Add(left, 0, 0);
        panel.Controls.Add(right, 1, 0);
        return panel;
    }

    private void UpdateConflict()
    {
        if (recorder.Recording || CheckConflict == null || recorder.Key == 0) { feedback.Text = ""; return; }
        feedback.Text = CheckConflict(recorder.Modifiers, recorder.Key);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (recorder != null && recorder.Recording && recorder.CaptureChord(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Browse()
    {
        using (var browser = new OpenFileDialog { Title = "选择直播音频", Filter = "音频文件|*.mp3;*.wav;*.m4a;*.flac;*.aac;*.wma", CheckFileExists = true, RestoreDirectory = true })
            if (browser.ShowDialog(this) == DialogResult.OK) ReplaceFile(browser.FileName);
    }

    private void OnAudioDragEnter(object sender, DragEventArgs e) { e.Effect = AudioFileDrop.CopyEffect(e, !saving); }

    private void OnAudioDragDrop(object sender, DragEventArgs e)
    {
        if (saving) return;
        string path = AudioFileDrop.FirstSupported(e.Data);
        if (path == null) feedback.Text = AudioFileDrop.Unsupported;
        else ReplaceFile(path);
    }

    private void ReplaceFile(string path)
    {
        if (string.Equals(file.Input.Text, path, StringComparison.OrdinalIgnoreCase)) return;
        CancelPreview();
        start.Input.Text = "00:00.0";
        stop.Input.Clear();
        feedback.Text = "";
        file.Input.Text = path;
    }

    private async Task Save()
    {
        if (saving) return;
        saving = true;
        try
        {
            recorder.EndRecording();
            await Submit(Draft(false));
            saving = false;
            if (IsDisposed) return;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (CueException error) { feedback.Text = error.Message; }
        catch (Exception) { feedback.Text = "无法保存这条绑定，请检查设置后重试。"; }
        finally { saving = false; }
    }

    private Cue Draft(bool previewOnly)
    {
        if (!previewOnly && recorder.Key == 0) throw new CueException("请录制一组包含 Ctrl、Alt 或 Shift 的快捷键。");
        long? from = Cue.ParseTime(start.Input.Text);
        long? to = Cue.ParseTime(stop.Input.Text);
        if (!from.HasValue || (!to.HasValue && !string.IsNullOrWhiteSpace(stop.Input.Text)))
            throw new CueException("时间格式有误，可输入 00:42.5 或 42.5。");
        if (!File.Exists(file.Input.Text)) throw new CueException("请先选择一个本地音频文件。");
        if (to.HasValue && to.Value <= from.Value) throw new CueException("结束点须晚于起点。");
        if (localDuration > 0)
        {
            if (from.Value >= localDuration.Value) throw new CueException("起点须早于音频总时长 " + StudioTheme.DisplayTime((long)localDuration.Value) + "。");
            if (to.HasValue && to.Value > localDuration.Value)
            {
                if (to.Value - localDuration.Value <= 100) to = null;
                else throw new CueException("结束点不能超过音频总时长。留空可播放到曲末。");
            }
        }
        int inMs = 80, outMs = 80;
        if (!int.TryParse(fadeIn.Input.Text, out inMs) || !int.TryParse(fadeOut.Input.Text, out outMs)) throw new CueException("淡化时间请输入 0 或 50–300 毫秒。");
        return new Cue {
            Name = string.IsNullOrWhiteSpace(displayName.Input.Text) ? null : displayName.Input.Text.Trim(),
            Group = groupSelect.SelectedIndex > 0 && groupSelect.SelectedIndex < groupChoices.Count ? groupChoices[groupSelect.SelectedIndex] : "",
            Loop = loop.SelectedIndex == 1,
            LocalFile = file.Input.Text,
            StartMilliseconds = from.Value, StopMilliseconds = to,
            Modifiers = previewOnly ? 7U : recorder.Modifiers, Key = previewOnly ? 123U : recorder.Key,
            VolumePercent = volume.Level, FadeInMs = inMs, FadeOutMs = outMs,
            Overlay = mix.SelectedIndex == 1, Trigger = (CueTrigger)trigger.SelectedIndex
        };
    }
}
