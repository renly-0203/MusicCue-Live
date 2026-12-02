using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class CueWindow
{
    private const int PanicHotkeyId = 0xBFFF;
    private readonly Timer preferencesTimer = new Timer { Interval = 360 };
    private readonly AppPreferences preferences;
    private bool panicRegistered, changingPanic, saveWindowState;
    private ModernButton panicButton;

    private void ApplyPreferences()
    {
        TopMost = preferences.TopMost;
        var bounds = preferences.VisibleWindowBounds(MinimumSize);
        if (bounds.HasValue)
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds.Value;
        }
        preferencesTimer.Tick += (sender, e) => SaveWindowPreferences();
        Move += (sender, e) => QueueWindowPreferences();
        Resize += (sender, e) => QueueWindowPreferences();
        ResizeEnd += (sender, e) => { if (saveWindowState) SaveWindowPreferences(); };
    }

    private void QueueWindowPreferences()
    {
        if (!saveWindowState) return;
        preferencesTimer.Stop();
        preferencesTimer.Start();
    }

    private void SaveWindowPreferences()
    {
        preferencesTimer.Stop();
        if (!saveWindowState) return;
        preferences.TopMost = TopMost;
        Rectangle normal = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (normal.Width >= MinimumSize.Width && normal.Height >= MinimumSize.Height)
        {
            preferences.WindowX = normal.X;
            preferences.WindowY = normal.Y;
            preferences.WindowWidth = normal.Width;
            preferences.WindowHeight = normal.Height;
        }
        try { preferences.Save(settingsDirectory); }
        catch (Exception) { SetStatus("无法保存窗口偏好设置，请检查目录权限。", true); }
    }

    private bool IsPanicChord(uint modifiers, uint key)
    { return panicRegistered && preferences.PanicKey == key && preferences.PanicModifiers == modifiers; }

    private string PanicConflict(uint modifiers, uint key)
    {
        if (key == 0) return "";
        if (modifiers == 0 || modifiers > 7 || KeyText(key).Length == 0 || IsReservedHotkey(modifiers, key)) return "请选择可用的组合快捷键。";
        if (bindings.Values.Any(cue => cue.Key == key && cue.Modifiers == modifiers)) return "此快捷键已分配给声音绑定。";
        return "";
    }

    private void OpenPanicSettings()
    {
        if (changingPanic || editing || configuringAudio || confirmingRemoval || exiting) return;
        changingPanic = true;
        try
        {
            using (var dialog = new PanicHotkeyDialog(preferences, SuspendHotkeysForRecording, PanicConflict, SetPanicShortcut)) dialog.ShowDialog(this);
        }
        finally { changingPanic = false; SuspendHotkeysForRecording(false); }
    }

    private void SetPanicShortcut(uint modifiers, uint key)
    {
        string conflict = PanicConflict(modifiers, key);
        if (conflict.Length > 0) throw new CueException(conflict);
        uint priorKey = preferences.PanicKey;
        uint priorModifiers = preferences.PanicModifiers;
        UnregisterPanic();
        try
        {
            if (key != 0)
            {
                panicRegistered = RegisterHotKey(Handle, PanicHotkeyId, modifiers | NoRepeat, key);
                if (!panicRegistered) throw new CueException("该快捷键已被 Windows 或其他程序占用。");
            }
            preferences.PanicKey = key;
            preferences.PanicModifiers = key == 0 ? 0 : modifiers;
            preferences.Save(settingsDirectory);
        }
        catch (Exception error)
        {
            UnregisterPanic();
            preferences.PanicKey = priorKey;
            preferences.PanicModifiers = priorModifiers;
            RestorePanicRegistration();
            if (error is CueException) throw;
            throw new CueException("无法保存全局急停热键，请检查目录权限。", error);
        }
        UpdatePanicButton();
        SetStatus(panicRegistered ? "全局急停 " + PanicShortcutText() : "已关闭全局急停热键。", false);
    }

    private string PanicShortcutText()
    { return Shortcut(new Cue { Modifiers = preferences.PanicModifiers, Key = preferences.PanicKey }); }

    private void RestorePanicRegistration()
    {
        if (preferences.PanicKey != 0 && !panicRegistered && !recording)
        {
            panicRegistered = PanicConflict(preferences.PanicModifiers, preferences.PanicKey).Length == 0 &&
                RegisterHotKey(Handle, PanicHotkeyId, preferences.PanicModifiers | NoRepeat, preferences.PanicKey);
            if (!panicRegistered) SetStatus("无法注册全局急停，请在设置中选择其他热键。", true);
        }
        UpdatePanicButton();
    }

    private void UnregisterPanic()
    {
        if (panicRegistered && IsHandleCreated) UnregisterHotKey(Handle, PanicHotkeyId);
        panicRegistered = false;
    }

    private void UpdatePanicButton()
    {
        if (panicButton == null) return;
        string detail = panicRegistered ? "全局热键 " + PanicShortcutText() + "，窗口内 Esc" : "窗口内 Esc";
        panicButton.Hint = panicRegistered ? "全局" : "Esc";
        panicButton.AccessibleDescription = detail;
        tips.SetToolTip(panicButton, "停止 MusicCue 控制的全部播放（" + detail + "）");
        panicButton.Invalidate();
    }
}
