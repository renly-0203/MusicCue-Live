using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;
using Windows.Media;
using Windows.Media.Control;
using Windows.Media.Core;
using Windows.Media.Playback;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

internal static class DpiLayoutVerification
{
    private static int checks;
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly List<AudioDeviceChoice> Devices = new List<AudioDeviceChoice> {
        new AudioDeviceChoice("", "不使用此路"), new AudioDeviceChoice(AudioRouting.Default, "Windows 默认输出")
    };

    [STAThread] private static int Main(string[] args)
    {
        Program.EnableSystemDpi();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            using (var host = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), ShowInTaskbar = false })
            {
                Exception failure = null;
                host.Shown += async (sender, e) => {
                    try
                    {
                        Preferences(args[0]);
                        Dialog(host);
                        SpeechAvoidanceTests.VerifyDialogControls(host);
                        LocalUiAndLegacyBindings(args[0]);
                        ImportLayout(host, args[0]);
                        if (args.Length == 2)
                        {
                            await ImportWorkflow(args[0]);
                            await Media();
                            await SpeechAvoidanceTests.VerifyWindowIntegration(args[0], Field, Assign, Call, Save, Until, null);
                            await PlaybackQueue(args[0]);
                            await WindowsSmtc(args[0]);
                        }
                    }
                    catch (Exception error) { failure = error; }
                    finally { host.Close(); }
                };
                Application.Run(host);
                if (failure != null) throw new InvalidOperationException("Verification failed", failure);
            }
            Console.WriteLine("PASS " + checks + " checks at " + StudioTheme.Scale * 96 + " DPI");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
        Console.WriteLine("PASS " + message);
    }

    private static void Preferences(string root)
    {
        File.WriteAllText(Path.Combine(root, AppPreferences.FileName), "<AppPreferences><PanicModifiers>3</PanicModifiers><TopMost>true</TopMost></AppPreferences>");
        var old = AppPreferences.Load(root);
        Require(old.PauseExternalOnPlay && old.ResumeExternalAfterPlay && !old.SpeechDetectionEnabled &&
            old.SpeechAction == SpeechAction.Pause && old.SpeechSensitivity == 55 && old.TopMost && old.PanicModifiers == 3,
            "old XML defaults and existing fields");
        old.PauseExternalOnPlay = false;
        old.ResumeExternalAfterPlay = false;
        old.SpeechDetectionEnabled = true;
        old.SpeechAction = SpeechAction.Duck;
        old.SpeechMicDevice = "mic-test-id";
        old.SpeechSensitivity = 73;
        old.Save(root);
        var current = AppPreferences.Load(root);
        Require(!current.PauseExternalOnPlay && !current.ResumeExternalAfterPlay && current.SpeechDetectionEnabled &&
            current.SpeechAction == SpeechAction.Duck && current.SpeechMicDevice == "mic-test-id" &&
            current.SpeechSensitivity == 73 && current.TopMost, "new XML round-trip");
    }

    private static IEnumerable<Control> Controls(Control control)
    {
        foreach (Control child in control.Controls)
        {
            yield return child;
            foreach (var descendant in Controls(child)) yield return descendant;
        }
    }

    private static ModernButton Button(Control root, string name)
    { return Controls(root).OfType<ModernButton>().Single(button => button.AccessibleName == name); }

    private static void Dialog(Form host)
    {
        var preferences = new AppPreferences();
        SettingsDraft saved = null;
        int calls = 0;
        bool recording = false, update = false;
        string conflict = "";
        using (var dialog = new SettingsDialog(new AudioRouting { StreamDevice = "unplugged" }, preferences, Devices, null,
            active => recording = active, (mods, key) => conflict,
            draft => { calls++; if (calls == 1) throw new CueException("保存失败测试"); saved = draft; return Task.FromResult(true); },
            owner => update = !recording))
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = host.Location;
            dialog.Show(host);
            var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
            Require(dialog.Width <= screen.Width && dialog.Height <= screen.Height, "settings fits working area");
            var scroll = Controls(dialog).OfType<DarkScrollPanel>().Single();
            var footer = Button(dialog, "保存");
            var headline = Controls(dialog).OfType<Label>().Single(label => label.Text == "外部播放联动、音频输出、急停热键与常规偏好");
            Require(headline.Right <= headline.Parent.Width && footer.Right <= footer.Parent.Width && footer.Height >= StudioTheme.S(34), "header and fixed footer fit");
            Require(Controls(scroll).OfType<ModernButton>().All(button => button.Left >= 0 && button.Right <= button.Parent.Width), "settings switches and action buttons fit horizontally");
            var selectors = Controls(scroll).OfType<StudioSelect>().ToArray();
            Require(selectors.Length == 4 && selectors.All(select => select.Width >= StudioTheme.S(140) && select.Height >= StudioTheme.S(34)), "four scaled settings selectors fit");
            var streamSelect = selectors.Single(select => select.AccessibleName == "推流输出");
            Require(((AudioDeviceChoice)streamSelect.SelectedItem).Id == "unplugged", "disconnected route retained");
            var pause = Button(dialog, "播放时暂停外部播放器");
            var resume = Button(dialog, "播放完毕恢复外部播放器");
            pause.PerformClick();
            Require(!resume.Enabled && resume.ToggleOn, "pause-off disables restore and preserves choice");
            pause.PerformClick();
            Require(resume.Enabled && resume.ToggleOn, "pause-on restores the control");
            Require(!Button(dialog, "开机自动启动").Enabled, "unavailable registry leaves startup disabled");
            var recorder = Controls(dialog).OfType<HotkeyRecorderBox>().Single();
            recorder.BeginRecording();
            Require(recording, "settings starts recording");
            Button(dialog, "检查更新…").PerformClick();
            Require(update && !recording, "updater opens only after recording ends");
            conflict = "冲突测试";
            footer.PerformClick();
            Require(saved == null && calls == 0 && Controls(dialog).OfType<Label>().Any(label => label.Text == conflict), "conflict prevents save and is shown in footer");
            conflict = "";
            pause.PerformClick();
            Button(dialog, "置顶窗口").PerformClick();
            footer.PerformClick();
            Require(calls == 1 && dialog.DialogResult != DialogResult.OK, "save failure keeps dialog open");
            footer.PerformClick();
            Require(dialog.DialogResult == DialogResult.OK && saved != null && !saved.PauseExternalOnPlay && saved.ResumeExternalAfterPlay && saved.TopMost && !saved.Startup.HasValue, "save produces complete draft");
            Require(preferences.PauseExternalOnPlay && !preferences.TopMost, "settings edits only the draft");
        }
        using (var startupDialog = new SettingsDialog(new AudioRouting(), preferences, Devices, false, active => recording = active,
            (mods, key) => "", draft => { saved = draft; return Task.FromResult(true); }))
        {
            startupDialog.StartPosition = FormStartPosition.Manual;
            startupDialog.Location = host.Location;
            startupDialog.Show(host);
            Button(startupDialog, "开机自动启动").PerformClick();
            Button(startupDialog, "保存").PerformClick();
            Require(startupDialog.DialogResult == DialogResult.OK && saved.Startup == true,
                "available startup setting saves the draft choice");
        }
        using (var editor = new CueEditor(null, 119))
        {
            editor.StartPosition = FormStartPosition.Manual;
            editor.Location = host.Location;
            editor.Show(host);
            var scroll = Controls(editor).OfType<DarkScrollPanel>().Single();
            var wave = Controls(editor).OfType<Waveform>().Single();
            var recorder = Controls(editor).OfType<HotkeyRecorderBox>().Single();
            var file = (StudioInput)Field(editor, "file");
            var selectors = Controls(editor).OfType<StudioSelect>().Select(select => select.AccessibleName).ToArray();
            Require(editor.Width <= Screen.FromControl(editor).WorkingArea.Width && editor.Height <= Screen.FromControl(editor).WorkingArea.Height && scroll.Height > 0,
                "local audio editor fits the working area");
            Require(selectors.Length == 4 && selectors.Contains("所属分组") && selectors.Contains("按键触发") && selectors.Contains("混音方式") && selectors.Contains("循环方式") &&
                    file.Input.ReadOnly && wave.Width > 0 && recorder.Width > 0 && Controls(editor).OfType<VolumeSlider>().Count() == 1,
                "local editor has file, group, waveform, loop, mixing, trigger, volume and recorder fields");
            var cropStart = (StudioInput)Field(editor, "start");
            var cropEnd = (StudioInput)Field(editor, "stop");
            Require(cropStart.PointToScreen(Point.Empty).X + cropStart.Width <= cropEnd.PointToScreen(Point.Empty).X &&
                    Button(editor, "保存绑定").Right <= Button(editor, "保存绑定").Parent.Width,
                "local editor range and footer fit horizontally");
            editor.Close();
        }

        using (var dialog = new SettingsDialog(new AudioRouting(), preferences, Devices, false, active => recording = active,
            (mods, key) => "", draft => { calls++; return Task.FromResult(true); }))
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = host.Location;
            dialog.Shown += (sender, e) => {
                Button(dialog, "播放时暂停外部播放器").PerformClick();
                Controls(dialog).OfType<HotkeyRecorderBox>().Single().BeginRecording();
                Button(dialog, "取消").PerformClick();
            };
            Require(dialog.ShowDialog(host) == DialogResult.Cancel && calls == 2 && !recording, "cancel discards draft and ends recording");
        }
    }

    private static void LocalUiAndLegacyBindings(string root)
    {
        string directory = Path.Combine(root, "legacy-bindings");
        Directory.CreateDirectory(directory);
        string wav = Path.Combine(directory, "legacy.wav");
        File.WriteAllBytes(wav, new byte[0]);
        string xml = "<ArrayOfCue><Cue><Track><App>spotify</App><Title>Old song</Title></Track>" +
            "<LaunchUrl>spotify:track:old</LaunchUrl><FollowPlayerPosition>true</FollowPlayerPosition><Key>120</Key></Cue>" +
            "<Cue><LocalFile> </LocalFile><Track><App>cloudmusic</App></Track></Cue>" +
            "<Cue><Name>Legacy local</Name><LocalFile>" + System.Security.SecurityElement.Escape(wav) + "</LocalFile></Cue></ArrayOfCue>";
        string bindingsPath = Path.Combine(directory, "MusicCue.bindings.xml");
        File.WriteAllText(bindingsPath, xml);
        foreach (string invalid in new[] { "clip.wav", @"C:clip.wav", @"\clip.wav", Path.Combine(directory, "clip.exe") })
        {
            try { CueWindow.Validate(new Cue { LocalFile = invalid }, allowUnassigned: true); }
            catch (CueException) { continue; }
            throw new InvalidOperationException("Accepted an invalid local audio path: " + invalid);
        }
        Require(true, "validation rejects drive-relative, rooted-relative and unsupported files");
        using (var window = new CueWindow(directory, true))
        {
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-3000, -3000);
            window.ShowInTaskbar = false;
            window.Show();
            Call(window, "RestoreBindings");
            Require(window.BindingCount == 1 && window.BindingViewCount == 1 && window.StatusForTest.Contains("已跳过 2 条旧版外部播放器绑定"),
                "mixed legacy XML keeps the local cue and reports skipped external cues");
            Require(File.ReadAllText(bindingsPath) == xml, "loading legacy bindings does not rewrite the user's XML");
            window.Width = window.MinimumSize.Width;
            var add = Button(window, "添加本地音频");
            var search = (StudioInput)Field(window, "search");
            var import = Button(window, "从链接导入");
            Require(!Controls(window).OfType<ModernButton>().Any(button => button.Text == "绑定播放器") &&
                    add.Right < import.Left && import.Right < search.Left && search.Right <= search.Parent.Width &&
                    import.Width == StudioTheme.S(128) && import.Location == StudioTheme.PointAt(164, 11),
                "both toolbar buttons and search fit the minimum width without overlap");
            var sidebar = Controls(window).OfType<GroupSidebar>().Single();
            var row = Controls(window).OfType<StudioRow>().Single();
            Require(sidebar.Width > 0 && sidebar.PointToScreen(new Point(sidebar.Width, 0)).X <= row.PointToScreen(Point.Empty).X &&
                    row.Play.Right < row.Edit.Left && row.Edit.Right < row.Delete.Left && row.Delete.Right < row.Switch.Left && row.Switch.Right <= row.Width,
                "group sidebar and cue row fit the minimum window width without overlap");
            window.ExitApplication();
        }
    }

    private static void ImportLayout(Form host, string root)
    {
        using (var dialog = new AudioUrlImportDialog(root))
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = host.Location;
            dialog.Show(host);
            var screen = Screen.FromControl(dialog).WorkingArea;
            var url = (StudioInput)Field(dialog, "url");
            var name = (StudioInput)Field(dialog, "name");
            var feedback = (Label)Field(dialog, "feedback");
            var panel = Controls(dialog).OfType<DarkScrollPanel>().Single();
            var confirm = Button(dialog, "导入并裁剪");
            var cancel = Button(dialog, "取消");
            Require(dialog.Width <= screen.Width && dialog.Height <= screen.Height && panel.ViewportBounds.Height > 0 &&
                url.Width > 0 && url.Width == name.Width && url.Height == name.Height && feedback.Height >= StudioTheme.S(40),
                "URL import form fits the working area at scaled DPI");
            Require(cancel.Right <= confirm.Left && confirm.Right <= confirm.Parent.Width && confirm.Height == cancel.Height,
                "URL import footer buttons fit without overlap");
            dialog.Close();
        }
    }

    private static async Task ImportWorkflow(string root)
    {
        string data = Path.Combine(root, "import-workflow");
        string cache = Path.Combine(data, "audio");
        byte[] wav = AudioUrlImporterTests.Wav();
        var stalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool holdDownload = false;
        using (var window = new CueWindow(data, true, () => new AudioUrlImporter(data,
            new AudioUrlImporterTests.Handler(request => holdDownload
                ? new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new AudioUrlImporterTests.FixtureContent(new AudioUrlImporterTests.StreamingFixture(180 * 1024, stalled))
                }
                : AudioUrlImporterTests.Response(wav, "audio/wav")))))
        {
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-3000, -3000);
            window.ShowInTaskbar = false;
            window.Show();
            var local = (LocalPlayer)Field(window, "local");
            var canDrop = window.GetType().GetProperty("CanDropAudio", Private);
            holdDownload = true;
            await DriveImport(window, dialog => {
                if (!stalled.Task.IsCompleted) return false;
                var url = (StudioInput)Field(dialog, "url");
                Require(!url.Enabled && !Button(dialog, "导入并裁剪").Enabled && !(bool)canDrop.GetValue(window, null),
                    "download disables repeated submission and blocks drop into the main window");
                Button(dialog, "取消").PerformClick();
                return true;
            }, editor => { throw new InvalidOperationException("Cancel opened an editor"); });
            Require(window.BindingCount == 0 && !Directory.EnumerateFiles(cache).Any(), "cancelling the import dialog removes downloaded staging bytes");
            holdDownload = false;
            string previewPath = null;
            bool previewStarted = false;
            await DriveImport(window, null, editor => {
                if (previewPath == null)
                {
                    previewPath = EditImportedRange(editor);
                    Button(editor, "试听选区").PerformClick();
                    return false;
                }
                if (!local.IsPlaying) return false;
                previewStarted = true;
                Button(editor, "取消").PerformClick();
                return true;
            });
            Require(previewStarted && !File.Exists(previewPath) && window.BindingCount == 0 && !Directory.EnumerateFiles(cache).Any(),
                "editor cancellation after real audition removes the unreferenced cached file");

            uint key = 0;
            for (uint candidate = 135; candidate >= 124; candidate--)
            {
                if (!RegisterHotKey(window.Handle, 0xBFFC, 7, candidate)) continue;
                UnregisterHotKey(window.Handle, 0xBFFC);
                key = candidate;
                break;
            }
            Require(key != 0, "fixture has an available chord to save the import");
            string savedPath = null;
            await DriveImport(window, null, editor => {
                savedPath = EditImportedRange(editor);
                Controls(editor).OfType<HotkeyRecorderBox>().Single().Assign(7, key);
                Button(editor, "保存绑定").PerformClick();
                return true;
            });
            var saved = new CueStore(data).Load().Single();
            Require(window.BindingCount == 1 && saved.LocalFile == savedPath && saved.Name == "直播测试音效" && File.Exists(savedPath) &&
                saved.StartMilliseconds == 250 && saved.StopMilliseconds == 1400,
                "saving an imported selection persists the range, shortcut and cached WAV");
            await (Task)Call(window, "DeleteUnusedImport", savedPath);
            Require(File.Exists(savedPath), "cleanup preserves an imported file referenced by another binding");
            window.ExitApplication();
        }
    }

    private static string EditImportedRange(CueEditor editor)
    {
        var wave = Controls(editor).OfType<Waveform>().Single();
        string path = ((StudioInput)Field(editor, "file")).Input.Text;
        Require(File.Exists(path) && (double?)Field(editor, "localDuration") >= 1900 && Field(wave, "wave") != null &&
            ((StudioInput)Field(editor, "displayName")).Input.Text == "直播测试音效", "import opens the editor with decoded waveform, duration and supplied name");
        ((StudioInput)Field(editor, "start")).Input.Text = "00:00.250";
        ((StudioInput)Field(editor, "stop")).Input.Text = "00:01.4";
        var cue = (Cue)Call(editor, "Draft", true);
        Require(cue.StartMilliseconds == 250 && cue.StopMilliseconds == 1400, "downloaded audio supports precise range selection");
        return path;
    }

    private static async Task DriveImport(CueWindow window, Func<AudioUrlImportDialog, bool> cancelDownload, Func<CueEditor, bool> handleEditor)
    {
        bool inputSent = false, downloadHandled = false, editorHandled = false;
        Exception failure = null;
        var elapsed = Stopwatch.StartNew();
        using (var driver = new System.Windows.Forms.Timer { Interval = 20 })
        {
            driver.Tick += (sender, args) => {
                var download = window.OwnedForms.OfType<AudioUrlImportDialog>().FirstOrDefault();
                var editor = window.OwnedForms.OfType<CueEditor>().FirstOrDefault();
                try
                {
                    if (elapsed.ElapsedMilliseconds > 7000) throw new TimeoutException("Import modal flow timed out");
                    if (download != null && !inputSent)
                    {
                        inputSent = true;
                        ((StudioInput)Field(download, "url")).Input.Text = "https://example.test/audio.wav";
                        ((StudioInput)Field(download, "name")).Input.Text = "直播测试音效";
                        Button(download, "导入并裁剪").PerformClick();
                    }
                    if (download != null && cancelDownload != null && !downloadHandled) downloadHandled = cancelDownload(download);
                    if (editor != null && !editorHandled) editorHandled = handleEditor(editor);
                }
                catch (Exception error)
                {
                    failure = error;
                    if (editor != null) editor.Close();
                    if (download != null) download.Close();
                }
            };
            driver.Start();
            Button(window, "从链接导入").PerformClick();
            await Until(() => !(bool)Field(window, "importingUrl"), "import and editor finish");
            if (failure != null) throw failure;
            Require(inputSent && (cancelDownload == null ? editorHandled : downloadHandled && !editorHandled),
                "toolbar runs the expected import modal sequence");
        }
    }

    private class Player : IExternalSession
    {
        public object Identity { get; set; }
        public string SourceAppUserModelId { get; set; }
        internal TrackIdentity Song;
        internal Playback Status = Playback.Playing;
        internal bool CanPause = true, CanPlay = true, CanToggle = true;
        internal int Pauses, Plays, Toggles;
        internal Func<Task<TrackIdentity>> Reading;
        internal Func<Task<bool>> Pausing;
        internal Action ResumeCheck;
        internal Player(string app, string song)
        {
            Identity = new object(); SourceAppUserModelId = app;
            Song = new TrackIdentity { App = app, Title = song, Artist = "Test" };
        }
        public ExternalSessionState GetState() { return new ExternalSessionState { Status = Status, CanPause = CanPause, CanPlay = CanPlay, CanToggle = CanToggle }; }
        public Task<TrackIdentity> ReadTrack(CancellationToken token) { return Reading == null ? Task.FromResult(Song) : Reading(); }
        public async Task<bool> Pause(CancellationToken token)
        {
            Pauses++;
            if (Pausing != null) return await Pausing();
            Status = Playback.Paused;
            return true;
        }
        public Task<bool> Play(CancellationToken token)
        {
            if (ResumeCheck != null) ResumeCheck();
            Plays++; Status = Playback.Playing;
            return Task.FromResult(true);
        }
        public Task<bool> Toggle(CancellationToken token)
        {
            Toggles++;
            Status = Status == Playback.Playing ? Playback.Paused : Playback.Playing;
            return Task.FromResult(true);
        }
    }

    private static async Task Media()
    {
        var a = new Player("one", "song");
        var exact = new Player("one", "song") { Identity = a.Identity };
        var wrapped = new Player(" ONE ", "SONG");
        var different = new Player("one", "other");
        var toggle = new Player("toggle", "song") { CanPause = false, CanPlay = false };
        var changing = new Player("changing", "song") { Status = Playback.Changing, CanPause = false };
        var failed = new Player("failed", "song") { Pausing = () => { throw new COMException(); } };
        var rejected = new Player("rejected", "song") { Pausing = () => Task.FromResult(false) };
        var hung = new Player("hung", "song") { Pausing = () => new TaskCompletionSource<bool>().Task };
        var media = new SystemMedia(() => new[] { a, exact, wrapped, different, toggle, changing, failed, rejected, hung });
        var clock = Stopwatch.StartNew();
        var batch = await media.PauseOtherPlayingSessions();
        Require(batch.Count == 3 && a.Pauses == 1 && exact.Pauses == 0 && wrapped.Pauses == 0 && different.Pauses == 1 && toggle.Toggles == 1, "SMTC commands deduplicate wrapper and track identities");
        Require(changing.Toggles == 0 && failed.Pauses == 1 && rejected.Pauses == 1 && hung.Pauses == 1 && clock.ElapsedMilliseconds < 750, "isolate rejection and bound a hung pause");
        a.Status = Playback.Playing;
        different.Song = new TrackIdentity { App = "one", Title = "changed" };
        Require(await media.ResumePausedSessions(batch) == 1 && a.Plays == 0 && different.Plays == 0 && toggle.Toggles == 2, "resume skips user-started and changed tracks, plays paused toggle-only session");
        var slow = new Player("cloudmusic.exe", "Delayed confirmation");
        slow.Pausing = async () => { await Task.Delay(370); slow.Status = Playback.Paused; return true; };
        var late = await new SystemMedia(() => new[] { slow }).PauseOtherPlayingSessions();
        Require(late.Count == 1 && slow.Pauses == 1, "500 ms pause budget tracks a slow SMTC client");
        toggle.Status = Playback.Stopped;
        Require(await media.ResumePausedSessions(batch) == 0 && toggle.Toggles == 2, "stopped toggle-only session is skipped");
    }

    private static object Field(object target, string name)
    { return target.GetType().GetField(name, Private).GetValue(target); }
    private static void Assign(object target, string name, object value)
    { target.GetType().GetField(name, Private).SetValue(target, value); }
    private static object Call(object target, string name, params object[] args)
    { return target.GetType().GetMethod(name, Private).Invoke(target, args); }

    private static async Task Until(Func<bool> predicate, string what, int limit = 3000)
    {
        var clock = Stopwatch.StartNew();
        while (!predicate())
        {
            if (clock.ElapsedMilliseconds > limit) throw new TimeoutException(what);
            await Task.Delay(15);
        }
    }

    private static void Queue(CueWindow w, Cue cue, bool toggle = false) { Call(w, "QueuePlayback", cue, toggle); }
    private static Task Stop(CueWindow w) { return (Task)Call(w, "StopRequested"); }
    private static SettingsDraft Draft(bool pause = true, bool resume = true)
    { return new SettingsDraft { Routing = new AudioRouting(), PauseExternalOnPlay = pause, ResumeExternalAfterPlay = resume, TopMost = true }; }
    private static Task Save(CueWindow w, SettingsDraft draft) { return (Task)Call(w, "SaveSettings", draft); }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint mods, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);

    private static async Task PlaybackQueue(string root)
    {
        string data = Path.Combine(root, "window");
        Directory.CreateDirectory(data);
        string wav = Path.Combine(root, "fixture.wav");
        string bad = Path.Combine(root, "bad.wav");
        File.WriteAllText(bad, "invalid wave");
        using (var writer = new WaveFileWriter(wav, new WaveFormat(48000, 16, 2))) writer.Write(new byte[48000 * 4 * 2], 0, 48000 * 4 * 2);
        using (var w = new CueWindow(data, true))
        {
            w.StartPosition = FormStartPosition.Manual; w.Location = new Point(-3000, -3000); w.ShowInTaskbar = false;
            w.Show();
            var settings = Button(w, "设置");
            w.Width = w.MinimumSize.Width;
            var panic = Button(w, "全部停止");
            Require(settings.Width == StudioTheme.S(86) && panic.Right < settings.Left && settings.Right <= settings.Parent.Width, "main header fits its minimum width");
            var openedSettings = new TaskCompletionSource<bool>();
            w.BeginInvoke(new MethodInvoker(() => {
                var modal = w.OwnedForms.OfType<SettingsDialog>().SingleOrDefault();
                if (modal == null) { openedSettings.TrySetResult(false); return; }
                bool dropBlocked = !(bool)w.GetType().GetProperty("CanDropAudio", Private).GetValue(w, null);
                Button(modal, "取消").PerformClick();
                openedSettings.TrySetResult(dropBlocked);
            }));
            settings.PerformClick();
            Require(await openedSettings.Task && !(bool)Field(w, "openingSettings"), "header opens the owned modal and blocks drops until close");
            var local = (LocalPlayer)Field(w, "local");
            var p = new Player("background", "original");
            var q = new Player("second", "original") { Status = Playback.Paused };
            Assign(w, "external", new SystemMedia(() => new[] { p, q }));
            var overlay = new Cue { LocalFile = wav, Key = 117, Overlay = true, StopMilliseconds = 150 };
            Queue(w, overlay);
            await Until(() => local.IsPlayingCue(overlay), "overlay plays via WASAPI");
            Require(p.Pauses == 0, "overlay leaves external player alone");
            await Until(() => !local.HasAudibleVoices, "overlay ends");

            var loop = new Cue { LocalFile = wav, Key = 118, Loop = true, StopMilliseconds = 450, FadeOutMs = 240 };
            var next = new Cue { LocalFile = wav, Key = 119, StopMilliseconds = 280 };
            Queue(w, loop, true);
            await Until(() => local.IsPlayingCue(loop), "mutual cue starts");
            Require(p.Pauses == 1, "exclusive playback pauses foreground media");
            var savedRoutingFile = Path.Combine(data, AudioRouting.Configuration);
            var settingsDraft = Draft();
            await Save(w, settingsDraft);
            Require(w.TopMost && local.IsPlayingCue(loop) && !File.Exists(savedRoutingFile), "unchanged routing neither persists route nor stops playback");
            q.Status = Playback.Playing;
            Queue(w, next);
            Queue(w, next);
            await Until(() => local.IsPlayingCue(next) && q.Pauses == 1, "second cue starts and merges another session");
            Require(p.Plays == 0 && q.Plays == 0, "queued replacement and retrigger suppress intermediate restore");
            bool resumeWasAudible = false;
            p.ResumeCheck = () => resumeWasAudible |= local.HasAudibleVoices;
            q.ResumeCheck = p.ResumeCheck;
            await Until(() => p.Plays == 1 && q.Plays == 1, "both suspended sessions automatically resume");
            Require(!resumeWasAudible && !local.HasAudibleVoices, "requests resume only after playback and fade tails finish");

            Queue(w, loop, true);
            await Until(() => local.IsPlayingCue(loop), "loop active before toggle");
            Queue(w, loop, true);
            await Until(() => p.Plays == 2 && q.Plays == 2, "loop toggle stops and restores");
            Require(!resumeWasAudible, "loop toggle release finishes its fade before restore");

            await Save(w, Draft(true, false));
            Queue(w, new Cue { LocalFile = bad, Key = 120 });
            await Until(() => p.Plays == 3 && q.Plays == 3, "decode failure rolls back pauses with auto-restore disabled");
            Require(!local.HasAudibleVoices, "decode failure leaves output idle");
            int pausesBeforeMissing = p.Pauses;
            Queue(w, new Cue { LocalFile = Path.Combine(root, "missing.wav"), Key = 121 });
            Require(p.Pauses == pausesBeforeMissing, "missing file does not pause any player");

            await Save(w, Draft());
            Queue(w, loop, true);
            await Until(() => local.IsPlayingCue(loop), "loop active before emergency");
            await Stop(w);
            await Until(() => !local.HasAudibleVoices, "panic fade ends");
            Require(p.Plays == 3 && q.Plays == 3, "panic discards pending restores");

            p.Status = Playback.Playing; q.Status = Playback.Playing;
            Queue(w, loop, true);
            await Until(() => local.IsPlayingCue(loop), "loop active before disabling resume");
            int playsBeforeDisable = p.Plays;
            await Save(w, Draft(true, false));
            Require(local.IsPlayingCue(loop), "linkage-only save keeps active playback");
            Queue(w, loop, true);
            await Until(() => !local.HasAudibleVoices, "stop after disabling restoration");
            Require(p.Plays == playsBeforeDisable, "disabling restoration clears pending sessions");

            int pausesBeforeDisabled = p.Pauses;
            p.Status = Playback.Playing;
            await Save(w, Draft(false, true));
            Queue(w, loop, true);
            await Until(() => local.IsPlayingCue(loop), "cue plays with external pause disabled");
            Require(p.Pauses == pausesBeforeDisabled && p.Status == Playback.Playing, "disabling pause leaves other playing sessions alone");
            await Stop(w);
            await Until(() => !local.HasAudibleVoices, "disabled-pause fixture fades out");

            await Save(w, Draft());
            await VerifyHoldRelease(w, local, wav, p, q);
            await VerifyResumeRace(w, local, next, loop, p, q);
            await VerifyRollback(w, data);
            await VerifyCancelledStart(w, local, loop, p, q);
            await VerifyPanicDuringPause(w, local, loop, p, q);
            p.Status = Playback.Playing; q.Status = Playback.Playing;
            int beforeExit = p.Plays;
            Queue(w, loop, true);
            await Until(() => local.IsPlayingCue(loop), "loop active before exit");
            await (Task)Call(w, "Shutdown");
            Require(p.Plays == beforeExit && w.IsDisposed, "shutdown discards pending restores");
        }
    }

    private static MediaPlayer FixturePlayer(string path)
    {
        var player = new MediaPlayer { Volume = 0, Source = MediaSource.CreateFromUri(new Uri(path)) };
        var controls = player.SystemMediaTransportControls;
        controls.IsEnabled = controls.IsPlayEnabled = controls.IsPauseEnabled = true;
        return player;
    }

    private static void PublishFixtureTitle(MediaPlayer player, string title)
    {
        var display = player.SystemMediaTransportControls.DisplayUpdater;
        display.Type = MediaPlaybackType.Music;
        display.MusicProperties.Title = title;
        display.Update();
    }

    private static async Task WindowsSmtc(string root)
    {
        string data = Path.Combine(root, "smtc");
        string path = Path.Combine(root, "smtc.wav");
        string title = "MusicCue SMTC test " + Guid.NewGuid().ToString("N");
        using (var writer = new WaveFileWriter(path, new WaveFormat(48000, 16, 2)))
        {
            var silence = new byte[48000 * 4];
            for (int i = 0; i < 8; ++i) writer.Write(silence, 0, silence.Length);
        }
        using (var background = FixturePlayer(path))
        using (var window = new CueWindow(data, true))
        {
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-3000, -3000);
            window.ShowInTaskbar = false;
            window.Show();
            background.Play();
            await Until(() => background.PlaybackSession.PlaybackState == MediaPlaybackState.Playing, "SMTC fixture begins playing");
            PublishFixtureTitle(background, title);
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
            string executable = Path.GetFileName(Application.ExecutablePath);
            IExternalSession fixture = null;
            var discover = Stopwatch.StartNew();
            while (fixture == null && discover.ElapsedMilliseconds < 3000)
            {
                foreach (var session in manager.GetSessions())
                {
                    if (!TrackIdentity.SameField(session.SourceAppUserModelId, executable)) continue;
                    var candidate = new SystemMedia.WindowsSession(session);
                    var identity = await candidate.ReadTrack(CancellationToken.None);
                    if (identity != null && identity.Title == title) { fixture = candidate; break; }
                }
                if (fixture == null) await Task.Delay(35);
            }
            Require(fixture != null && fixture.GetState().Status == Playback.Playing, "real Windows SMTC fixture is playing");
            // Limit test commands to the silent fixture so real user sessions are left alone.
            Assign(window, "external", new SystemMedia(() => new[] { fixture }));
            var cue = new Cue { LocalFile = path, Key = 121, StopMilliseconds = 300, FadeOutMs = 120 };
            var local = (LocalPlayer)Field(window, "local");
            Queue(window, cue);
            await Until(() => local.IsPlayingCue(cue), "local cue plays through WASAPI");
            Require(fixture.GetState().Status == Playback.Paused, "real SMTC fixture pauses while exclusive local audio plays");
            await Until(() => fixture.GetState().Status == Playback.Playing && window.StatusForTest == "已恢复外部播放器。",
                "real SMTC fixture resumes after local playback");
            Require(!local.HasAudibleVoices, "real SMTC restore waits for local audio and its fade tail");
            window.ExitApplication();
        }
    }

    private static async Task VerifyHoldRelease(CueWindow w, LocalPlayer local, string wav, Player p, Player q)
    {
        var hold = new Cue { LocalFile = wav, Key = 133, Modifiers = 7, Trigger = CueTrigger.Hold, FadeOutMs = 130 };
        p.Status = Playback.Playing;
        q.Status = Playback.Paused;
        int before = p.Plays;
        const int id = 701;
        var bindings = (Dictionary<int, Cue>)Field(w, "bindings");
        var enabled = (HashSet<int>)Field(w, "enabled");
        bindings.Add(id, hold);
        enabled.Add(id);
        try
        {
            Call(w, "WndProc", Message.Create(w.Handle, 0x0312, new IntPtr(id), IntPtr.Zero));
            await Until(() => local.IsPlayingCue(hold), "hold cue responds to an already released chord");
            await Until(() => p.Plays == before + 1, "hold release restores external player");
            Require(!local.HasAudibleVoices, "hold release restores after its fade tail");
        }
        finally { bindings.Remove(id); enabled.Remove(id); }
    }

    private static async Task VerifyResumeRace(CueWindow w, LocalPlayer local, Cue next, Cue loop, Player p, Player q)
    {
        var entered = new TaskCompletionSource<bool>();
        var unblock = new TaskCompletionSource<TrackIdentity>();
        p.Status = Playback.Playing; q.Status = Playback.Playing;
        p.Reading = () => {
            if (p.Status != Playback.Paused) return Task.FromResult(p.Song);
            entered.TrySetResult(true);
            return unblock.Task;
        };
        int before = p.Plays;
        Queue(w, next);
        await Until(() => entered.Task.IsCompleted, "restore metadata read starts");
        Queue(w, loop, true);
        unblock.TrySetResult(p.Song);
        await Until(() => local.IsPlayingCue(loop), "queued start preempts restore");
        Require(p.Plays == before && q.Status == Playback.Paused, "resume checks for a queued start again before sending play");
        Queue(w, loop, true);
        await Until(() => p.Plays == before + 1 && q.Status == Playback.Playing, "deferred restores are kept until idle");
        p.Reading = null;
    }

    private static async Task VerifyRollback(CueWindow w, string data)
    {
        var old = Draft(); old.PanicModifiers = 7; old.PanicKey = 135;
        await Save(w, old);
        const int reservation = 0xBFFC;
        Require(RegisterHotKey(w.Handle, reservation, 7, 134), "test reserves an independent chord");
        try
        {
            var conflict = Draft(); conflict.TopMost = false; conflict.PanicModifiers = 7; conflict.PanicKey = 134;
            try { await Save(w, conflict); throw new InvalidOperationException("reserved chord was saved"); }
            catch (CueException) { }
            Require(w.TopMost && (bool)Field(w, "panicRegistered") && AppPreferences.Load(data).PanicKey == 135, "failed hotkey registration restores the prior chord and keeps settings");
        }
        finally { UnregisterHotKey(w.Handle, reservation); }
        string preferencesFile = Path.Combine(data, AppPreferences.FileName);
        string routeFile = Path.Combine(data, AudioRouting.Configuration);
        File.Delete(preferencesFile);
        Directory.CreateDirectory(preferencesFile);
        try
        {
            var writeFails = Draft(); writeFails.TopMost = false; writeFails.Routing.StreamDevice = AudioRouting.Default;
            try { await Save(w, writeFails); throw new InvalidOperationException("blocked XML write succeeded"); }
            catch (CueException) { }
            Require(w.TopMost && !File.Exists(routeFile) && ((AppPreferences)Field(w, "preferences")).PanicKey == 135 && (bool)Field(w, "panicRegistered"), "failed XML commit rolls back route file and hotkey");
        }
        finally { Directory.Delete(preferencesFile); }
        await Save(w, Draft());
    }

    private static async Task VerifyCancelledStart(CueWindow window, LocalPlayer local, Cue cue, Player player, Player other)
    {
        var pauseConfirmed = new TaskCompletionSource<bool>();
        player.Status = Playback.Playing;
        other.Status = Playback.Paused;
        int playedBefore = player.Plays;
        player.Pausing = () => pauseConfirmed.Task;
        Queue(window, cue);
        var request = Field(window, "applyingPlayback");
        request.GetType().GetField("Cancelled", Private).SetValue(request, true);
        player.Status = Playback.Paused;
        pauseConfirmed.SetResult(true);
        await Until(() => player.Plays == playedBefore + 1, "cancelled start rolls back the confirmed external pause");
        Require(!local.HasAudibleVoices, "cancelled local start rolls back external media and never plays audio");
        player.Pausing = null;
    }

    private static async Task VerifyPanicDuringPause(CueWindow w, LocalPlayer local, Cue loop, Player p, Player q)
    {
        var entered = new TaskCompletionSource<bool>();
        var finish = new TaskCompletionSource<bool>();
        p.Status = Playback.Playing;
        q.Status = Playback.Paused;
        int before = p.Plays;
        p.Pausing = () => { entered.TrySetResult(true); return finish.Task; };
        Queue(w, loop, true);
        await Until(() => entered.Task.IsCompleted, "exclusive pause request in flight");
        var stop = Stop(w);
        p.Status = Playback.Paused;
        finish.TrySetResult(true);
        await stop;
        Require(p.Plays == before && !local.HasAudibleVoices, "panic invalidates an outstanding pause and cancels the cue start");
        p.Pausing = null;
    }
}
