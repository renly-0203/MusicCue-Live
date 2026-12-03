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
    private readonly Func<AudioUrlImporter> createAudioImporter;
    private AudioRouting routing;
    private SystemMedia external;
    private readonly Queue<PlaybackRequest> requests = new Queue<PlaybackRequest>();
    private readonly NotifyIcon trayIcon;
    private readonly ContextMenuStrip trayMenu;
    private event Action<Cue, CueException> PreviewFailed;
    private readonly List<PausedExternalSession> suspendedExternal = new List<PausedExternalSession>();
    private readonly List<PausedExternalSession> rollbackExternal = new List<PausedExternalSession>();
    private int externalGeneration;
    private bool resumeQueued;
    private int nextId = 1;
    private bool busy, pollingAudio, exiting;
    private bool editing, confirmingRemoval;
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

    internal CueWindow(string directory, bool test) : this(directory, test, null) { }

    internal CueWindow(string directory, bool test, Func<AudioUrlImporter> createAudioImporter)
    {
        store = new CueStore(directory);
        settingsDirectory = directory;
        this.createAudioImporter = createAudioImporter;
        preferences = AppPreferences.Load(directory);
        routing = AudioRouting.Load(directory);
        local.SetRouting(routing);
        disabledSettings = Path.Combine(directory, "MusicCue.disabled-shortcuts.txt");
        if (!test) LoadDisabled();
        BuildStudioUi();
        trayMenu = new StudioContextMenu(false);
        DarkScrollPanel.TrackMenu(trayMenu);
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

        timer.Tick += (sender, args) => Poll();
        holdTimer.Tick += (sender, args) => PollHoldKeys();
        local.Finished += failure =>
        {
            SetStatus(failure == null ? "片段播放完毕。" : failure.Message, failure != null);
            ScheduleResumeIfIdle();
        };
        local.PlaybackFailed += (cue, error) => { if (PreviewFailed != null) PreviewFailed(cue, error); };
        SetStatus("点「添加本地音频」或拖入 MP3 / WAV / M4A / FLAC 等音频。", false);
        ApplyPreferences();
        Shown += (sender, args) => CompleteStartup(test);
        FormClosing += (sender, args) =>
        {
            SaveWindowPreferences();
            if (args.CloseReason != CloseReason.UserClosing || exiting)
            {
                DiscardSuspendedExternal();
                return;
            }
            args.Cancel = true;
            Hide();
        };
        FormClosed += (sender, args) =>
        {
            trayIcon.Visible = false;
            trayIcon.Dispose();
            trayMenu.Dispose();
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
        DiscardSuspendedExternal();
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
        DiscardSuspendedExternal();
        CancelPendingStarts();
        local.Stop();
        Close();
    }

    private async Task HandleTrayAction(Func<Task> action)
    {
        try { await action(); }
        catch (CueException e) { SetStatus(e.Message, true); }
        catch (Exception) { SetStatus("操作失败，请检查音频文件和设置。", true); }
    }


    internal string StatusForTest { get { return status.Text; } }
    internal int BindingCount { get { return bindings.Count; } }
    internal int BindingViewCount { get { return rows.Count; } }
    internal string LocalFile { get { return local.FilePath; } }
    internal double LocalPosition { get { return local.Position; } }

    private void RestoreBindings()
    {
        int invalid = 0, conflicts = 0, missing = 0, legacyExternal = 0;
        bool readFailed = false;
        try
        {
            foreach (var cue in store.Load())
            {
                if (cue != null && string.IsNullOrWhiteSpace(cue.LocalFile)) { legacyExternal++; continue; }
                try { Validate(cue, checkReserved: false, allowUnassigned: true); }
                catch (CueException) { invalid++; continue; }
                int id = AllocateId();
                if (!File.Exists(cue.LocalFile)) missing++;
                else if (cue.Key != 0 && !IsUserDisabled(cue))
                {
                    if (!enabled.Any(other => SameKey(cue, bindings[other])) && Register(id, cue)) enabled.Add(id);
                    else conflicts++;
                }
                bindings.Add(id, cue);
            }
        }
        catch (Exception) { readFailed = true; }
        RefreshList(0);
        if (readFailed) { SetStatus("无法读取快捷键配置。请检查程序所在目录的设置文件。", true); return; }
        string notice = legacyExternal > 0 ? "已跳过 " + legacyExternal + " 条旧版外部播放器绑定，请改用「添加本地音频」。" : "";
        bool hasIssues = conflicts + invalid + missing > 0;
        if (hasIssues)
            notice += (notice.Length > 0 ? "  " : "") + "有绑定未能启用。快捷键冲突 " + conflicts + " · 文件缺失 " + missing + " · 无效配置 " + invalid;
        if (notice.Length > 0) SetStatus(notice, hasIssues);
        else if (bindings.Count > 0) SetStatus("已启用 " + enabled.Count + " 条快捷键。", false);
    }

    private bool CanDropAudio { get { return Enabled && !exiting && !shutdownPending && !recording && !editing && !confirmingRemoval && !openingSettings && !importingUrl; } }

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
            if (files.Length == 1) await HandleTrayAction(() => Edit(0, files[0]));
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

    private Task Edit(int id, string initialFile = null)
    {
        ShowCueEditor(id, initialFile, null);
        return Task.CompletedTask;
    }

    private DialogResult ShowCueEditor(int id, string initialFile, AudioImportResult imported)
    {
        if (editing || confirmingRemoval || openingSettings || exiting || shutdownPending || IsDisposed || (importingUrl && imported == null))
            return DialogResult.Cancel;
        Cue previous = null;
        if (id != 0 && !bindings.TryGetValue(id, out previous)) return DialogResult.Cancel;
        editing = true;
        try
        {
            using (var dialog = new CueEditor(previous, SuggestedKey(), initialFile,
                imported == null ? null : imported.DisplayName, imported == null ? null : imported.Waveform))
            {
                dialog.Submit = draft => Commit(draft, id);
                dialog.Preview = Preview;
                dialog.StopPreview = StopPreview;
                dialog.IsPreviewPlaying = local.IsPlayingCue;
                dialog.RecordState = SuspendHotkeysForRecording;
                dialog.CheckConflict = (mods, key) => CheckShortcut(id, mods, key);
                PreviewFailed += dialog.ShowPreviewFailure;
                try { return dialog.ShowDialog(this); }
                finally
                {
                    PreviewFailed -= dialog.ShowPreviewFailure;
                    SuspendHotkeysForRecording(false);
                }
            }
        }
        finally { editing = false; }
    }

    private async Task ImportAudioUrl()
    {
        if (importingUrl || editing || openingSettings || confirmingRemoval || exiting || shutdownPending || IsDisposed) return;
        importingUrl = true;
        SetDropHint(false);
        try
        {
            AudioImportResult downloaded;
            using (var dialog = new AudioUrlImportDialog(settingsDirectory, createAudioImporter))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                downloaded = dialog.Result;
            }
            if (downloaded != null) await EditImportedAudio(downloaded);
        }
        finally { importingUrl = false; }
    }

    private async Task EditImportedAudio(AudioImportResult imported)
    {
        bool saved = false;
        Task cleanup = Task.CompletedTask;
        try { saved = ShowCueEditor(0, imported.FilePath, imported) == DialogResult.OK; }
        finally
        {
            if (!saved)
            {
                if (!IsDisposed && !exiting && !shutdownPending)
                    cleanup = SerializePlayback(() => DeleteUnusedImport(imported.FilePath));
                else cleanup = DeleteUnusedImport(imported.FilePath);
            }
        }
        await cleanup;
    }

    private static bool HasAudioPath(Cue cue, string path)
    {
        return cue != null && cue.LocalFile != null &&
            string.Equals(Path.GetFullPath(cue.LocalFile), path, StringComparison.OrdinalIgnoreCase);
    }

    private async Task DeleteUnusedImport(string path)
    {
        // The preview may still be draining after the editor asked it to stop.
        for (int attempt = 0; ; attempt++)
        {
            if (bindings.Values.Any(cue => HasAudioPath(cue, path))) return;
            try { File.Delete(path); return; }
            catch (IOException) { if (attempt == 24) break; }
            catch (UnauthorizedAccessException) { break; }
            await Task.Delay(50);
        }
        SetStatus("无法清理未使用的导入音频。", true);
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
        await SerializePlayback(() => { result = CommitCore(draft, id); return Task.CompletedTask; });
        return result;
    }

    private int CommitCore(Cue draft, int id)
    {
        Validate(draft);
        if (IsPanicChord(draft.Modifiers, draft.Key)) throw new CueException("此快捷键已用于全局急停。");
        if (bindings.Any(pair => pair.Key != id && SameKey(pair.Value, draft)))
            throw new CueException("这组快捷键已绑定其他音频，请换一组。 ");
        Cue previous = id == 0 ? null : bindings[id];
        int registrationId = id == 0 ? AllocateId() : id;
        bool wasEnabled = enabled.Contains(registrationId);
        bool keyChanged = previous != null && !SameKey(previous, draft);
        // Editing other fields keeps a manually disabled binding disabled. Choosing a new chord enables it.
        bool shouldEnable = previous == null || keyChanged || !IsUserDisabled(previous);
        string oldKey = previous == null ? null : Shortcut(previous);
        string newKey = Shortcut(draft);
        if (previous != null) StopBindingPlayback(id, previous);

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

    internal Task RemoveBinding(int id) { return SerializePlayback(() => { RemoveBindingCore(id); return Task.CompletedTask; }); }

    private async Task ConfirmRemoveBinding(int id)
    {
        Cue cue;
        if (confirmingRemoval || editing || openingSettings || importingUrl || exiting || shutdownPending || !bindings.TryGetValue(id, out cue)) return;
        confirmingRemoval = true;
        try
        {
            using (var dialog = new RemoveCueDialog(cue, local.IsPlayingCue(cue)))
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await RemoveBinding(id);
        }
        finally { confirmingRemoval = false; }
    }

    private void RemoveBindingCore(int id)
    {
        Cue cue;
        if (!bindings.TryGetValue(id, out cue)) return;
        StopBindingPlayback(id, cue);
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
        string stem = Path.GetFileNameWithoutExtension(cue.LocalFile);
        return string.IsNullOrWhiteSpace(stem) ? Path.GetFileName(cue.LocalFile) : stem;
    }

    internal static void Validate(Cue cue, bool checkReserved = true, bool allowUnassigned = false)
    {
        if (cue == null) throw new CueException("这条设置无效，请重新添加。");
        if (!IsAbsoluteAudioPath(cue.LocalFile) || !LocalPlayer.Supports(cue.LocalFile))
            throw new CueException("请选择有效的本地音频绝对路径。" + AudioFileDrop.Unsupported);
        if (!Enum.IsDefined(typeof(CueTrigger), cue.Trigger) || cue.VolumePercent < 0 || cue.VolumePercent > 150 ||
            !ValidFade(cue.FadeInMs) || !ValidFade(cue.FadeOutMs)) throw new CueException("请检查触发模式、音量和淡入淡出设置。");
        if (cue.StartMilliseconds < 0 || cue.StartMilliseconds >= 86400000 || cue.StopMilliseconds > 86400000 || cue.StopMilliseconds <= cue.StartMilliseconds)
            throw new CueException("结束点须晚于起点，时间须在 24 小时内。");
        if (allowUnassigned && cue.Key == 0 && cue.Modifiers == 0) return;
        if (cue.Modifiers < 1 || cue.Modifiers > 7 || KeyText(cue.Key) == "")
            throw new CueException("请选择至少一个修饰键和一个主键。");
        if (checkReserved && IsReservedHotkey(cue.Modifiers, cue.Key)) throw new CueException("Alt+F4 由 Windows 用于关闭窗口，请换用其他组合键。");
    }

    private static bool IsAbsoluteAudioPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string root = Path.GetPathRoot(path);
            // Reject drive-relative and current-drive paths, which Windows considers rooted.
            if (string.IsNullOrEmpty(root) || root.Length < 3 || path.Length <= root.Length) return false;
            if (root[1] == ':' && root.Length != 3) return false;
            return !string.IsNullOrEmpty(Path.GetFullPath(path));
        }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
        catch (PathTooLongException) { return false; }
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
        if (!recording && !shutdownPending && !exiting && message.Msg == HotkeyMessage && enabled.Contains(message.WParam.ToInt32()) && bindings.TryGetValue(message.WParam.ToInt32(), out cue))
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
            long minimum = System.Diagnostics.Stopwatch.Frequency * 65 / 1000;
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

    private void StopBindingPlayback(int id, Cue cue)
    {
        held.Remove(id);
        if (held.Count == 0) holdTimer.Stop();
        foreach (var request in requests)
            if (ReferenceEquals(request.Cue, cue)) request.Cancelled = true;
        local.Release(cue);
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
        if (applyingPlayback != null && ReferenceEquals(cue, applyingPlayback.Cue)) applyingPlayback.Cancelled = true;
        foreach (var request in requests)
            if (ReferenceEquals(cue, request.Cue) && !request.Release) request.Cancelled = true;
        StopCue(cue);
    }

    private async Task<SystemMedia> SystemPlayer(CancellationToken token = default(CancellationToken))
    {
        if (external == null) external = new SystemMedia(await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(token));
        return external;
    }

    private void QueuePlayback(Cue cue, bool toggle = false)
    {
        requests.Enqueue(new PlaybackRequest { Cue = cue, Toggle = toggle });
        DrainPlaybackRequests();
    }

    private async void DrainPlaybackRequests()
    {
        if (busy || pollingAudio || requests.Count == 0 || exiting || IsDisposed) return;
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
                    else if (request.Release) ReleaseCue(request.Cue);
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
                    else SetStatus(e is CueException ? e.Message : "播放失败，请检查音频文件或输出设备。", true);
                }
            }
        }
        finally
        {
            busy = false;
            if (!IsDisposed && !exiting && !shutdownPending)
            {
                if (local.NeedsPolling) timer.Start();
                ScheduleResumeIfIdle();
            }
        }
    }

    private async Task ApplyPlaybackRequest(PlaybackRequest request)
    {
        var cue = request.Cue;
        if (request.Toggle && local.IsPlayingCue(cue))
        {
            ReleaseCue(cue);
            return;
        }
        if (!File.Exists(cue.LocalFile)) throw new CueException("找不到本地音频，请重新选择文件。");

        int generation = externalGeneration;
        List<PausedExternalSession> paused = null;
        bool started = false;
        try
        {
            if (!cue.Overlay) paused = await PauseExternalSessions(request, generation);
            if (request.Cancelled || IsDisposed) return;
            started = await local.Restart(cue, () => request.Cancelled);
            if (started) SetStatus("正在播放  " + SongName(cue) + "  ·  " + StudioTheme.DisplayTime(cue.StartMilliseconds), false);
        }
        finally
        {
            if (!started && paused != null && generation == externalGeneration && !exiting && !shutdownPending)
                MergeSuspended(rollbackExternal, paused);
        }
    }

    private void ReleaseCue(Cue cue)
    {
        if (!local.IsPlayingCue(cue)) return;
        local.Release(cue);
        SetStatus("已停止  " + SongName(cue), false);
    }

    private async Task<List<PausedExternalSession>> PauseExternalSessions(PlaybackRequest request, int generation)
    {
        if (!preferences.PauseExternalOnPlay || request.Cancelled || exiting || shutdownPending) return null;
        using (var budget = new CancellationTokenSource(550))
        {
            try
            {
                var media = await SystemPlayer(budget.Token);
                var paused = await media.PauseOtherPlayingSessions(
                    () => !request.Cancelled && !exiting && !shutdownPending && generation == externalGeneration, budget.Token);
                if (generation != externalGeneration || exiting || shutdownPending) return null;
                if (preferences.ResumeExternalAfterPlay) MergeSuspended(suspendedExternal, paused);
                return paused;
            }
            catch (Exception) { return null; }
        }
    }

    private static void MergeSuspended(List<PausedExternalSession> destination, IEnumerable<PausedExternalSession> paused)
    {
        foreach (var item in paused)
        {
            int previous = destination.FindIndex(existing => existing.Matches(item));
            if (previous < 0) destination.Add(item);
            else destination[previous] = item;
        }
    }

    private void DiscardSuspendedExternal()
    {
        externalGeneration++;
        suspendedExternal.Clear();
        rollbackExternal.Clear();
    }

    private bool IsPlaybackFullyStopped()
    {
        return !exiting && !shutdownPending && !IsDisposed && !local.HasAudibleVoices &&
            held.Count == 0 && applyingPlayback == null &&
            !requests.Any(request => !request.Cancelled && !request.Release && request.Cue != null);
    }

    private bool MayResumeExternal
    { get { return preferences.PauseExternalOnPlay && preferences.ResumeExternalAfterPlay; } }

    private void ScheduleResumeIfIdle()
    {
        if (resumeQueued || !IsPlaybackFullyStopped() || (rollbackExternal.Count == 0 && (!MayResumeExternal || suspendedExternal.Count == 0))) return;
        resumeQueued = true;
        requests.Enqueue(new PlaybackRequest { Operation = ResumeExternalIfIdle });
        DrainPlaybackRequests();
    }

    private async Task ResumeExternalIfIdle()
    {
        int generation = externalGeneration;
        int resumed = 0;
        try
        {
            if (!IsPlaybackFullyStopped() || external == null) return;
            var batch = new List<PausedExternalSession>();
            if (MayResumeExternal) MergeSuspended(batch, suspendedExternal);
            MergeSuspended(batch, rollbackExternal);
            foreach (var item in batch)
            {
                bool mayRollback = rollbackExternal.Any(old => old.Matches(item));
                Func<bool> stillIdle = () => generation == externalGeneration && IsPlaybackFullyStopped() && (mayRollback || MayResumeExternal);
                var result = await external.ResumePausedSession(item, stillIdle);
                if (result == null || generation != externalGeneration) break;
                suspendedExternal.RemoveAll(old => old.Matches(item));
                rollbackExternal.RemoveAll(old => old.Matches(item));
                if (result.Value) resumed++;
            }
        }
        finally { resumeQueued = false; }
        if (resumed > 0 && generation == externalGeneration && IsPlaybackFullyStopped())
            SetStatus("已恢复外部播放器。", false);
    }

    private Task StopRequested()
    {
        BeginStopRequested();
        return SerializePlayback(StopAll);
    }

    private void BeginStopRequested()
    {
        DiscardSuspendedExternal();
        local.FadeStop(40);
        CancelPendingStarts();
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

    private Task StopAll()
    {
        timer.Stop();
        SetStatus("已停止。", false);
        return Task.CompletedTask;
    }

    private void Poll()
    {
        if (busy || pollingAudio) return;
        pollingAudio = true;
        try { local.Poll(); }
        catch (CueException error) { SetStatus(error.Message, true); }
        catch (Exception) { SetStatus("无法读取本地音频状态。", true); }
        finally
        {
            pollingAudio = false;
            if (!IsDisposed)
            {
                if (!local.NeedsPolling) timer.Stop();
                ScheduleResumeIfIdle();
                DrainPlaybackRequests();
            }
        }
    }

    private void SetStatus(string text, bool error)
    {
        if (IsDisposed) return;
        statusColor = error ? StudioTheme.CoralHover : StudioTheme.Text;
        status.ForeColor = StudioTheme.Blend(StudioTheme.Muted, statusColor, .26);
        lastFeedback = System.Diagnostics.Stopwatch.GetTimestamp();
        status.Text = text;
    }
}
