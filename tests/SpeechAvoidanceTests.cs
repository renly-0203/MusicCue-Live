using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

internal sealed class FakeMicMonitor : IMicrophoneMonitor
{
    public bool IsCapturing { get; private set; }
    public bool IsSpeaking { get; private set; }
    public int LevelPercent { get; private set; }
    public int ThresholdPercent { get; private set; }
    public string ErrorMessage { get; private set; }
    public string ConfiguredDevice { get; private set; }
    public int ConfiguredSensitivity { get; private set; }
    public bool Disposed { get; private set; }
    public event Action StateChanged;

    internal FakeMicMonitor()
    {
        ConfiguredDevice = "";
        ConfiguredSensitivity = 55;
        ThresholdPercent = VoiceDetectorDsp.DbToPercent(VoiceDetectorDsp.SensitivityToDb(55));
    }

    public void Configure(string deviceId, int sensitivity)
    {
        ConfiguredDevice = deviceId ?? "";
        ConfiguredSensitivity = VoiceDetectorDsp.ClampSensitivity(sensitivity);
        ThresholdPercent = VoiceDetectorDsp.DbToPercent(VoiceDetectorDsp.SensitivityToDb(ConfiguredSensitivity));
    }

    public void SetActive(bool active)
    {
        if (Disposed) return;
        IsCapturing = active;
        if (!active)
        {
            IsSpeaking = false;
            LevelPercent = 0;
        }
        RaiseChanged();
    }

    internal void Emit(bool speaking, int level, string error = null)
    {
        IsSpeaking = speaking;
        LevelPercent = level;
        ErrorMessage = error;
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        var handler = StateChanged;
        if (handler != null) handler();
    }

    public void Dispose()
    {
        Disposed = true;
        IsCapturing = false;
        IsSpeaking = false;
    }
}

