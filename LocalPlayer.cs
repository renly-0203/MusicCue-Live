using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;
using NAudio.CoreAudioApi;
using NAudio.Wave;

public sealed class AudioRouting
{
    public string StreamDevice { get; set; }
    public string MonitorDevice { get; set; }
    public AudioRouting() { StreamDevice = MonitorDevice = ""; }
    internal const string Default = "@default";
    internal const string Configuration = "MusicCue.audio-routing.xml";

    internal static AudioRouting Load(string directory)
    {
        string path = Path.Combine(directory, Configuration);
        if (!File.Exists(path)) return new AudioRouting();
        try
        {
            using (var file = System.Xml.XmlReader.Create(path, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, MaxCharactersInDocument = 65536 }))
                return (AudioRouting)new XmlSerializer(typeof(AudioRouting)).Deserialize(file);
        }
        catch (Exception) { return new AudioRouting(); }
    }

    internal void Save(string directory)
    {
        string path = Path.Combine(directory, Configuration);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp)) new XmlSerializer(typeof(AudioRouting)).Serialize(file, this);
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal string[] Selected()
    {
        var ids = new[] { StreamDevice, MonitorDevice }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return ids.Length == 0 ? new[] { Default } : ids;
    }
}

internal sealed class AudioDeviceChoice
{
    internal readonly string Id, Name;
    internal AudioDeviceChoice(string id, string name) { Id = id; Name = name; }
    public override string ToString() { return Name; }
}

internal sealed class LocalPlayer : IDisposable
{
    private readonly List<Output> outputs = new List<Output>();
    private readonly object speechGate = new object();
    private Output[] speechTargets = new Output[0];
    private int speechMode;
    private AudioRouting routing = new AudioRouting();
    private bool hadPlayback;
    private int playbackGeneration;
    private CancellationTokenSource preparing;
    private bool disposed;
    private readonly Stopwatch idle = new Stopwatch();
    private const int IdleMilliseconds = 1750;
    internal string FilePath { get { var voice = Last; return voice == null ? null : voice.Cue.LocalFile; } }
    internal double Position { get { var voice = Last; return voice == null ? 0 : voice.Position; } }
    internal bool IsPlaying { get { return Last != null; } }
    internal SpeechMixMode SpeechMode { get { return (SpeechMixMode)Volatile.Read(ref speechMode); } }
    internal bool HasAudibleVoices { get { return outputs.Any(output => output.Mix.HasVoices); } }
    internal bool NeedsPolling { get { return outputs.Count > 0; } }
    internal int ActiveOutputs { get { return outputs.Count; } }
    internal bool IsPlayingCue(Cue cue) { return outputs.Any(o => o.Mix.IsPlaying(cue)); }
    internal double Fraction(Cue cue) { return outputs.Count == 0 ? 0 : outputs.Max(o => o.Mix.Fraction(cue)); }
    internal event Action<CueException> Finished;
    internal event Action<Cue, CueException> PlaybackFailed;
    private AudioVoice Last { get { return outputs.Select(x => x.Mix.Last).FirstOrDefault(x => x != null); } }

    private sealed class Output : IDisposable
    {
        internal readonly AudioMix Mix = new AudioMix();
        internal readonly MMDevice Device;
        internal readonly string DeviceId;
        private WasapiOut sink;
        private volatile Exception failure;

        internal Output(MMDevice device, string deviceId)
        {
            Device = device;
            DeviceId = deviceId;
            try
            {
                try { sink = OpenSink(true, 40); }
                catch (Exception ex)
                {
                    if (!(ex is COMException || ex is InvalidOperationException || ex is NotSupportedException || ex is ArgumentException)) throw;
                    sink = OpenSink(false, 60);
                }
            }
            catch { Mix.Dispose(); throw; }
        }

        private WasapiOut OpenSink(bool eventSync, int latency)
        {
            var output = new WasapiOut(Device, AudioClientShareMode.Shared, eventSync, latency);
            try
            {
                output.Init(new FloatWaveProvider(Mix));
                output.PlaybackStopped += OnPlaybackStopped;
                output.Play();
                return output;
            }
            catch
            {
                output.PlaybackStopped -= OnPlaybackStopped;
                output.Dispose();
                throw;
            }
        }

