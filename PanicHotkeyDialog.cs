using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class PanicHotkeyDialog : Form
{
    internal PanicHotkeyDialog(AppPreferences preferences, Action<bool> suspend, Func<uint, uint, string> conflict, Action<uint, uint> save)
    {
        Text = "全局急停热键 · MusicCue";
        Icon = Brand.AppIcon;
        Font = StudioTheme.Body;
        BackColor = StudioTheme.Card;
        ForeColor = StudioTheme.Text;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = StudioTheme.SizeAt(512, 224);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        StudioTheme.AttachDarkFrame(this);

        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = StudioTheme.Insets(24, 14, 24, 13) };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(59)));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, StudioTheme.S(CueEditor.FooterHeight)));
        frame.Controls.Add(CueEditor.CreateHeader("全局急停热键", "在后台停止 MusicCue 管理的播放。留空即关闭全局急停。"), 0, 0);
        var body = new Panel { Dock = DockStyle.Fill, Margin = StudioTheme.Insets(0, 10, 0, 0) };
        var recorder = new HotkeyRecorderBox(preferences.PanicModifiers, preferences.PanicKey);
        var clear = new ModernButton("", StudioGlyph.Clear, "清空全局急停热键");
        clear.Click += (s, e) => { recorder.EndRecording(); recorder.Assign(0, 0); };
        body.Controls.Add(CueEditor.Group("快捷键组合", CueEditor.Pair(recorder, clear, 42)));
        frame.Controls.Add(body, 0, 1);

        var feedback = new Label { Dock = DockStyle.Fill, ForeColor = StudioTheme.CoralHover, Font = StudioTheme.Small, TextAlign = ContentAlignment.MiddleLeft };
        var cancel = new ModernButton("取消", StudioGlyph.None) { Width = StudioTheme.S(85), Ghost = true, DialogResult = DialogResult.Cancel };
        var apply = new ModernButton("保存", StudioGlyph.None) { Width = StudioTheme.S(112), Primary = true };
        recorder.ValueChanged += (s, e) => feedback.Text = conflict(recorder.Modifiers, recorder.Key);
        recorder.CaptureRejected += message => feedback.Text = message;
        recorder.RecordingChanged += (s, e) => {
            suspend(recorder.Recording);
            feedback.Text = recorder.Recording ? "" : conflict(recorder.Modifiers, recorder.Key);
        };
        FormClosed += (s, e) => recorder.EndRecording();
        apply.Click += (s, e) => {
            recorder.EndRecording();
            try { save(recorder.Modifiers, recorder.Key); DialogResult = DialogResult.OK; }
            catch (CueException error) { feedback.Text = error.Message; }
        };
        frame.Controls.Add(CueEditor.CreateFooter(cancel, apply, feedback), 0, 2);
        Controls.Add(frame);
        AcceptButton = apply;
        CancelButton = cancel;
    }
}