internal static class SpeechAvoidanceTests
{
    private static int passed;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("SpeechAvoidanceTests failed: " + message);
        passed++;
        Console.WriteLine("PASS " + message);
    }

    private static int Main(string[] args)
    {
        try
        {
            string root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "MusicCueSpeechTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                RunDspChecks();
                RunMixPauseAndDuckChecks(root);
            }
            finally
            {
                if (args.Length == 0 && Directory.Exists(root)) Directory.Delete(root, true);
            }
            Console.WriteLine("PASS " + passed + " standalone speech checks");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    internal static void RunDspChecks()
    {
        var dsp = new VoiceDetectorDsp(55);
        dsp.ConfigureFormat(48000, 1);

        // 1. Short 30 ms keyboard click transient should NOT trigger speech.
        FeedTone(dsp, 48000, 30, 0.28f, 900.0, 1800.0);
        FeedSilence(dsp, 48000, 80);
        Require(!dsp.IsSpeaking, "short 30ms transient click does not trigger speech");

        // 2. High-frequency 8200 Hz mouse/hiss burst should NOT trigger speech.
        FeedTone(dsp, 48000, 220, 0.30f, 8200.0, 9500.0);
        FeedSilence(dsp, 48000, 60);
        Require(!dsp.IsSpeaking, "high-frequency non-vocal noise does not trigger speech");

        // 3. Sustained human vocal-band signal (220 Hz + 950 Hz) triggers within ~100 ms.
        FeedTone(dsp, 48000, 120, 0.12f, 220.0, 950.0);
        Require(dsp.IsSpeaking && dsp.LevelPercent > dsp.ThresholdPercent, "sustained vocal-band signal triggers speech");

        // 4. Natural 500 ms breath pause between words keeps speech active (hangover = 950 ms).
        FeedSilence(dsp, 48000, 500);
        Require(dsp.IsSpeaking, "hangover keeps speech active across 500ms breath pause");

        // 5. After full ~1050 ms total silence, speech releases cleanly.
        FeedSilence(dsp, 48000, 600);
        Require(!dsp.IsSpeaking, "speech releases after ~1s silence");

        // 6. 2-channel XLR audio interface (voice on Ch1, silence on Ch2) via 16-bit PCM & 32-bit float buffers.
        var stereoDsp = new VoiceDetectorDsp(55);
        var pcm16Format = new WaveFormat(48000, 16, 2);
        int frames = 48000 * 120 / 1000;
        byte[] pcm16 = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / 48000.0;
            short ch0 = (short)(Math.Sin(2.0 * Math.PI * 300.0 * t) * 5000);
            BitConverter.GetBytes(ch0).CopyTo(pcm16, i * 4);
            // ch1 remains 0 (unplugged 2nd channel)
        }
        stereoDsp.ProcessWaveBuffer(pcm16, pcm16.Length, pcm16Format);
        Require(stereoDsp.IsSpeaking, "stereo XLR single-channel 16-bit PCM triggers without -6dB loss");

        var floatDsp = new VoiceDetectorDsp(55);
        var floatFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 1);
        int floatFrames = 44100 * 120 / 1000;
        byte[] floatBytes = new byte[floatFrames * 4];
        for (int i = 0; i < floatFrames; i++)
        {
            double t = (double)i / 44100.0;
            float sample = (float)(0.14 * Math.Sin(2.0 * Math.PI * 340.0 * t));
            BitConverter.GetBytes(sample).CopyTo(floatBytes, i * 4);
        }
        floatDsp.ProcessWaveBuffer(floatBytes, floatBytes.Length, floatFormat);
        Require(floatDsp.IsSpeaking, "44.1kHz IEEE float wave buffer triggers speech");
    }

    internal static void RunMixPauseAndDuckChecks(string root)
    {
        string wav = Path.Combine(root, "mix-speech-test.wav");
        int totalFrames = 48000 * 2; // 2.0s constant 0.5 amplitude stereo wave
        using (var writer = new WaveFileWriter(wav, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
        {
            float[] samples = new float[totalFrames * 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = 0.5f;
            writer.WriteSamples(samples, 0, samples.Length);
        }

        var cue = new Cue { LocalFile = wav, VolumePercent = 100, FadeInMs = 0, FadeOutMs = 80, Key = 120, Modifiers = 3 };
        using (var mix = new AudioMix())
        using (var stream = SharedAudioStream.Open(cue, 1))
        {
            var voice = new AudioVoice(cue, stream);
            mix.Add(voice);
            stream.Start();

            float[] buf = new float[2048];
            // Read initial normal block -> amplitude ~0.5
            mix.Read(buf, 0, buf.Length);
            Require(Math.Abs(Peak(buf) - 0.5f) < 0.02f, "normal mix renders full cue amplitude");

            // Switch to Duck -> after ~120ms (6 blocks of 1024 frames = 6144 frames > 4320 ramp), amplitude settles to 0.5 * 0.20 = 0.10
            mix.SetSpeechMode(SpeechMixMode.Duck);
            for (int b = 0; b < 7; b++) mix.Read(buf, 0, buf.Length);
            double posDuringDuck = voice.Position;
            mix.Read(buf, 0, buf.Length);
            Require(Math.Abs(Peak(buf) - 0.10f) < 0.015f && voice.Position > posDuringDuck, "duck mode lowers volume to 20% while keeping playback advancing");

            // Switch to Pause -> ramps down to 0 over ~85ms, then freezes Position completely!
            mix.SetSpeechMode(SpeechMixMode.Pause);
            for (int b = 0; b < 6; b++) mix.Read(buf, 0, buf.Length);
            double frozenPos = voice.Position;
            for (int b = 0; b < 8; b++) mix.Read(buf, 0, buf.Length);
            Require(Peak(buf) == 0f && voice.Position == frozenPos && mix.IsPlaying(cue) && mix.HasVoices,
                "pause mode outputs silence, freezes cursor position, and keeps cue marked active");

            // Resume back to Normal -> advances from exact frozenPos and ramps smoothly back to 0.5!
            mix.SetSpeechMode(SpeechMixMode.Normal);
            mix.Read(buf, 0, buf.Length);
            Require(voice.Position > frozenPos && Peak(buf) > 0.01f && Peak(buf) < 0.35f,
                "resuming from speech pause starts from frozen frame with smooth fade-in");
            for (int b = 0; b < 12; b++) mix.Read(buf, 0, buf.Length);
            Require(Math.Abs(Peak(buf) - 0.5f) < 0.02f, "resumed playback reaches full 100% amplitude");

            // Pause again, then Release while paused -> ends immediately without hanging!
            mix.SetSpeechMode(SpeechMixMode.Pause);
            for (int b = 0; b < 6; b++) mix.Read(buf, 0, buf.Length);
            mix.Release(cue);
            mix.Read(buf, 0, buf.Length);
            Require(!mix.HasVoices && !mix.IsPlaying(cue), "releasing a speech-paused cue ends immediately without hanging");
        }
    }

    internal static void VerifyDialogControls(Form host)
    {
        var fakeMic = new FakeMicMonitor();
        var micChoices = new List<AudioDeviceChoice> {
            new AudioDeviceChoice("", "Windows 默认麦克风"),
            new AudioDeviceChoice("usb-mic-1", "USB 电容麦")
        };
        var prefs = new AppPreferences {
            SpeechDetectionEnabled = false,
            SpeechAction = SpeechAction.Duck,
            SpeechMicDevice = "unplugged-mic",
            SpeechSensitivity = 68
        };
        SettingsDraft captured = null;
        using (var dialog = new SettingsDialog(new AudioRouting(), prefs,
            new List<AudioDeviceChoice> { new AudioDeviceChoice("", "不使用此路"), new AudioDeviceChoice(AudioRouting.Default, "Windows 默认输出") },
            false, _ => { }, (m, k) => "", draft => { captured = draft; return Task.FromResult(true); },
            null, micChoices, () => fakeMic))
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = host.Location;
            dialog.Show(host);

            var allControls = AllControls(dialog).ToArray();
            var toggle = allControls.OfType<ModernButton>().Single(b => b.AccessibleName == "说话时自动避让");
            var actionSelect = allControls.OfType<StudioSelect>().Single(s => s.AccessibleName == "人声触发动作");
            var micSelect = allControls.OfType<StudioSelect>().Single(s => s.AccessibleName == "监听麦克风");
            var meter = allControls.OfType<SpeechSensitivityMeter>().Single();

            Require(!toggle.ToggleOn && !actionSelect.Enabled && !micSelect.Enabled && !meter.Enabled && !fakeMic.IsCapturing,
                "speech controls start disabled and mic stays off when toggle is off");
            Require(((AudioDeviceChoice)micSelect.SelectedItem).Id == "unplugged-mic" && actionSelect.SelectedIndex == 1 && meter.Sensitivity == 68,
                "disconnected mic, duck mode, and sensitivity are preserved in settings");

            toggle.PerformClick();
            Require(toggle.ToggleOn && actionSelect.Enabled && micSelect.Enabled && meter.Enabled && fakeMic.IsCapturing,
                "enabling speech toggle activates controls and starts live preview meter");

            fakeMic.Emit(true, 76);
            Application.DoEvents();
            meter.Sensitivity = 72;
            Require(fakeMic.ConfiguredSensitivity == 72, "adjusting sensitivity updates live preview monitor");

            micSelect.SelectedIndex = 1;
            Require(fakeMic.ConfiguredDevice == "usb-mic-1", "selecting microphone reconfigures live preview monitor");

            var saveBtn = allControls.OfType<ModernButton>().Single(b => b.AccessibleName == "保存");
            saveBtn.PerformClick();
            Require(dialog.DialogResult == DialogResult.OK && captured != null && captured.SpeechDetectionEnabled &&
                captured.SpeechAction == SpeechAction.Duck && captured.SpeechMicDevice == "usb-mic-1" && captured.SpeechSensitivity == 72,
                "saving settings captures complete speech avoidance configuration");
        }
        Require(fakeMic.Disposed && !fakeMic.IsCapturing, "closing settings dialog disposes preview microphone monitor");
    }

    internal static async Task VerifyWindowIntegration(string root, Func<object, string, object> getField,
        Action<object, string, object> setField, Func<object, string, object[], object> callMethod,
        Func<CueWindow, SettingsDraft, Task> saveSettings, Func<Func<bool>, string, int, Task> until,
        Func<string, bool> checkExternalPauseAndKeepPaused)
    {
        string data = Path.Combine(root, "speech-window");
        Directory.CreateDirectory(data);
        string wav = Path.Combine(root, "speech-cue.wav");
        using (var writer = new WaveFileWriter(wav, new WaveFormat(48000, 16, 2)))
        {
            byte[] pcm = new byte[48000 * 4]; // 1.0 second stereo 16-bit
            writer.Write(pcm, 0, pcm.Length);
        }

        var fakeMic = new FakeMicMonitor();
        using (var w = new CueWindow(data, true, null, () => fakeMic))
        {
            w.StartPosition = FormStartPosition.Manual;
            w.Location = new Point(-3000, -3000);
            w.ShowInTaskbar = false;
            w.Show();

            var local = (LocalPlayer)getField(w, "local");
            var engineLabel = (Label)getField(w, "engine");

            // Enable SpeechDetection (Pause mode) while NO music is playing -> mic must NOT capture!
            await saveSettings(w, new SettingsDraft {
                Routing = new AudioRouting(),
                PauseExternalOnPlay = true,
                ResumeExternalAfterPlay = true,
                SpeechDetectionEnabled = true,
                SpeechAction = SpeechAction.Pause,
                SpeechMicDevice = "usb-mic-1",
                SpeechSensitivity = 60,
                TopMost = false
            });
            Require(!fakeMic.IsCapturing && local.SpeechMode == SpeechMixMode.Normal,
                "enabling speech detection while idle does not capture microphone");

            // Start a loop cue -> mic starts capturing automatically!
            var loopCue = new Cue { LocalFile = wav, Key = 120, Modifiers = 3, Loop = true, StopMilliseconds = 800, FadeInMs = 0, FadeOutMs = 60 };
            callMethod(w, "QueuePlayback", new object[] { loopCue, true });
            await until(() => local.IsPlayingCue(loopCue) && fakeMic.IsCapturing, "playback activates microphone monitor", 3000);

            // Simulate speaking -> LocalPlayer switches to SpeechMixMode.Pause and freezes progress!
            fakeMic.Emit(true, 80);
            await until(() => local.SpeechMode == SpeechMixMode.Pause, "speaking switches local player to Pause mode", 1500);
            await Task.Delay(130); // allow 85ms pause ramp to complete
            double pausedPos = local.Position;
            await Task.Delay(120);
            Require(Math.Abs(local.Position - pausedPos) < 5.0 && local.IsPlayingCue(loopCue),
                "speech pause freezes local playback position without ending cue");

            // Switch live to Duck mode while still speaking -> LocalPlayer switches to Duck and resumes advancing!
            await saveSettings(w, new SettingsDraft {
                Routing = new AudioRouting(),
                PauseExternalOnPlay = true,
                ResumeExternalAfterPlay = true,
                SpeechDetectionEnabled = true,
                SpeechAction = SpeechAction.Duck,
                SpeechMicDevice = "usb-mic-1",
                SpeechSensitivity = 60,
                TopMost = false
            });
            await until(() => local.SpeechMode == SpeechMixMode.Duck, "switching setting to Duck updates active playback immediately", 1500);
            await until(() => local.Position > pausedPos + 20 || local.Position < pausedPos - 20, "duck mode resumes cursor advancement", 1500);

            // Stop speaking -> returns to Normal!
            fakeMic.Emit(false, 8);
            await until(() => local.SpeechMode == SpeechMixMode.Normal, "stopping speech restores Normal mix mode", 1500);

            // Toggle off cue -> after ~650ms idle grace, microphone is released automatically!
            callMethod(w, "QueuePlayback", new object[] { loopCue, true });
            await until(() => !local.HasAudibleVoices, "loop cue fades out", 2000);
            await until(() => !fakeMic.IsCapturing, "microphone monitor releases automatically after playback ends", 2000);
            Require(engineLabel != null, "window integration completed cleanly");
            await (Task)callMethod(w, "Shutdown", new object[0]);
        }
        Require(fakeMic.Disposed, "closing main window disposes microphone monitor");
        if (checkExternalPauseAndKeepPaused != null) checkExternalPauseAndKeepPaused("ok");
    }

    private static void FeedTone(VoiceDetectorDsp dsp, int rate, int durationMs, float amplitude, double freq1, double freq2)
    {
        int count = rate * durationMs / 1000;
        float[] samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            double t = (double)i / rate;
            samples[i] = (float)(amplitude * (0.65 * Math.Sin(2.0 * Math.PI * freq1 * t) + 0.35 * Math.Sin(2.0 * Math.PI * freq2 * t)));
        }
        dsp.ProcessMonoSamples(samples, 0, count);
    }

    private static void FeedSilence(VoiceDetectorDsp dsp, int rate, int durationMs)
    {
        int count = rate * durationMs / 1000;
        dsp.ProcessMonoSamples(new float[count], 0, count);
    }

    private static float Peak(float[] samples)
    {
        float max = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            float abs = Math.Abs(samples[i]);
            if (abs > max) max = abs;
        }
        return max;
    }

    private static IEnumerable<Control> AllControls(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var sub in AllControls(child)) yield return sub;
        }
    }
}
