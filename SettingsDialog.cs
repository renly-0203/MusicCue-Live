using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class SettingsDraft
{
    internal AudioRouting Routing;
    internal uint PanicModifiers, PanicKey;
    internal bool PauseExternalOnPlay, ResumeExternalAfterPlay, TopMost;
    internal bool SpeechDetectionEnabled;
    internal SpeechAction SpeechAction;
    internal string SpeechMicDevice;
    internal int SpeechSensitivity;
    // Null means leave the existing Run entry untouched.
    internal bool? Startup;
}

internal sealed class SpeechSensitivityMeter : Control
{
    private int sensitivity = 55;
    private int levelPercent;
    private int thresholdPercent = VoiceDetectorDsp.DbToPercent(VoiceDetectorDsp.SensitivityToDb(55));
    private bool speaking;
    private string statusText = "未开启";
    private bool hasError;
    private bool dragging;
    private bool overKnob;
    internal event EventHandler ValueChanged;

    internal SpeechSensitivityMeter(int initialSensitivity)
    {
        AccessibleName = "识别灵敏度";
        AccessibleRole = AccessibleRole.Slider;
        TabStop = true;
        BackColor = StudioTheme.Surface;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Sensitivity = initialSensitivity;
    }

    internal int Sensitivity
    {
        get { return sensitivity; }
        set
        {
            int clamped = VoiceDetectorDsp.ClampSensitivity(value);
            if (sensitivity == clamped) return;
            sensitivity = clamped;
            thresholdPercent = VoiceDetectorDsp.DbToPercent(VoiceDetectorDsp.SensitivityToDb(sensitivity));
            AccessibleDescription = sensitivity + "%";
            Invalidate();
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }
    }

    internal void SetMeterState(bool enabled, int level, int threshold, bool isSpeaking, string error)
    {
        int nextLevel = enabled && string.IsNullOrEmpty(error) ? Math.Max(0, Math.Min(100, level)) : 0;
        int nextThreshold = threshold > 0 ? threshold : VoiceDetectorDsp.DbToPercent(VoiceDetectorDsp.SensitivityToDb(sensitivity));
        bool nextError = enabled && !string.IsNullOrEmpty(error);
        string nextStatus = !enabled ? "未开启" : (nextError ? "麦克风不可用" : (isSpeaking ? "检测到说话" : "等待说话"));
        if (levelPercent == nextLevel && thresholdPercent == nextThreshold && speaking == isSpeaking &&
            hasError == nextError && statusText == nextStatus) return;
        levelPercent = nextLevel;
        thresholdPercent = nextThreshold;
        speaking = enabled && !nextError && isSpeaking;
        hasError = nextError;
        statusText = nextStatus;
        Invalidate();
    }

    private Rectangle SliderTrackBounds
    {
        get
        {
            int left = StudioTheme.S(92);
            int right = Math.Max(left + StudioTheme.S(40), Width - StudioTheme.S(58));
            return new Rectangle(left, StudioTheme.S(17), right - left, StudioTheme.S(12));
        }
    }