        private void OnPlaybackStopped(object sender, StoppedEventArgs e) { if (e.Exception != null) failure = e.Exception; }
        internal bool Failed { get { return failure != null; } }
        public void Dispose()
        {
            try
            {
                if (sink != null)
                {
                    sink.PlaybackStopped -= OnPlaybackStopped;
                    sink.Dispose();
                    sink = null;
                }
            }
            finally
            {
                Mix.Dispose();
                Device.Dispose();
            }
        }
    }

    internal static bool Supports(string path)
    {
        switch ((Path.GetExtension(path) ?? "").ToLowerInvariant())
        {
            case ".wav": case ".mp3": case ".m4a": case ".aac": case ".wma": case ".flac": return true;
            default: return false;
        }
    }

    internal static List<AudioDeviceChoice> Devices()
    {
        var result = new List<AudioDeviceChoice> { new AudioDeviceChoice("", "不使用此路"), new AudioDeviceChoice(AudioRouting.Default, "Windows 默认输出") };
        using (var enumerator = new MMDeviceEnumerator())
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (device) result.Add(new AudioDeviceChoice(device.ID, device.FriendlyName));
        return result;
    }

    internal void SetRouting(AudioRouting value)
    {
        playbackGeneration++;
        if (preparing != null) preparing.Cancel();
        CloseOutputs();
        routing = value;
    }

