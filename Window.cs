using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

internal static class Program
{
    private const string ActivationWindow = AppWindowMessages.WindowProperty;
    internal static readonly int ActivateInstanceMessage = RegisterWindowMessage("MusicCue.SingleInstance.Activate.v1");
    internal static readonly int ShutdownInstanceMessage = RegisterWindowMessage(AppWindowMessages.Shutdown);
    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr window, string name, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr window, string name);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window,
        int message, IntPtr wparam, IntPtr lparam, uint flags, uint timeout, out IntPtr result);
    [DllImport("shcore.dll")] private static extern int SetProcessDpiAwareness(int awareness);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

    internal static void EnableSystemDpi()
    {
        try
        {
            int result = SetProcessDpiAwareness(1);
            // The manifest locks the setting before Main; E_ACCESSDENIED means it is already set.
            if (result == 0 || result == unchecked((int)0x80070005)) return;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        SetProcessDPIAware();
    }

    [STAThread] private static void Main(string[] args)
    {
        EnableSystemDpi();
        bool tray = args.Any(arg => string.Equals(arg, "--tray", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));
        bool first;
        using (var single = new Mutex(true, @"Local\MusicCueDesktop-v2", out first))
        {
            if (!first)
            {
                if (!tray && !WakeExistingWindow()) MessageBox.Show("MusicCue 已在运行。请从系统托盘打开窗口。", "MusicCue");
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string dataDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
            RuntimeData.MigrateLegacyFiles(AppDomain.CurrentDomain.BaseDirectory, dataDirectory);
            using (var window = new CueWindow(dataDirectory, false))
            {
                if (!tray) Application.Run(window);
                else
                {
                    window.FormClosed += (sender, e) => Application.ExitThread();
                    window.StartInTray();
                    Application.Run();
                }
            }
        }
    }

    internal static void RegisterActivationWindow(IntPtr handle) { SetProp(handle, ActivationWindow, new IntPtr(1)); }
    internal static void RemoveActivationWindow(IntPtr handle) { RemoveProp(handle, ActivationWindow); }

    private static bool WakeExistingWindow()
    {
        if (ActivateInstanceMessage == 0) return false;
        var wait = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            IntPtr target = IntPtr.Zero;
            EnumWindows((window, data) => {
                if (GetProp(window, ActivationWindow) == IntPtr.Zero) return true;
                target = window;
                return false;
            }, IntPtr.Zero);
            if (target != IntPtr.Zero)
            {
                uint pid;
                GetWindowThreadProcessId(target, out pid);
                if (pid != 0) AllowSetForegroundWindow(pid);
                IntPtr result;
                if (SendMessageTimeout(target, ActivateInstanceMessage, IntPtr.Zero, IntPtr.Zero, 0x0002, 500, out result) != IntPtr.Zero &&
                    result == new IntPtr(1)) return true;
            }
            Thread.Sleep(75);
        } while (wait.ElapsedMilliseconds < 2000);
        return false;
    }
}