    private Rectangle MeterTrackBounds
    {
        get
        {
            int left = StudioTheme.S(92);
            int right = Math.Max(left + StudioTheme.S(40), Width - StudioTheme.S(94));
            return new Rectangle(left, StudioTheme.S(41), right - left, StudioTheme.S(10));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(StudioTheme.Surface);
        if (Focused && Enabled)
            StudioTheme.Shape(g, new Rectangle(0, 0, Width - 1, Height - 1), 6, Color.Transparent, StudioTheme.FocusRing);

        Color titleColor = Enabled ? StudioTheme.Text : StudioTheme.Muted;
        Color subColor = Enabled ? StudioTheme.Muted : StudioTheme.DimText;
        var leftFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

        TextRenderer.DrawText(g, "识别灵敏度", StudioTheme.Strong,
            new Rectangle(StudioTheme.S(12), StudioTheme.S(8), StudioTheme.S(78), StudioTheme.S(26)), titleColor, leftFlags);

        var slider = SliderTrackBounds;
        int sliderY = slider.Top + slider.Height / 2;
        int knobX = slider.Left + (sensitivity - 1) * slider.Width / 99;
        g.DrawLine(StudioTheme.Pen(StudioTheme.GhostBorder, StudioTheme.Sf(4), true), slider.Left, sliderY, slider.Right, sliderY);
        if (knobX > slider.Left)
        {
            Color activeTrack = Enabled ? StudioTheme.Coral : StudioTheme.DimText;
            g.DrawLine(StudioTheme.Pen(activeTrack, StudioTheme.Sf(4), true), slider.Left, sliderY, knobX, sliderY);
        }
        int knobSize = StudioTheme.S((overKnob || dragging) && Enabled ? 13 : 11);
        var knobRect = new Rectangle(knobX - knobSize / 2, sliderY - knobSize / 2, knobSize, knobSize);
        g.FillEllipse(StudioTheme.Brush(Enabled ? StudioTheme.Text : StudioTheme.Muted), knobRect);
        g.DrawEllipse(StudioTheme.Pen(StudioTheme.Canvas), knobRect);

        TextRenderer.DrawText(g, sensitivity + "%", StudioTheme.Time,
            new Rectangle(Width - StudioTheme.S(52), StudioTheme.S(8), StudioTheme.S(42), StudioTheme.S(26)),
            titleColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);

        TextRenderer.DrawText(g, "实时感应", StudioTheme.Small,
            new Rectangle(StudioTheme.S(12), StudioTheme.S(34), StudioTheme.S(78), StudioTheme.S(22)), subColor, leftFlags);

        var meter = MeterTrackBounds;
        StudioTheme.Shape(g, meter, 4, StudioTheme.Canvas, StudioTheme.Border);
        if (Enabled && levelPercent > 0)
        {
            int fillWidth = Math.Max(StudioTheme.S(3), (meter.Width - 2) * levelPercent / 100);
            var fillRect = new Rectangle(meter.Left + 1, meter.Top + 1, Math.Min(meter.Width - 2, fillWidth), Math.Max(1, meter.Height - 2));
            Color meterColor = speaking ? StudioTheme.Coral : StudioTheme.Green;
            g.FillRectangle(StudioTheme.Brush(meterColor), fillRect);
        }
        // Threshold marker line (higher sensitivity = lower threshold = moves left)
        int markerX = meter.Left + 1 + (meter.Width - 2) * thresholdPercent / 100;
        Color markerColor = Enabled ? StudioTheme.Amber : StudioTheme.DimText;
        g.DrawLine(StudioTheme.Pen(markerColor, StudioTheme.Sf(2)), markerX, meter.Top - StudioTheme.S(2), markerX, meter.Bottom + StudioTheme.S(2));

        Color statusColor = !Enabled ? StudioTheme.DimText : (hasError || speaking ? StudioTheme.CoralHover : StudioTheme.Green);
        TextRenderer.DrawText(g, statusText, StudioTheme.Small,
            new Rectangle(Width - StudioTheme.S(88), StudioTheme.S(34), StudioTheme.S(78), StudioTheme.S(22)),
            statusColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Enabled || e.Button != MouseButtons.Left) return;
        if (e.Y <= StudioTheme.S(34))
        {
            Focus();
            Capture = true;
            dragging = true;
            UpdateFromMouse(e.X);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging && Enabled) UpdateFromMouse(e.X);
        var slider = SliderTrackBounds;
        int knobX = slider.Left + (sensitivity - 1) * slider.Width / 99;
        bool hit = Enabled && Math.Abs(e.X - knobX) <= StudioTheme.S(9) && Math.Abs(e.Y - (slider.Top + slider.Height / 2)) <= StudioTheme.S(10);
        if (hit != overKnob) { overKnob = hit; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (overKnob) { overKnob = false; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        dragging = false;
        Capture = false;
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Enabled && (keyData == Keys.Left || keyData == Keys.Down || keyData == Keys.Right || keyData == Keys.Up))
        {
            Sensitivity += (keyData == Keys.Left || keyData == Keys.Down) ? -2 : 2;
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void UpdateFromMouse(int x)
    {
        var slider = SliderTrackBounds;
        double ratio = (double)(x - slider.Left) / Math.Max(1, slider.Width);
        Sensitivity = 1 + (int)Math.Round(Math.Max(0.0, Math.Min(1.0, ratio)) * 99.0);
    }
}

internal sealed class SettingsDialog : Form
{
    private const string StartupUnavailable = "无法读取开机自动启动状态，请检查当前用户的注册表权限。";
    private readonly StudioSelect stream = new StudioSelect("推流输出") { Placeholder = "暂无可用音频设备" };
    private readonly StudioSelect monitor = new StudioSelect("本地监听") { Placeholder = "暂无可用音频设备" };
    private readonly StudioSelect speechAction = new StudioSelect("人声触发动作");
    private readonly StudioSelect speechMic = new StudioSelect("监听麦克风") { Placeholder = "暂无可用麦克风" };
    private readonly SpeechSensitivityMeter speechMeter;
    private readonly HotkeyRecorderBox recorder;
    private readonly ModernButton pause, resume, speechToggle, pin, startup, save, cancel;
    private readonly Label feedback = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = StudioTheme.CoralHover,
        Font = StudioTheme.Small, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly Panel body = new Panel { Margin = Padding.Empty };
    private readonly List<Func<int, int, int>> rows = new List<Func<int, int, int>>();
    private readonly bool? initialStartup;
    private readonly Func<uint, uint, string> conflict;
    private readonly Func<SettingsDraft, Task> apply;
    private readonly Func<IMicrophoneMonitor> createMicMonitor;
    private IMicrophoneMonitor previewMic;
    private readonly Timer meterTimer = new Timer { Interval = 45 };
    private bool saving;

    internal SettingsDialog(AudioRouting routing, AppPreferences preferences, List<AudioDeviceChoice> devices, bool? startupEnabled,
        Action<bool> recordState, Func<uint, uint, string> conflict, Func<SettingsDraft, Task> apply,
        Action<IWin32Window> checkUpdate = null, List<AudioDeviceChoice> micDevices = null,
        Func<IMicrophoneMonitor> createMicMonitor = null)
    {
        this.conflict = conflict;
        this.apply = apply;
        this.createMicMonitor = createMicMonitor;
        initialStartup = startupEnabled;
        Text = "设置 · MusicCue";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        BackColor = StudioTheme.Card;
        ForeColor = StudioTheme.Text;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(StudioTheme.S(620), Math.Max(1, work.Width - StudioTheme.S(32))),
            Math.Min(StudioTheme.S(690), Math.Max(1, work.Height - StudioTheme.S(64))));
        StudioTheme.AttachDarkFrame(this);

        Section("外部播放器联动");
        pause = Toggle("播放时暂停外部播放器", "播放互斥音频时，自动暂停其他正在播放的音乐或媒体播放器（叠加音效不受影响）。", preferences.PauseExternalOnPlay);
        resume = Toggle("播放完毕恢复外部播放器", "音频播完或手动停止后，自动恢复刚才暂停的播放器。全部停止与全局急停不恢复。", preferences.ResumeExternalAfterPlay);
        pause.Click += (sender, e) => resume.Enabled = pause.ToggleOn && !saving;
        resume.Enabled = pause.ToggleOn;

        Section("人声自动避让");
        speechToggle = Toggle("说话时自动避让", "仅在播放本地音频时监听麦克风：识别到说话自动暂停或压低音量，停止说话后自动恢复。", preferences.SpeechDetectionEnabled);
        speechAction.Items.Add("暂停播放：停止说话后继续");
        speechAction.Items.Add("压低音量：降为 20% 背景音");
        speechAction.SelectedIndex = preferences.SpeechAction == SpeechAction.Duck ? 1 : 0;
        var mics = micDevices ?? new List<AudioDeviceChoice> { new AudioDeviceChoice("", "Windows 默认麦克风") };
        AddChoices(speechMic, mics, preferences.SpeechMicDevice, "未连接的麦克风");
        var speechOptions = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        speechOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        speechOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        speechOptions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        speechOptions.Controls.Add(CueEditor.Group("避让方式", speechAction, StudioTheme.Insets(0, 0, 6, 0)), 0, 0);
        speechOptions.Controls.Add(CueEditor.Group("监听麦克风", speechMic, StudioTheme.Insets(6, 0, 0, 0)), 1, 0);
        AddRow(speechOptions, StudioTheme.S(20) + StudioTheme.S(StudioTheme.InputHeight), 4);

        speechMeter = new SpeechSensitivityMeter(preferences.SpeechSensitivity);
        AddRow(speechMeter, StudioTheme.S(62), 3);
        AddText("建议佩戴耳机使用，避免音箱外放声音回传麦克风造成误触发。未播放音频时不占用麦克风。", StudioTheme.Small, StudioTheme.Muted, 3);

        speechToggle.Click += (sender, e) => {
            UpdateSpeechControlsEnabled();
            SyncPreviewMonitor();
        };
        speechMic.SelectedIndexChanged += (sender, e) => SyncPreviewMonitor();
        speechMeter.ValueChanged += (sender, e) => {
            if (previewMic != null) previewMic.Configure(DeviceId(speechMic), speechMeter.Sensitivity);
            RefreshMeterUi();
        };
        UpdateSpeechControlsEnabled();

        Section("本地音频输出");
        AddChoices(stream, devices, routing.StreamDevice, "未连接的设备");
        AddChoices(monitor, devices, routing.MonitorDevice, "未连接的设备");
        var outputs = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        outputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        outputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        outputs.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        outputs.Controls.Add(CueEditor.Group("推流输出", stream, StudioTheme.Insets(0, 0, 6, 0)), 0, 0);
        outputs.Controls.Add(CueEditor.Group("本地监听", monitor, StudioTheme.Insets(6, 0, 0, 0)), 1, 0);
        AddRow(outputs, StudioTheme.S(20) + StudioTheme.S(StudioTheme.InputHeight), 4);
        AddText("两项均选“不使用此路”时使用 Windows 默认输出。变更设备会在保存时停止当前播放并立即生效。", StudioTheme.Small, StudioTheme.Muted, 3);

        Section("全局急停热键");
        recorder = new HotkeyRecorderBox(preferences.PanicModifiers, preferences.PanicKey);
        var clear = new ModernButton("", StudioGlyph.Clear, "清空全局急停热键");
        clear.Click += (sender, e) => { recorder.EndRecording(); recorder.Assign(0, 0); ShowFeedback(null); };
        recorder.ValueChanged += (sender, e) => ShowFeedback(conflict(recorder.Modifiers, recorder.Key));
        recorder.CaptureRejected += ShowFeedback;
        recorder.RecordingChanged += (sender, e) => {
            recordState(recorder.Recording);
            ShowFeedback(recorder.Recording ? null : conflict(recorder.Modifiers, recorder.Key));
        };
        AddRow(CueEditor.Pair(recorder, clear, 42), StudioTheme.S(StudioTheme.InputHeight), 2);

        Section("常规与启动");
        pin = Toggle("置顶窗口", "保持主窗口始终位于其他窗口上方。", preferences.TopMost);
        startup = Toggle("开机自动启动", startupEnabled.HasValue ? "登录 Windows 后自动启动 MusicCue Live 并隐藏至托盘。" : StartupUnavailable, startupEnabled.GetValueOrDefault());
        startup.Enabled = startupEnabled.HasValue;
        ShowFeedback(null);

        Section("软件更新");
        var version = new Panel();
        var versionText = new Label { Text = "MusicCue Live v" + AppVersion.Display, Dock = DockStyle.Fill,
            ForeColor = StudioTheme.Text, Font = StudioTheme.Body, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        var update = new ModernButton("检查更新…", StudioGlyph.None) { Width = StudioTheme.S(122), Dock = DockStyle.Right };
        update.Click += (sender, e) => {
            recorder.EndRecording();
            if (checkUpdate != null) checkUpdate(this);
            else using (var dialog = new UpdateDialog()) dialog.ShowDialog(this);
        };
        version.Controls.Add(versionText);
        version.Controls.Add(update);
        AddRow(version, StudioTheme.S(StudioTheme.InputHeight), 7);

        var scroll = new DarkScrollPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = StudioTheme.Card };
        scroll.Mount(body, ArrangeBody);
        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = StudioTheme.Insets(24, 14, 24, 13) };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(CueEditor.FooterHeight)));
        frame.Controls.Add(CueEditor.CreateHeader("设置", "外部播放联动、音频输出、急停热键与常规偏好"), 0, 0);
        frame.Controls.Add(scroll, 0, 1);
        cancel = new ModernButton("取消", StudioGlyph.None) { Width = StudioTheme.S(85), Ghost = true, DialogResult = DialogResult.Cancel };
        save = new ModernButton("保存", StudioGlyph.None) { Width = StudioTheme.S(112), Primary = true };
        save.Click += async (sender, e) => await SaveSettings();
        frame.Controls.Add(CueEditor.CreateFooter(cancel, save, feedback), 0, 2);
        Controls.Add(frame);
        AcceptButton = save;
        CancelButton = cancel;
        meterTimer.Tick += (sender, e) => RefreshMeterUi();
        Shown += (sender, e) => SyncPreviewMonitor();
        VisibleChanged += (sender, e) => { if (Visible) SyncPreviewMonitor(); };
        FormClosing += (sender, e) => {
            if (saving && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
            recorder.EndRecording();
            StopPreviewMonitor();
        };
        Disposed += (sender, e) => {
            meterTimer.Dispose();
            StopPreviewMonitor();
        };
    }

    private void UpdateSpeechControlsEnabled()
    {
        bool active = speechToggle.ToggleOn && !saving;
        speechAction.Enabled = active;
        speechMic.Enabled = active;
        speechMeter.Enabled = active;
        if (!speechToggle.ToggleOn)
            speechMeter.SetMeterState(false, 0, 0, false, null);
    }

    private void SyncPreviewMonitor()
    {
        if (!Visible || IsDisposed) return;
        if (!speechToggle.ToggleOn || createMicMonitor == null)
        {
            StopPreviewMonitor();
            RefreshMeterUi();
            return;
        }
        if (previewMic == null)
        {
            previewMic = createMicMonitor();
            previewMic.StateChanged += OnPreviewMicStateChanged;
        }
        previewMic.Configure(DeviceId(speechMic), speechMeter.Sensitivity);
        previewMic.SetActive(true);
        meterTimer.Start();
        RefreshMeterUi();
    }

    private void OnPreviewMicStateChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke((MethodInvoker)RefreshMeterUi); }
        catch (InvalidOperationException) { }
    }

    private void RefreshMeterUi()
    {
        if (IsDisposed) return;
        if (!speechToggle.ToggleOn)
        {
            speechMeter.SetMeterState(false, 0, 0, false, null);
            return;
        }
        if (previewMic == null)
        {
            speechMeter.SetMeterState(true, 0, 0, false, null);
            return;
        }
        speechMeter.SetMeterState(true, previewMic.LevelPercent, previewMic.ThresholdPercent, previewMic.IsSpeaking, previewMic.ErrorMessage);
    }

    private void StopPreviewMonitor()
    {
        meterTimer.Stop();
        if (previewMic != null)
        {
            previewMic.StateChanged -= OnPreviewMicStateChanged;
            previewMic.Dispose();
            previewMic = null;
        }
    }

    private int ArrangeBody(int width)
    {
        int y = StudioTheme.S(4);
        body.SuspendLayout();
        try { foreach (var position in rows) y = position(width, y); }
        finally { body.ResumeLayout(); }
        return y;
    }

    private void AddRow(Control control, int height, int gap)
    {
        body.Controls.Add(control);
        rows.Add((width, y) => {
            control.SetBounds(0, y, width, height);
            return y + height + StudioTheme.S(gap);
        });
    }

    private void Section(string title)
    {
        var heading = new Label { Text = title, Font = StudioTheme.Strong, ForeColor = StudioTheme.Text,
            TextAlign = ContentAlignment.MiddleLeft };
        heading.Paint += (sender, e) => e.Graphics.DrawLine(StudioTheme.Pen(StudioTheme.Border), 0, 0, heading.Width, 0);
        AddRow(heading, StudioTheme.S(29), 1);
    }

    private void AddText(string text, Font font, Color color, int gap)
    {
        var label = new Label { Text = text, Font = font, ForeColor = color, UseMnemonic = false };
        body.Controls.Add(label);
        rows.Add((width, y) => {
            int height = label.GetPreferredSize(new Size(width, 0)).Height;
            label.SetBounds(0, y, width, height);
            return y + height + StudioTheme.S(gap);
        });
    }

    private ModernButton Toggle(string title, string subtitle, bool value)
    {
        var panel = new Panel { BackColor = StudioTheme.Surface };
        var text = new Label { Text = title, ForeColor = StudioTheme.Text, Font = StudioTheme.Strong, AutoEllipsis = true };
        var hint = new Label { Text = subtitle, ForeColor = StudioTheme.Muted, Font = StudioTheme.Small, UseMnemonic = false };
        var button = new ModernButton("", StudioGlyph.None, title) { Quiet = true, Toggle = true, ToggleOn = value,
            AccessibleRole = AccessibleRole.CheckButton, AccessibleDescription = subtitle, Size = StudioTheme.SizeAt(43, 34) };
        button.Click += (sender, e) => { button.ToggleOn = !button.ToggleOn; button.Invalidate(); };
        button.EnabledChanged += (sender, e) => {
            text.ForeColor = button.Enabled ? StudioTheme.Text : StudioTheme.Muted;
            hint.ForeColor = button.Enabled ? StudioTheme.Muted : StudioTheme.DimText;
        };
        panel.Controls.AddRange(new Control[] { text, hint, button });
        body.Controls.Add(panel);
        rows.Add((width, y) => {
            int left = StudioTheme.S(12), top = StudioTheme.S(6);
            int textWidth = Math.Max(1, width - button.Width - StudioTheme.S(31));
            int titleHeight = StudioTheme.S(20);
            int hintHeight = hint.GetPreferredSize(new Size(textWidth, 0)).Height;
            int height = Math.Max(StudioTheme.S(48), top + titleHeight + hintHeight + StudioTheme.S(6));
            panel.SetBounds(0, y, width, height);
            text.SetBounds(left, top, textWidth, titleHeight);
            hint.SetBounds(left, top + titleHeight, textWidth, hintHeight);
            button.Location = new Point(width - button.Width - StudioTheme.S(8), (height - button.Height) / 2);
            return y + height + StudioTheme.S(4);
        });
        return button;
    }

    private void ShowFeedback(string message)
    { feedback.Text = !string.IsNullOrEmpty(message) ? message : initialStartup.HasValue ? "" : StartupUnavailable; }

    private async Task SaveSettings()
    {
        if (saving) return;
        recorder.EndRecording();
        string error = conflict(recorder.Modifiers, recorder.Key);
        if (!string.IsNullOrEmpty(error)) { ShowFeedback(error); return; }
        var draft = new SettingsDraft {
            Routing = new AudioRouting { StreamDevice = DeviceId(stream), MonitorDevice = DeviceId(monitor) },
            PanicModifiers = recorder.Key == 0 ? 0 : recorder.Modifiers, PanicKey = recorder.Key,
            PauseExternalOnPlay = pause.ToggleOn, ResumeExternalAfterPlay = resume.ToggleOn, TopMost = pin.ToggleOn,
            SpeechDetectionEnabled = speechToggle.ToggleOn,
            SpeechAction = speechAction.SelectedIndex == 1 ? SpeechAction.Duck : SpeechAction.Pause,
            SpeechMicDevice = DeviceId(speechMic),
            SpeechSensitivity = speechMeter.Sensitivity,
            Startup = initialStartup.HasValue && initialStartup.Value != startup.ToggleOn ? (bool?)startup.ToggleOn : null
        };
        saving = true;
        body.Enabled = save.Enabled = cancel.Enabled = false;
        try { await apply(draft); }
        catch (CueException failure) { error = failure.Message; }
        catch (Exception) { error = "无法保存设置，请检查程序目录权限。"; }
        finally
        {
            saving = false;
            if (!IsDisposed)
            {
                body.Enabled = save.Enabled = cancel.Enabled = true;
                resume.Enabled = pause.ToggleOn;
                UpdateSpeechControlsEnabled();
            }
        }
        if (IsDisposed) return;
        if (string.IsNullOrEmpty(error)) DialogResult = DialogResult.OK;
        else ShowFeedback(error);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (recorder != null && recorder.Recording && recorder.CaptureChord(keyData)) return true;
        return base.ProcessCmdKey(ref message, keyData);
    }

    private static string DeviceId(StudioSelect select)
    {
        var choice = select.SelectedItem as AudioDeviceChoice;
        return choice == null ? "" : choice.Id;
    }

    private static void AddChoices(StudioSelect select, List<AudioDeviceChoice> devices, string selected, string missingLabel)
    {
        foreach (var device in devices) select.Items.Add(device);
        int index = devices.FindIndex(device => string.Equals(device.Id, selected ?? "", StringComparison.OrdinalIgnoreCase));
        if (index < 0 && !string.IsNullOrEmpty(selected))
        {
            index = select.Items.Count;
            select.Items.Add(new AudioDeviceChoice(selected, missingLabel));
        }
        select.SelectedIndex = select.Items.Count == 0 ? -1 : Math.Max(0, index);
    }
}