    private void EnsureOutputs()
    {
        var devices = new List<MMDevice>();
        var ids = new List<string>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using (var enumerator = new MMDeviceEnumerator())
            {
                foreach (string selection in routing.Selected())
                {
                    bool systemDefault = selection == AudioRouting.Default;
                    MMDevice device;
                    try
                    {
                        device = systemDefault ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : enumerator.GetDevice(selection);
                    }
                    catch (COMException ex)
                    {
                        if (systemDefault || (ex.HResult != unchecked((int)0x80070490) && ex.HResult != unchecked((int)0x88890004))) throw;
                        throw new CueException("所选音频设备已断开，请重新选择输出。");
                    }
                    devices.Add(device);
                    if (device.State != DeviceState.Active) throw new CueException("所选音频设备已断开，请重新选择输出。");
                    string id = device.ID;
                    if (targets.Add(id)) ids.Add(id);
                    else { devices.RemoveAt(devices.Count - 1); device.Dispose(); }
                }
            }
            if (targets.SetEquals(outputs.Select(o => o.DeviceId)) && outputs.All(o => !o.Failed)) return;
            CloseOutputs();
            for (int i = 0; i < devices.Count; i++)
            {
                var created = new Output(devices[i], ids[i]);
                created.Mix.SetSpeechMode(SpeechMode);
                outputs.Add(created);
                devices[i] = null; // Output owns this device after successful initialization.
            }
            PublishSpeechTargets();
        }
        catch (CueException) { CloseOutputs(); throw; }
        catch (Exception) { CloseOutputs(); throw new CueException("无法打开所选音频输出，请检查设备连接与 Windows 声音设置。"); }
        finally { foreach (var device in devices) if (device != null) device.Dispose(); }
    }

    internal async Task<bool> Restart(Cue cue, Func<bool> cancelled = null)
    {
        if (disposed) throw new ObjectDisposedException("LocalPlayer");
        EnsureOutputs();
        int generation = playbackGeneration;
        int outputCount = outputs.Count;
        SharedAudioStream prepared;
        using (var preparation = new CancellationTokenSource())
        {
            if (preparing != null) preparing.Cancel();
            preparing = preparation;
            try { prepared = await Task.Run(() => SharedAudioStream.Open(cue, outputCount, preparation.Token)); }
            catch (OperationCanceledException) { return false; }
            finally { if (preparing == preparation) preparing = null; }
        }
        var pending = new List<AudioVoice>(outputCount);
        try
        {
            if (generation != playbackGeneration || (cancelled != null && cancelled())) return false;
            SpeechMixMode currentSpeech = SpeechMode;
            for (int i = 0; i < outputCount; i++) pending.Add(new AudioVoice(cue, prepared, currentSpeech));
            if (!cue.Overlay) ReleaseAll();
            else foreach (var output in outputs) output.Mix.Release(cue, 8);
            for (int i = 0; i < outputCount; i++)
            {
                outputs[i].Mix.Add(pending[i]);
                pending[i] = null;
            }
        }
        finally {
            foreach (var voice in pending) if (voice != null) voice.Dispose();
            prepared.Dispose();
        }
        // Publish only after every sink has a voice. An early render callback produces silence.
        prepared.Start();
        hadPlayback = true;
        idle.Reset();
        return true;
    }


    internal void Release(Cue cue) { foreach (var output in outputs) output.Mix.Release(cue); }
    internal void ReleaseAll() { foreach (var output in outputs) output.Mix.ReleaseAll(); }

    internal void Poll()
    {
        bool wasPlaying = IsPlaying;
        HashSet<Cue> failedCues = null;
        foreach (var output in outputs)
        {
            var failures = output.Mix.TakeFailures();
            if (failures == null) continue;
            if (failedCues == null) failedCues = failures;
            else failedCues.UnionWith(failures);
        }
        bool decodeFailure = failedCues != null;
        var decodeError = decodeFailure ? new CueException("音频解码中断。请检查文件，再重新播放。") : null;
        if (decodeFailure && PlaybackFailed != null)
            foreach (var cue in failedCues) PlaybackFailed(cue, decodeError);
        if (outputs.Any(o => o.Failed))
        {
            bool notify = wasPlaying || decodeFailure || hadPlayback;
            var deviceError = wasPlaying ? new CueException("音频输出中断。请检查设备，再重新播放。") : null;
            if (deviceError != null && PlaybackFailed != null)
                foreach (var cue in outputs.SelectMany(output => output.Mix.PlayingCues()).Distinct())
                    PlaybackFailed(cue, deviceError);
            CloseOutputs();
            if (notify && Finished != null) Finished(deviceError ?? decodeError);
            return;
        }
        if (decodeFailure)
        {
            hadPlayback = false;
            if (Finished != null) Finished(decodeError);
        }
        if (outputs.Count == 0) return;
        if (outputs.Any(o => o.Mix.HasVoices)) { idle.Reset(); return; }
        if (!idle.IsRunning) idle.Start();
        if (hadPlayback)
        {
            hadPlayback = false;
            if (Finished != null) Finished(null);
        }
        if (idle.ElapsedMilliseconds >= IdleMilliseconds) CloseOutputs();
    }

    internal void SetSpeechMode(SpeechMixMode mode)
    {
        Output[] targets;
        lock (speechGate)
        {
            Volatile.Write(ref speechMode, (int)mode);
            targets = speechTargets;
        }
        foreach (var output in targets) output.Mix.SetSpeechMode(mode);
    }

    private void PublishSpeechTargets()
    {
        lock (speechGate)
        {
            speechTargets = outputs.ToArray();
            SpeechMixMode current = (SpeechMixMode)Volatile.Read(ref speechMode);
            foreach (var output in speechTargets) output.Mix.SetSpeechMode(current);
        }
    }

    internal void FadeStop(int milliseconds = 40)
    {
        playbackGeneration++;
        if (preparing != null) preparing.Cancel();
        SetSpeechMode(SpeechMixMode.Normal);
        foreach (var output in outputs) output.Mix.FadeStop(milliseconds);
        hadPlayback = false;
    }

    internal void Stop()
    {
        playbackGeneration++;
        if (preparing != null) preparing.Cancel();
        SetSpeechMode(SpeechMixMode.Normal);
        foreach (var output in outputs) output.Mix.Clear();
        hadPlayback = false;
        if (outputs.Count > 0) idle.Restart();
    }

    private void CloseOutputs()
    {
        lock (speechGate) speechTargets = new Output[0];
        foreach (var output in outputs) output.Dispose();
        outputs.Clear();
        hadPlayback = false;
        idle.Reset();
    }

    public void Dispose() { disposed = true; Stop(); CloseOutputs(); }
}
