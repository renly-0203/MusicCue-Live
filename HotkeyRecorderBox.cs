using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class HotkeyRecorderBox : StudioFieldButton
{
    internal uint Modifiers { get; private set; }
    internal uint Key { get; private set; }
    internal bool Recording { get; private set; }
    internal event EventHandler RecordingChanged;
    internal event EventHandler ValueChanged;
    internal event Action<string> CaptureRejected;
    internal HotkeyRecorderBox(uint mods, uint key) : base("点击录制快捷键") { Assign(mods, key); }
    internal void Assign(uint mods, uint key)
    {
        Modifiers = mods; Key = key;
        AccessibleDescription = Key == 0 ? "未录入快捷键" : CueWindow.Shortcut(new Cue { Modifiers = Modifiers, Key = Key });
        Invalidate();
        if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
    }
    internal void BeginRecording() { Focus(); ChangeRecording(true); }
    internal void EndRecording() { ChangeRecording(false); }
    private void ChangeRecording(bool value)
    {
        if (Recording == value) return;
        Recording = value; Invalidate();
        if (RecordingChanged != null) RecordingChanged(this, EventArgs.Empty);
    }
    protected override void OnClick(EventArgs e) { base.OnClick(e); BeginRecording(); }
    protected override void OnLostFocus(EventArgs e) { EndRecording(); base.OnLostFocus(e); }
    internal bool CaptureChord(Keys value)
    {
        Keys code = value & Keys.KeyCode;
        if (code == Keys.Escape) { EndRecording(); return true; }
        if (code == Keys.Tab && (value & (Keys.Alt | Keys.Control)) == 0) { EndRecording(); return false; }
        uint mods = ((value & Keys.Alt) != 0 ? 1U : 0) | ((value & Keys.Control) != 0 ? 2U : 0) | ((value & Keys.Shift) != 0 ? 4U : 0);
        if (mods == 0 && (code == Keys.Back || code == Keys.Delete)) { Assign(0, 0); EndRecording(); return true; }
        if (code == Keys.ShiftKey || code == Keys.ControlKey || code == Keys.Menu) return true;
        if (CueWindow.IsReservedHotkey(mods, (uint)code)) Reject("Alt+F4 由 Windows 用于关闭窗口，请换用其他组合键。");
        else if (CueWindow.KeyText((uint)code).Length == 0) Reject("不支持这个主键，请使用字母、数字、小键盘或 F1–F24。");
        else if (mods == 0) Reject("请同时按住 Ctrl、Alt 或 Shift，再按主键。");
        else { Assign(mods, (uint)code); EndRecording(); }
        return true;
    }
    private void Reject(string message) { if (CaptureRejected != null) CaptureRejected(message); }
    protected override bool ProcessCmdKey(ref Message msg, Keys value)
    { return (Recording && CaptureChord(value)) || base.ProcessCmdKey(ref msg, value); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        PaintField(e.Graphics, Recording || Focused);
        if (Recording || Key == 0)
            TextRenderer.DrawText(e.Graphics, Recording ? "请按下组合键…" : "点击录制快捷键", StudioTheme.Body, new Rectangle(StudioTheme.S(12), 0, Math.Max(1, Width - StudioTheme.S(24)), Height), Recording ? StudioTheme.CoralHover : StudioTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        else KeyCaps.Draw(e.Graphics, CueWindow.ShortcutKeys(new Cue { Modifiers = Modifiers, Key = Key }), StudioTheme.S(12), (Height - StudioTheme.S(24)) / 2, StudioTheme.S(24), Width - StudioTheme.S(22));
    }
}
