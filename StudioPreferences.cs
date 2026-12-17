using System;
using System.IO;
using System.Threading.Tasks;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class CueWindow
{
    private const int PanicHotkeyId = 0xBFFF;
    private readonly Timer preferencesTimer = new Timer { Interval = 360 };
    private AppPreferences preferences;
    private bool panicRegistered, saveWindowState, applyingSettings;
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
        if (!saveWindowState || applyingSettings) return;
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

    private Task SaveSettings(SettingsDraft draft)
    {
        return SerializePlayback(async () => {
            applyingSettings = true;
            try { await ApplySettings(draft); }
            finally { applyingSettings = false; }
        });
    }

    private async Task ApplySettings(SettingsDraft draft)
    {
        if (exiting || shutdownPending) throw new CueException("MusicCue Live 正在退出。");
        string conflict = PanicConflict(draft.PanicModifiers, draft.PanicKey);
        if (conflict.Length != 0) throw new CueException(conflict);

        var previous = preferences;
        var next = previous.Copy();
        next.PanicModifiers = draft.PanicModifiers;
        next.PanicKey = draft.PanicKey;
        next.PauseExternalOnPlay = draft.PauseExternalOnPlay;
        next.ResumeExternalAfterPlay = draft.ResumeExternalAfterPlay;
        next.SpeechDetectionEnabled = draft.SpeechDetectionEnabled;
        next.SpeechAction = Enum.IsDefined(typeof(SpeechAction), draft.SpeechAction) ? draft.SpeechAction : SpeechAction.Pause;
        next.SpeechMicDevice = draft.SpeechMicDevice ?? "";
        next.SpeechSensitivity = VoiceDetectorDsp.ClampSensitivity(draft.SpeechSensitivity);
        next.TopMost = draft.TopMost;
        bool panicChanged = previous.PanicKey != next.PanicKey || previous.PanicModifiers != next.PanicModifiers;
        bool wasRegistered = panicRegistered;
        bool routingChanged = !TrackIdentity.SameField(routing.StreamDevice, draft.Routing.StreamDevice) ||
                               !TrackIdentity.SameField(routing.MonitorDevice, draft.Routing.MonitorDevice);
        string routingFile = Path.Combine(settingsDirectory, AudioRouting.Configuration);
        string preferencesFile = Path.Combine(settingsDirectory, AppPreferences.FileName);
        byte[] oldRouting = null, oldPreferences = null;
        StartupRegistration.Entry oldStartup = null;
        bool routingWritten = false, preferencesWritten = false, startupWritten = false;
        Exception failure = null;
        try
        {
            oldPreferences = ReadSettingsFile(preferencesFile);
            if (routingChanged) oldRouting = ReadSettingsFile(routingFile);
            if (draft.Startup.HasValue) oldStartup = StartupRegistration.Capture();
            if (panicChanged)
            {
                UnregisterPanic();
                panicRegistered = next.PanicKey != 0 && RegisterHotKey(Handle, PanicHotkeyId, next.PanicModifiers | NoRepeat, next.PanicKey);
                if (next.PanicKey != 0 && !panicRegistered) throw new CueException("该快捷键已被 Windows 或其他程序占用。");
            }
            if (draft.Startup.HasValue && StartupRegistration.Targets(oldStartup.Command, Application.ExecutablePath) != draft.Startup.Value)
            {
                try { StartupRegistration.Set(Application.ExecutablePath, draft.Startup.Value, true); }
                catch (Exception error) { throw new CueException("无法更新开机自动启动，请检查注册表权限。", error); }
                startupWritten = true;
            }
            if (routingChanged)
            {
                draft.Routing.Save(settingsDirectory);
                routingWritten = true;
            }
            next.Save(settingsDirectory);
            preferencesWritten = true;
            if (routingChanged)
            {
                // Already in the playback queue. Re-enqueuing StopRequested here would deadlock.
                BeginStopRequested();
                await StopAll();
                local.SetRouting(draft.Routing);
            }
        }
        catch (Exception error) { failure = error; }
        if (failure != null)
        {
            bool rollbackFailed = false;
            if (preferencesWritten) rollbackFailed |= !TryRollback(() => RestoreSettingsFile(preferencesFile, oldPreferences));
            if (routingWritten) rollbackFailed |= !TryRollback(() => RestoreSettingsFile(routingFile, oldRouting));
            if (startupWritten) rollbackFailed |= !TryRollback(() => StartupRegistration.Restore(oldStartup));
            if (panicChanged)
            {
                UnregisterPanic();
                panicRegistered = wasRegistered && RegisterHotKey(Handle, PanicHotkeyId, previous.PanicModifiers | NoRepeat, previous.PanicKey);
                rollbackFailed |= wasRegistered && !panicRegistered;
                UpdatePanicButton();
            }
            string message = failure is CueException ? failure.Message : "无法保存设置，请检查程序目录权限。";
            if (rollbackFailed) message += "部分旧设置无法恢复，请检查权限或快捷键占用。";
            throw new CueException(message, failure);
        }

        if (routingChanged) routing = draft.Routing;
        preferences = next;
        TopMost = next.TopMost;
        if (!next.PauseExternalOnPlay || !next.ResumeExternalAfterPlay) DiscardSuspendedExternal();
        ResetReportedSpeechError();
        SyncSpeechMonitor(!next.SpeechDetectionEnabled);
        UpdatePanicButton();
        SetStatus("设置已保存。", false);
    }

    private static byte[] ReadSettingsFile(string path)
    { return File.Exists(path) ? File.ReadAllBytes(path) : null; }

    private static void RestoreSettingsFile(string path, byte[] bytes)
    {
        if (bytes == null) { File.Delete(path); return; }
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(pending, bytes);
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private static bool TryRollback(Action restore)
    {
        try { restore(); return true; }
        catch (Exception) { return false; }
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
        tips.SetToolTip(panicButton, "停止 MusicCue 的全部本地音频（" + detail + "）");
        panicButton.Invalidate();
    }
}