internal sealed partial class CueWindow : Form
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private const uint Alt = 1, Ctrl = 2, Shift = 4;
    private readonly CueStore store;
    private readonly Dictionary<int, Cue> bindings = new Dictionary<int, Cue>();
    private readonly HashSet<int> enabled = new HashSet<int>();
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 45 };
    private readonly LocalPlayer local = new LocalPlayer();
    private readonly System.Windows.Forms.Timer holdTimer = new System.Windows.Forms.Timer { Interval = 15 };
    private readonly Dictionary<int, PlaybackRequest> held = new Dictionary<int, PlaybackRequest>();
    private readonly string settingsDirectory;
    private AudioRouting routing;
    private SystemMedia external;
    private readonly Queue<PlaybackRequest> requests = new Queue<PlaybackRequest>();
    private readonly NotifyIcon trayIcon;
    private readonly ContextMenuStrip trayMenu;
    private event Action<Cue, CueException> PreviewFailed;
    private Session activeSession;
    private Cue activeCue;
    private EndWatch endWatch;
    private int nextId = 1;
    private bool busy, checkingEnd, exiting;
    private bool editing, configuringAudio, confirmingRemoval;
    private bool startupCompleted, shutdownPending;
    private PlaybackRequest applyingPlayback;

    private sealed class PlaybackRequest
    {
        internal Cue Cue;
        internal bool Toggle;
        internal bool Release;
        internal bool Cancelled;
        internal long HoldStartedAt;
        internal bool HoldReleased;
        internal Func<Task> Operation;
        internal TaskCompletionSource<bool> Completion;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    internal CueWindow(string directory, bool test)
    {
        store = new CueStore(directory);
        settingsDirectory = directory;
        preferences = AppPreferences.Load(directory);
        routing = AudioRouting.Load(directory);
        local.SetRouting(routing);
        disabledSettings = Path.Combine(directory, "MusicCue.disabled-shortcuts.txt");
        if (!test) LoadDisabled();
        BuildStudioUi();
        trayMenu = new StudioContextMenu(false);
        DarkScrollPanel.TrackMenu(trayMenu);
        DarkScrollPanel.TrackMenu(studioSettingsMenu);
        trayMenu.Items.Add("打开设置", null, (sender, args) => OpenSettings());
        trayMenu.Items.Add("停止播放", null, async (sender, args) => await HandleTrayAction(StopRequested));
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("退出 MusicCue", null, async (sender, args) => await Shutdown());
        foreach (var item in trayMenu.Items.OfType<ToolStripMenuItem>())
        {
            item.ForeColor = StudioTheme.Text;
            item.Padding = StudioTheme.Insets(10, 6, 14, 6);
        }
        trayIcon = new NotifyIcon { Icon = Brand.TrayIcon, Text = "MusicCue 直播片段快捷键", ContextMenuStrip = trayMenu, Visible = true };
        trayIcon.MouseClick += OnTrayMouseClick;
        trayIcon.MouseDoubleClick += (sender, args) => { if (args.Button == MouseButtons.Left) OpenSettings(); };

        timer.Tick += async (sender, args) => await Poll();
        holdTimer.Tick += (sender, args) => PollHoldKeys();
        local.Finished += failure =>
        {
            if (activeSession == null) activeCue = null;
            SetStatus(failure == null ? "片段播放完毕。" : failure.Message, failure != null);
        };
        local.PlaybackFailed += (cue, error) => { if (PreviewFailed != null) PreviewFailed(cue, error); };
        SetStatus("点「添加本地音频」或拖入 MP3 / WAV / M4A / FLAC 等音频。", false);
        ApplyPreferences();
        Shown += (sender, args) => CompleteStartup(test);
        FormClosing += (sender, args) =>
        {
            if (studioSettingsMenu.Visible) studioSettingsMenu.Close();
            SaveWindowPreferences();
            if (args.CloseReason != CloseReason.UserClosing || exiting) return;
            args.Cancel = true;
            Hide();
        };
        FormClosed += (sender, args) =>
        {
            trayIcon.Visible = false;
            trayIcon.Dispose();
            trayMenu.Dispose();
            studioSettingsMenu.Dispose();
            studioTimer.Dispose();
            dropLeaveTimer.Dispose();
            preferencesTimer.Dispose();
            tips.Dispose();
            if (IsHandleCreated) foreach (int id in enabled) UnregisterHotKey(Handle, id);
            enabled.Clear();
            UnregisterPanic();
            timer.Dispose();
            holdTimer.Dispose();
            local.Dispose();
        };
    }


    internal bool TrayVisible { get { return trayIcon.Visible; } }

    internal void StartInTray()
    {
        var handle = Handle;
        CompleteStartup(false);
    }

    private void CompleteStartup(bool test)
    {
        if (startupCompleted) return;
        startupCompleted = true;
        if (!test) RestoreBindings();
        saveWindowState = !test;
        RestorePanicRegistration();
    }

    private async Task Shutdown()
    {
        if (shutdownPending || exiting) return;
        shutdownPending = true;
        trayMenu.Enabled = false;
        local.Stop();
        CancelPendingStarts();
        await HandleTrayAction(() => SerializePlayback(StopAll));
        ExitApplication();
    }

    private void OnTrayMouseClick(object sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) OpenSettings();
    }

    internal void OpenSettings()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    internal void ExitApplication()
    {
        exiting = true;
        local.Stop();
        Close();
    }

    private async Task HandleTrayAction(Func<Task> action)
    {
        try { await action(); }
        catch (CueException e) { SetStatus(e.Message, true); }
        catch (Exception) { SetStatus("无法控制播放器，请检查播放器状态。", true); }
    }


    internal string StatusForTest { get { return status.Text; } }
    internal int BindingCount { get { return bindings.Count; } }
    internal int BindingViewCount { get { return rows.Count; } }
    internal string LocalFile { get { return local.FilePath; } }
    internal double LocalPosition { get { return local.Position; } }

    private void RestoreBindings()
    {
        int invalid = 0, conflicts = 0, missing = 0;
        try
        {
            foreach (var cue in store.Load())
            {
                try { Validate(cue, checkReserved: false, allowUnassigned: true); }
                catch (CueException) { invalid++; continue; }
                int id = AllocateId();
                if (cue.LocalFile != null && !File.Exists(cue.LocalFile)) missing++;
                else if (cue.Key != 0 && !IsUserDisabled(cue))
                {
                    if (!enabled.Any(other => SameKey(cue, bindings[other])) && Register(id, cue)) enabled.Add(id);
                    else conflicts++;
                }
                bindings.Add(id, cue);
            }
        }
        catch (Exception) { SetStatus("无法读取快捷键配置。请检查程序所在目录的设置文件。", true); }
        RefreshList(0);
        if (conflicts + invalid + missing > 0)
            SetStatus("有绑定未能启用，请检查列表。快捷键冲突 " + conflicts + " · 文件缺失 " + missing + " · 无效配置 " + invalid, true);
        else if (bindings.Count > 0) SetStatus("已启用 " + enabled.Count + " 条快捷键。", false);
    }

    private bool CanDropAudio { get { return Enabled && !exiting && !recording && !editing && !configuringAudio && !confirmingRemoval && !changingPanic; } }

    private void OnAudioDragEnter(object sender, DragEventArgs e)
    {
        bool allowed = CanDropAudio;
        e.Effect = AudioFileDrop.CopyEffect(e, allowed);
        SetDropHint(e.Effect == DragDropEffects.Copy);
        if (allowed && e.Effect == DragDropEffects.None && (e.AllowedEffect & DragDropEffects.Copy) != 0 &&
            e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop, false)) SetStatus(AudioFileDrop.Unsupported, true);
    }

    private void OnAudioDragLeave(object sender, EventArgs e)
    {
        // A new child target gets DragEnter shortly after the previous child gets DragLeave.
        if (dropHint.Visible) dropLeaveTimer.Start();
    }

    private void SetDropHint(bool visible)
    {
        dropLeaveTimer.Stop();
        dropHint.Visible = visible;
    }

    private void OnAudioDragDrop(object sender, DragEventArgs e)
    {
        SetDropHint(false);
        if (!CanDropAudio) return;
        string[] files = AudioFileDrop.AllSupported(e.Data);
        if (files.Length == 0) { SetStatus(AudioFileDrop.Unsupported, true); return; }
        var dropped = e.Data.GetData(DataFormats.FileDrop, false) as string[];
        int skipped = dropped == null ? 0 : dropped.Length - files.Length;
        // Let the shell finish the OLE drop before entering the modal message loop.
        BeginInvoke(new Action(async () => {
            if (!CanDropAudio) return;
            if (files.Length == 1) await HandleTrayAction(() => Edit(0, true, files[0]));
            else await HandleTrayAction(() => SerializePlayback(() => ImportAudioBatch(files, skipped)));
        }));
    }

    private Task ImportAudioBatch(string[] files, int skipped)
    {
        var added = new List<int>();
        var used = new HashSet<uint>(bindings.Values.Where(cue => cue.Modifiers == (Ctrl | Alt)).Select(cue => cue.Key));
        int unavailable = 0;
        uint next = 0;
        var keys = Enumerable.Range(112, 24).Concat(Enumerable.Range(96, 10)).Select(key => (uint)key).ToArray();
        try
        {
            foreach (string file in files)
            {
                int id = AllocateId();
                var cue = new Cue { LocalFile = file };
                while (next < keys.Length)
                {
                    uint key = keys[next++];
                    if (!used.Add(key) || IsPanicChord(Ctrl | Alt, key)) continue;
                    cue.Modifiers = Ctrl | Alt;
                    cue.Key = key;
                    if (IsUserDisabled(cue) || !Register(id, cue)) continue;
                    enabled.Add(id);
                    break;
                }
                if (!enabled.Contains(id)) { cue.Key = cue.Modifiers = 0; unavailable++; }
                bindings.Add(id, cue);
                added.Add(id);
            }
            Save(bindings.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList());
        }
        catch
        {
            foreach (int id in added)
            {
                if (enabled.Remove(id)) UnregisterHotKey(Handle, id);
                bindings.Remove(id);
            }
            throw;
        }
        RefreshList(0);
        SetStatus("已批量添加 " + added.Count + " 条本地音频。" + (unavailable == 0 ? "" : " " + unavailable + " 条待分配热键。") +
            (skipped == 0 ? "" : " 已跳过 " + skipped + " 个文件。"), false);
        return Task.FromResult(0);
    }

    private async Task Edit(int id, bool? sourceLocal, string initialFile = null)
    {
        if (editing || configuringAudio || confirmingRemoval || exiting) return;
        editing = true;
        try { await EditCore(id, sourceLocal, initialFile); }
        finally { editing = false; }
    }

    private async Task EditCore(int id, bool? sourceLocal, string initialFile)
    {
        Cue previous = id == 0 ? null : bindings[id];
        bool isLocal = sourceLocal ?? !string.IsNullOrEmpty(previous.LocalFile);
        var tracks = new List<TrackState>();
        string initialFeedback = null;
        if (!isLocal)
        {
            var scan = await ScanExternalPlayers();
            tracks = scan.Tracks;
            if (tracks.Count == 0) initialFeedback = scan.Feedback;
        }
        if (IsDisposed || exiting) return;
        using (var dialog = new CueEditor(previous, isLocal, tracks, SuggestedKey(), initialFile))
        {
            dialog.Submit = draft => Commit(draft, id);
            dialog.Preview = Preview;
            dialog.StopPreview = StopPreview;
            dialog.IsPreviewPlaying = IsPlayingCue;
            dialog.ScanPlayers = ScanExternalPlayers;
            dialog.RecordState = SuspendHotkeysForRecording;
            dialog.CheckConflict = (mods, key) => CheckShortcut(id, mods, key);
            if (initialFeedback != null) dialog.Shown += (sender, e) => dialog.ShowFeedback(initialFeedback);
            PreviewFailed += dialog.ShowPreviewFailure;
            try { dialog.ShowDialog(this); }
            finally
            {
                PreviewFailed -= dialog.ShowPreviewFailure;
                SuspendHotkeysForRecording(false);
            }
        }
    }

    private uint SuggestedKey()
    {
        foreach (uint key in new uint[] {119, 120, 121, 122, 123, 117, 118, 112, 113, 114, 115, 116})
            if (!bindings.Values.Any(cue => cue.Key == key && cue.Modifiers == (Ctrl | Alt))) return key;
        return 119;
    }

    internal async Task<int> Commit(Cue draft, int id)
    {
        int result = 0;
        await SerializePlayback(async () => { result = await CommitCore(draft, id); });
        return result;
    }

    private async Task<int> CommitCore(Cue draft, int id)
    {
        Validate(draft);
        if (IsPanicChord(draft.Modifiers, draft.Key)) throw new CueException("此快捷键已用于全局急停。");
        if (bindings.Any(pair => pair.Key != id && SameKey(pair.Value, draft)))
            throw new CueException("这组快捷键已绑定其他歌曲，请换一组。 ");
        Cue previous = id == 0 ? null : bindings[id];
        int registrationId = id == 0 ? AllocateId() : id;
        bool wasEnabled = enabled.Contains(registrationId);
        bool keyChanged = previous != null && !SameKey(previous, draft);
        // Editing other fields keeps a manually disabled binding disabled. Choosing a new chord enables it.
        bool shouldEnable = previous == null || keyChanged || !IsUserDisabled(previous);
        string oldKey = previous == null ? null : Shortcut(previous);
        string newKey = Shortcut(draft);
        if (previous != null) await StopBindingPlayback(id, previous);

        bool registrationChanged = wasEnabled != shouldEnable || (wasEnabled && keyChanged);
        if (registrationChanged && wasEnabled)
        {
            UnregisterHotKey(Handle, registrationId);
            enabled.Remove(registrationId);
        }
        bindings[registrationId] = draft;
        bool newRegistered = false, savedDisabled = false;
        var removed = new List<string>(2);
        try
        {
            if (registrationChanged && shouldEnable)
            {
                if (!Register(registrationId, draft))
                    throw new CueException(newKey + " 已被占用或无法注册，请换一组。");
                newRegistered = true;
                enabled.Add(registrationId);
            }
            if (shouldEnable)
            {
                if (disabledShortcuts.Remove(newKey)) removed.Add(newKey);
                if (oldKey != null && !bindings.Any(pair => pair.Key != registrationId && SameKey(pair.Value, previous)) &&
                    disabledShortcuts.Remove(oldKey)) removed.Add(oldKey);
                if (removed.Count != 0) { SaveDisabled(); savedDisabled = true; }
            }
            Save(bindings.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList());
        }
        catch
        {
            if (newRegistered)
            {
                UnregisterHotKey(Handle, registrationId);
                enabled.Remove(registrationId);
            }
            if (previous == null) bindings.Remove(registrationId);
            else bindings[registrationId] = previous;
            bool rollbackFailed = registrationChanged && wasEnabled && !Register(registrationId, previous);
            if (registrationChanged && wasEnabled && !rollbackFailed) enabled.Add(registrationId);
            foreach (string key in removed) disabledShortcuts.Add(key);
            if (savedDisabled) SaveDisabled();
            if (rollbackFailed)
            {
                RefreshList(registrationId);
                throw new CueException("新快捷键保存失败，旧快捷键也已被占用。原绑定已保留，请重新启用或更换快捷键。");
            }
            throw;
        }
        RefreshList(registrationId);
        SetStatus(shouldEnable ? "已启用 " + newKey + "  ·  " + SongName(draft) : "已更新  " + SongName(draft) + "  ·  快捷键仍停用", false);
        return registrationId;
    }

    internal Task RemoveBinding(int id) { return SerializePlayback(() => RemoveBindingCore(id)); }

    private async Task ConfirmRemoveBinding(int id)
    {
        Cue cue;
        if (confirmingRemoval || !bindings.TryGetValue(id, out cue)) return;
        confirmingRemoval = true;
        try
        {
            using (var dialog = new RemoveCueDialog(cue, IsPlayingCue(cue)))
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await RemoveBinding(id);
        }
        finally { confirmingRemoval = false; }
    }

    private async Task RemoveBindingCore(int id)
    {
        Cue cue;
        if (!bindings.TryGetValue(id, out cue)) return;
        await StopBindingPlayback(id, cue);
        string chord = Shortcut(cue);
        bool wasDisabled = !bindings.Any(pair => pair.Key != id && SameKey(pair.Value, cue)) && disabledShortcuts.Remove(chord);
        if (wasDisabled)
        {
            try { SaveDisabled(); }
            catch { disabledShortcuts.Add(chord); throw; }
        }
        try { Save(bindings.Where(pair => pair.Key != id).OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList()); }
        catch { if (wasDisabled) { disabledShortcuts.Add(chord); SaveDisabled(); } throw; }
        if (enabled.Remove(id)) UnregisterHotKey(Handle, id);
        bindings.Remove(id);
        RefreshList(0);
        SetStatus("已移除所选快捷键。", false);
    }

    private void Save(List<Cue> entries)
    {
        try { store.Save(entries); }
        catch (Exception) { throw new CueException("无法保存配置，请把程序放在可写文件夹中。"); }
    }

    private int AllocateId()
    {
        for (int attempt = 0; attempt < PanicHotkeyId - 1; attempt++)
        {
            int id = nextId++;
            if (nextId >= PanicHotkeyId) nextId = 1;
            if (!bindings.ContainsKey(id)) return id;
        }
        throw new CueException("快捷键数量已达上限。");
    }

    private bool Register(int id, Cue cue)
    { return !IsReservedHotkey(cue.Modifiers, cue.Key) && RegisterHotKey(Handle, id, cue.Modifiers | NoRepeat, cue.Key); }
    private static bool SameKey(Cue a, Cue b) { return a.Key == b.Key && a.Modifiers == b.Modifiers; }


    internal static string SongName(Cue cue)
    {
        if (!string.IsNullOrWhiteSpace(cue.Name)) return cue.Name.Trim();
        if (cue.LocalFile == null) return cue.Track.SongLabel;
        string stem = Path.GetFileNameWithoutExtension(cue.LocalFile);
        return string.IsNullOrWhiteSpace(stem) ? Path.GetFileName(cue.LocalFile) : stem;
    }

    internal static void Validate(Cue cue, bool checkReserved = true, bool allowUnassigned = false)
    {
        if (cue == null) throw new CueException("这条设置无效，请重新添加。");
        if (cue.LocalFile != null)
        {
            if (!Path.IsPathRooted(cue.LocalFile) || !LocalPlayer.Supports(cue.LocalFile)) throw new CueException(AudioFileDrop.Unsupported);
        }
        else if (cue.Track == null || string.IsNullOrWhiteSpace(cue.Track.App) || string.IsNullOrWhiteSpace(cue.Track.Title))
            throw new CueException("请选择要绑定的播放器歌曲。");
        if (cue.FollowPlayerPosition && (cue.LocalFile != null || cue.StartMilliseconds != 0 || cue.StopMilliseconds.HasValue))
            throw new CueException("直接播放跟随播放器进度，不能设置起止时间。");
        if (cue.LocalFile == null && cue.Track.SessionOnly && !cue.FollowPlayerPosition)
            throw new CueException("未读取到歌曲信息，请选择「直接播放」。");
        if (!Enum.IsDefined(typeof(CueTrigger), cue.Trigger) || cue.VolumePercent < 0 || cue.VolumePercent > 150 ||
            !ValidFade(cue.FadeInMs) || !ValidFade(cue.FadeOutMs)) throw new CueException("请检查触发模式、音量和淡入淡出设置。");
        if (cue.FollowPlayerPosition && cue.Trigger == CueTrigger.Retrigger) throw new CueException("连按重播需要播放器支持跳转。请选切换播停或按住播放。");
        if (cue.StartMilliseconds < 0 || cue.StartMilliseconds >= 86400000 || cue.StopMilliseconds > 86400000 || cue.StopMilliseconds <= cue.StartMilliseconds)
            throw new CueException("结束点须晚于起点，时间须在 24 小时内。");
        if (allowUnassigned && cue.LocalFile != null && cue.Key == 0 && cue.Modifiers == 0) return;
        if (cue.Modifiers < 1 || cue.Modifiers > 7 || KeyText(cue.Key) == "")
            throw new CueException("请选择至少一个修饰键和一个主键。");
        if (checkReserved && IsReservedHotkey(cue.Modifiers, cue.Key)) throw new CueException("Alt+F4 由 Windows 用于关闭窗口，请换用其他组合键。");
    }

    private static bool ValidFade(int ms) { return ms == 0 || (ms >= 50 && ms <= 300); }

    internal static string KeyText(uint key)
    {
        if (key >= 112 && key <= 135) return "F" + (key - 111);
        if (key >= 96 && key <= 105) return "Num" + (key - 96);
        switch ((Keys)key)
        {
            case Keys.Add: return "Num+";
            case Keys.Subtract: return "Num-";
            case Keys.Multiply: return "Num*";
            case Keys.Divide: return "Num/";
            case Keys.Decimal: return "Num.";
        }
        if ((key >= 'A' && key <= 'Z') || (key >= '0' && key <= '9')) return ((char)key).ToString();
        return "";
    }

    internal static bool IsReservedHotkey(uint modifiers, uint key) { return (modifiers & Alt) != 0 && key == (uint)Keys.F4; }

    internal static string[] ShortcutKeys(Cue cue)
    {
        if (cue.Key == 0) return new[] { "未分配" };
        var keys = new List<string>(4);
        if ((cue.Modifiers & Ctrl) != 0) keys.Add("Ctrl");
        if ((cue.Modifiers & Alt) != 0) keys.Add("Alt");
        if ((cue.Modifiers & Shift) != 0) keys.Add("Shift");
        keys.Add(KeyText(cue.Key));
        return keys.ToArray();
    }

    internal static string Shortcut(Cue cue) { return string.Join("+", ShortcutKeys(cue)); }

    protected override void WndProc(ref Message message)
    {
        if (Program.ShutdownInstanceMessage != 0 && message.Msg == Program.ShutdownInstanceMessage && startupCompleted && !exiting)
        {
            BeginInvoke(new Action(async () => await Shutdown()));
            message.Result = new IntPtr(1);
            return;
        }
        if (Program.ActivateInstanceMessage != 0 && message.Msg == Program.ActivateInstanceMessage && !exiting)
        {
            OpenSettings();
            var front = OwnedForms.LastOrDefault(form => form.Visible && form.Enabled);
            Program.SetForegroundWindow(front == null ? Handle : front.Handle);
            message.Result = new IntPtr(1);
            return;
        }
        Cue cue;
        if (!recording && panicRegistered && message.Msg == HotkeyMessage && message.WParam.ToInt32() == PanicHotkeyId)
        {
            long chord = message.LParam.ToInt64();
            if (chord == 0 || (((chord >> 16) & 0xffff) == preferences.PanicKey && (chord & (Alt | Ctrl | Shift)) == preferences.PanicModifiers))
                StopFromAction();
            return;
        }
        if (!recording && message.Msg == HotkeyMessage && enabled.Contains(message.WParam.ToInt32()) && bindings.TryGetValue(message.WParam.ToInt32(), out cue))
        {
            int id = message.WParam.ToInt32();
            long chord = message.LParam.ToInt64();
            if (chord != 0 && (((chord >> 16) & 0xffff) != cue.Key || (chord & (Alt | Ctrl | Shift)) != cue.Modifiers)) return;
            if (cue.Trigger == CueTrigger.Hold)
            {
                if (held.ContainsKey(id)) return;
                var request = new PlaybackRequest { Cue = cue, HoldReleased = !ChordDown(cue) };
                held.Add(id, request);
                holdTimer.Start();
                requests.Enqueue(request);
                DrainPlaybackRequests();
            }
            else QueuePlayback(cue, cue.Trigger == CueTrigger.Toggle);
            return;
        }
        base.WndProc(ref message);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Program.RegisterActivationWindow(Handle);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (IsHandleCreated) Program.RemoveActivationWindow(Handle);
        base.OnHandleDestroyed(e);
    }

    private static bool ChordDown(Cue cue) { return HoldChord.Matches(cue, key => (GetAsyncKeyState(key) & 0x8000) != 0); }

    private void PollHoldKeys()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var pair in held.ToArray())
        {
            var request = pair.Value;
            if (!request.HoldReleased && !ChordDown(request.Cue)) request.HoldReleased = true;
            if (!request.HoldReleased || request.HoldStartedAt == 0) continue;
            // Give the first WASAPI block a chance to render even when the chord was already released.
            long minimum = request.Cue.LocalFile == null ? 0 : System.Diagnostics.Stopwatch.Frequency * 65 / 1000;
            if (now - request.HoldStartedAt >= minimum) ReleaseHeld(pair.Key);
        }
        if (held.Count == 0) holdTimer.Stop();
    }

    private void ReleaseHeld(int id)
    {
        PlaybackRequest request;
        if (!held.TryGetValue(id, out request)) return;
        held.Remove(id);
        if (request.HoldStartedAt == 0) request.Cancelled = true;
        requests.Enqueue(new PlaybackRequest { Cue = request.Cue, Release = true });
        DrainPlaybackRequests();
    }

    private async Task StopBindingPlayback(int id, Cue cue)
    {
        held.Remove(id);
        if (held.Count == 0) holdTimer.Stop();
        try
        {
            if (cue.LocalFile != null) local.Release(cue);
            if (activeSession != null && activeCue != null && SameKey(activeCue, cue)) await StopExternal();
        }
        finally
        {
            foreach (var request in requests)
                if (ReferenceEquals(request.Cue, cue)) request.Cancelled = true;
            held.Remove(id);
            if (held.Count == 0) holdTimer.Stop();
        }
    }

    private void StopCue(Cue cue)
    {
        requests.Enqueue(new PlaybackRequest { Cue = cue, Release = true });
        DrainPlaybackRequests();
    }

    private Task Preview(Cue cue)
    {
        Validate(cue);
        cue.Key = uint.MaxValue;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.Enqueue(new PlaybackRequest { Cue = cue, Completion = completion });
        DrainPlaybackRequests();
        return completion.Task;
    }

    private void StopPreview(Cue cue)
    {
        if (cue.Key != uint.MaxValue) return; // Validation failed before the cue entered the queue.
        foreach (var request in requests)
            if (ReferenceEquals(cue, request.Cue) && !request.Release) request.Cancelled = true;
        StopCue(cue);
    }

    private async Task<SystemMedia> SystemPlayer()
    {
        if (external == null) external = new SystemMedia(await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask());
        return external;
    }

    private async Task<PlayerScanResult> ScanExternalPlayers()
    {
        SetStatus("正在读取播放器歌曲…", false);
        var scan = await ReadPlayerScan();
        if (scan.Tracks.Count > 0)
            SetStatus("已检测到 " + scan.Tracks.Count + " 个 Windows 媒体会话。", false);
        else
            SetStatus(scan.Error ? "Windows 媒体会话读取失败。" : "未检测到可列出的 Windows 媒体会话。", scan.Error);
        return scan;
    }

    private async Task<PlayerScanResult> ReadPlayerScan()
    {
        try
        {
            if (external != null)
            {
                var cached = await external.ReadTracks();
                if (cached.Count > 0) return new PlayerScanResult(cached, "已刷新播放器列表。");
            }
        }
        catch (Exception) { /* Retry with a fresh manager below. */ }

        var tracks = new List<TrackState>();
        bool scanFailed = false;
        try
        {
            external = new SystemMedia(await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask());
            tracks = await external.ReadTracks();
            if (tracks.Count > 0) return new PlayerScanResult(tracks, "已刷新播放器列表。");
        }
        catch (Exception) { scanFailed = true; }

        string[] activeApps = new string[0];
        try { activeApps = await Task.Run(() => DefaultOutputApplicationNames()); }
        catch (Exception) { /* The default audio endpoint can become unavailable during scanning. */ }
        return new PlayerScanResult(tracks, EmptyPlayerFeedback(activeApps, scanFailed), scanFailed);
    }

    private static string[] DefaultOutputApplicationNames()
    {
        uint processId;
        using (var process = System.Diagnostics.Process.GetCurrentProcess()) processId = (uint)process.Id;
        int failures;
        return CoreAudioProbe.ReadActive(out failures, defaultOnly: true, excludedProcess: processId)
            .Select(session => PlayerNames.Friendly(session.ProcessName))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string EmptyPlayerFeedback(string[] apps, bool scanFailed)
    {
        string activity = apps.Length == 0 ? "" : "检测到「" + string.Join("、", apps.Take(3)) + (apps.Length > 3 ? "等」" : "」") + "有活动音频。";
        if (scanFailed) return activity + "无法读取 Windows 媒体控制（SMTC），请稍后刷新。";
        if (apps.Length > 0)
            return activity + "当前未提供可读取的 Windows 媒体会话（SMTC），无法绑定。请在播放器设置中启用系统媒体控件（若有），或添加本地音频。";
        return "未检测到支持 Windows 媒体控制（SMTC）的播放器。请尝试用浏览器或 Spotify 播放后刷新，或添加本地音频。";
    }

    private void QueuePlayback(Cue cue, bool toggle = false)
    {
        requests.Enqueue(new PlaybackRequest { Cue = cue, Toggle = toggle });
        DrainPlaybackRequests();
    }

    private async void DrainPlaybackRequests()
    {
        if (busy || checkingEnd || requests.Count == 0 || exiting) return;
        busy = true;
        timer.Stop();
        try
        {
            while (requests.Count > 0 && !IsDisposed)
            {
                var request = requests.Dequeue();
                try
                {
                    if (request.Cancelled)
                    {
                        if (request.Completion != null) request.Completion.TrySetCanceled();
                        continue;
                    }
                    if (request.Operation != null) await request.Operation();
                    else if (request.Release) await ReleaseCue(request.Cue);
                    else
                    {
                        applyingPlayback = request;
                        try { await ApplyPlaybackRequest(request); }
                        finally
                        {
                            applyingPlayback = null;
                            request.HoldStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                        }
                    }
                    if (request.Completion != null) request.Completion.TrySetResult(true);
                }
                catch (Exception e)
                {
                    if (request.Completion != null) request.Completion.TrySetException(e);
                    else SetStatus(e is CueException ? e.Message : "播放失败，请检查音频文件或播放器状态。", true);
                }
            }
        }
        finally
        {
            busy = false;
            if (!IsDisposed && (endWatch != null || local.NeedsPolling)) timer.Start();
        }
    }

    private async Task ApplyPlaybackRequest(PlaybackRequest request)
    {
        var cue = request.Cue;
        if (cue.LocalFile != null)
        {
            if (request.Toggle && local.IsPlayingCue(cue))
            {
                await ReleaseCue(cue);
                return;
            }
            if (!cue.Overlay) await StopExternal();
            if (request.Cancelled) return;
            await local.Restart(cue);
            if (local.FilePath == null) return;
        }
        else
        {
            var media = await SystemPlayer();
            var target = await media.FindTrack(cue.Track);
            if (request.Cancelled) return;
            if (target == null)
            {
                // A direct toggle can stop its player after a track change, but starting still requires the bound song.
                if (request.Toggle && cue.FollowPlayerPosition && await media.PauseCurrentIfPlaying(cue.Track.App))
                {
                    if (activeSession != null && TrackIdentity.SameField(cue.Track.App, activeSession.SourceAppUserModelId)) ClearExternal();
                    SetStatus("已暂停播放器当前歌曲", false);
                    return;
                }
                throw new CueException("找不到已绑定的歌曲。请在播放器中打开「" + cue.Track.SongLabel + "」。");
            }
            bool sameTrack = activeSession != null && activeCue.Track.Matches(cue.Track) &&
                (!(activeCue.Track.SessionOnly || cue.Track.SessionOnly) || SameKey(activeCue, cue) || Equals(activeSession, target.Session));
            bool differentBinding = sameTrack && !SameKey(activeCue, cue);
            if (request.Toggle && !differentBinding && await SystemMedia.PauseIfPlaying(cue.Track, target.Session))
            {
                if (sameTrack) ClearExternal();
                SetStatus("已停止  " + SongName(cue), false);
                return;
            }
            if (!sameTrack) await StopExternal();
            if (request.Cancelled) return;
            var playback = await media.Restart(cue, target);
            activeSession = playback.Session;
            local.ReleaseAll();
            endWatch = playback.Watch;
            activeCue = cue;
        }
        SetStatus("正在播放  " + SongName(cue) + "  ·  " + (cue.FollowPlayerPosition ? "跟随播放器进度" : Cue.FormatTime(cue.StartMilliseconds)), false);
    }

    private async Task ReleaseCue(Cue cue)
    {
        if (cue.LocalFile != null)
        {
            if (!local.IsPlayingCue(cue)) return;
            local.Release(cue);
        }
        else
        {
            if (activeCue == null || !SameKey(activeCue, cue)) return;
            await StopExternal();
        }
        SetStatus("已停止  " + SongName(cue), false);
    }

    private void ClearExternal()
    {
        activeCue = null;
        activeSession = null;
        endWatch = null;
    }

    private async Task<bool> StopExternal()
    {
        if (activeSession == null) return false;
        bool paused = false;
        try { paused = await SystemMedia.PauseIfPlaying(activeCue.Track, activeSession); }
        catch (COMException) { /* The external session may have closed since the last trigger. */ }
        ClearExternal();
        return paused;
    }

    private Task StopRequested()
    {
        local.FadeStop(40);
        CancelPendingStarts();
        return SerializePlayback(StopAll);
    }

    private void CancelPendingStarts()
    {
        held.Clear();
        holdTimer.Stop();
        if (applyingPlayback != null) applyingPlayback.Cancelled = true;
        foreach (var request in requests)
            if (request.Cue != null && !request.Release) request.Cancelled = true;
    }

    private Task SerializePlayback(Func<Task> operation)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.Enqueue(new PlaybackRequest { Operation = operation, Completion = completion });
        DrainPlaybackRequests();
        return completion.Task;
    }

    private async Task StopAll()
    {
        await StopExternal();
        activeCue = null;
        timer.Stop();
        SetStatus("已停止。", false);
    }

    private async Task Poll()
    {
        if (busy || checkingEnd) return;
        checkingEnd = true;
        try
        {
            local.Poll();
            if (endWatch != null && await endWatch.CheckAndPause())
            {
                ClearExternal();
                SetStatus("已到片段结束点。", false);
            }
        }
        catch (CueException e) { ReportExternalFailure(e); }
        catch (Exception) { ReportExternalFailure(new CueException("无法继续读取播放器进度。")); }
        finally
        {
            checkingEnd = false;
            if (!IsDisposed)
            {
                if (endWatch == null && !local.NeedsPolling) timer.Stop();
                DrainPlaybackRequests();
            }
        }
    }

    private void ReportExternalFailure(CueException error)
    {
        var cue = activeCue;
        ClearExternal();
        if (cue != null && PreviewFailed != null) PreviewFailed(cue, error);
        SetStatus(error.Message, true);
    }

    private void SetStatus(string text, bool error)
    {
        if (IsDisposed) return;
        statusColor = error ? StudioTheme.CoralHover : StudioTheme.Text;
        status.ForeColor = StudioTheme.Blend(StudioTheme.Muted, statusColor, .26);
        lastFeedback = System.Diagnostics.Stopwatch.GetTimestamp();
        const string separator = "  ·  ";
        int timeOffset = text.StartsWith("正在播放  ", StringComparison.Ordinal) ? text.LastIndexOf(separator, StringComparison.Ordinal) : -1;
        long? displayTime = timeOffset < 0 ? null : Cue.ParseTime(text.Substring(timeOffset + separator.Length));
        status.Text = displayTime.HasValue ? text.Substring(0, timeOffset + separator.Length) + StudioTheme.DisplayTime(displayTime.Value) : text;
    }
}
