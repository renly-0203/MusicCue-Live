using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

internal static class HoldChord
{
    internal static bool Matches(Cue cue, Func<int, bool> down)
    {
        return down((int)cue.Key) && ((cue.Modifiers & 1) == 0 || down(0x12))
            && ((cue.Modifiers & 2) == 0 || down(0x11)) && ((cue.Modifiers & 4) == 0 || down(0x10));
    }
}

internal static class AudioSource
{
    internal static double DurationMilliseconds(WaveStream source, string path)
    {
        double duration = source.TotalTime.TotalMilliseconds;
        if (duration > 0 || !string.Equals(Path.GetExtension(path), ".flac", StringComparison.OrdinalIgnoreCase)) return duration;

        // The Windows FLAC source can decode samples while reporting zero duration.
        using (var file = File.OpenRead(path))
        using (var reader = new BinaryReader(file))
        {
            byte[] header = reader.ReadBytes(42);
            if (header.Length != 42 || header[0] != 'f' || header[1] != 'L' || header[2] != 'a' || header[3] != 'C' ||
                (header[4] & 0x7f) != 0 || header[5] != 0 || header[6] != 0 || header[7] != 34) return 0;
            int rate = (header[18] << 12) | (header[19] << 4) | (header[20] >> 4);
            long samples = ((long)(header[21] & 0x0f) << 32) | ((long)header[22] << 24) | ((long)header[23] << 16) |
                ((long)header[24] << 8) | header[25];
            return rate > 0 ? samples * 1000.0 / rate : 0;
        }
    }

    internal static WaveStream Open(string path, bool singleDecoder = false)
    {
        if (!File.Exists(path)) throw new CueException("找不到本地音频，请重新选择文件。");
        if (string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase))
        {
            WaveFileReader wave = null;
            try
            {
                wave = new WaveFileReader(path);
                wave.ToSampleProvider(); // Compressed or unsupported WAV formats still need Media Foundation.
                return wave;
            }
            catch (Exception ex)
            {
                if (wave != null) wave.Dispose();
                if (!(ex is IOException || ex is FormatException || ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException)) throw;
            }
        }
        try { return new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { SingleReaderObject = singleDecoder }); }
        catch (Exception ex)
        {
            if (!(ex is System.Runtime.InteropServices.COMException || ex is IOException || ex is FormatException || ex is InvalidOperationException ||
                ex is NotSupportedException || ex is ArgumentException || ex is DllNotFoundException || ex is EntryPointNotFoundException)) throw;
            throw new CueException("无法解码 " + Path.GetExtension(path).ToUpperInvariant() + " 音频。请检查文件是否损坏，或 Windows 是否缺少对应解码器。", ex);
        }
    }

    // Some Windows FLAC sources do not support reliable seeking. Spool just the requested
    // segment so a long file does not require a proportional managed-memory allocation.
    internal static WaveStream CacheFlacSegment(WaveStream source, TimeSpan start, double endMilliseconds, CancellationToken cancellation)
    {
        var format = source.WaveFormat;
        long firstByte = (long)(format.SampleRate * start.TotalSeconds) * format.BlockAlign;
        long lastByte = endMilliseconds > 0 ? (long)(format.SampleRate * (endMilliseconds / 1000.0)) * format.BlockAlign : long.MaxValue;
        string path = Path.Combine(Path.GetTempPath(), "MusicCue-flac-" + Guid.NewGuid().ToString("N") + ".pcm");
        var temp = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
        try
        {
            var buffer = new byte[65536 - 65536 % format.BlockAlign];
            long position = 0;
            while (position < lastByte)
            {
                cancellation.ThrowIfCancellationRequested();
                int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, lastByte - position));
                if (read <= 0) break;
                int skip = (int)Math.Min(read, Math.Max(0L, firstByte - position));
                if (skip < read) temp.Write(buffer, skip, read - skip);
                position += read;
            }
            if (temp.Length == 0) throw new CueException("无法读取所选 FLAC 片段。");
            temp.Position = 0;
            return new OwnedPcmStream(temp, format);
        }
        catch { temp.Dispose(); throw; }
    }

    private sealed class OwnedPcmStream : RawSourceWaveStream
    {
        private readonly Stream backing;
        internal OwnedPcmStream(Stream backing, WaveFormat format) : base(backing, format) { this.backing = backing; }

        protected override void Dispose(bool disposing)
        {
            try { if (disposing) backing.Dispose(); }
            finally { base.Dispose(disposing); }
        }
    }
}

internal enum SpeechMixMode
{
    Normal = 0,
    Pause = 1,
    Duck = 2
}

internal sealed class AudioVoice : IDisposable
{
    internal const int Rate = 48000;
    internal const double DuckRatio = 0.20;
    private const double PauseFadeDownStep = 1.0 / (0.085 * Rate);
    private const double PauseFadeUpStep = 1.0 / (0.200 * Rate);
    private const double DuckFadeDownStep = (1.0 - DuckRatio) / (0.090 * Rate);
    private const double DuckFadeUpStep = (1.0 - DuckRatio) / (0.240 * Rate);
    internal readonly Cue Cue;
    private readonly SharedAudioStream source;
    private SharedAudioStream.Cursor cursor;
    private readonly long frames;
    private readonly long fadeIn, fadeOut;
    private long position;
    private double speechGain = 1.0;
    private int releaseFrames = -1;
    private int releaseProgress;
    private int panicFrames = -1;
    private int panicProgress;
    private int panicDuration;
    private double panicStart = 1;
    private volatile bool ended;

    internal AudioVoice(Cue cue, SharedAudioStream source, SpeechMixMode initialSpeech = SpeechMixMode.Normal)
    {
        Cue = cue;
        this.source = source;
        frames = source.Frames;
        fadeIn = Math.Min(frames / 2, cue.FadeInMs * Rate / 1000);
        fadeOut = Math.Min(frames / 2, cue.FadeOutMs * Rate / 1000);
        speechGain = initialSpeech == SpeechMixMode.Pause ? 0.0 : (initialSpeech == SpeechMixMode.Duck ? DuckRatio : 1.0);
        cursor = source.Attach();
    }

    internal bool Ended { get { return ended; } }
    internal bool Playing { get { return source.Started && !ended && Volatile.Read(ref releaseFrames) < 0 && Volatile.Read(ref panicFrames) < 0; } }
    internal double Fraction { get { long cycle = source.CycleFrames; return cycle == 0 ? 0 : (double)CurrentFrame(cycle) / cycle; } }
    internal double Position { get { return Cue.StartMilliseconds + CurrentFrame(source.CycleFrames) * 1000.0 / Rate; } }
    private long CurrentFrame(long cycle)
    {
        long current = Volatile.Read(ref position);
        return source.Loop && cycle > 0 ? current % cycle : current;
    }
    internal void Release(int milliseconds) { Interlocked.CompareExchange(ref releaseFrames, milliseconds * Rate / 1000, -1); }
    internal void FadeStop(int milliseconds) { Interlocked.CompareExchange(ref panicFrames, milliseconds * Rate / 1000, -1); }

    internal int Read(float[] buffer, int samples, SpeechMixMode speechMode = SpeechMixMode.Normal)
    {
        if (!source.Started || samples < 2) return 0;
        long remaining = source.Loop ? long.MaxValue : frames - Volatile.Read(ref position);
        int releaseLength = Volatile.Read(ref releaseFrames);
        int panicLength = Volatile.Read(ref panicFrames);
        bool stopping = panicLength >= 0 || releaseLength >= 0;
        if (stopping && speechGain <= 0.0001)
        {
            ended = true;
            return 0;
        }
        if (!stopping && speechMode == SpeechMixMode.Pause && speechGain <= 0.0001)
        {
            speechGain = 0.0;
            return 0;
        }
        if (panicLength >= 0)
        {
            if (panicProgress == 0)
            {
                panicDuration = panicLength;
                if (releaseLength >= 0)
                {
                    int left = releaseLength - releaseProgress;
                    panicDuration = Math.Min(panicDuration, left);
                    if (releaseLength > 0) panicStart = (double)left / releaseLength;
                }
            }
            remaining = Math.Min(remaining, panicDuration - panicProgress);
        }
        else if (releaseLength >= 0) remaining = Math.Min(remaining, releaseLength - releaseProgress);
        else if (speechMode == SpeechMixMode.Pause)
        {
            int pauseRampFrames = Math.Max(1, (int)Math.Ceiling(speechGain / PauseFadeDownStep));
            remaining = Math.Min(remaining, pauseRampFrames);
        }
        if (remaining <= 0 || ended) { ended = true; return 0; }
        int want = (int)Math.Min(samples / 2, remaining) * 2;
        long start;
        int read = source.Read(cursor, buffer, want, out start);
        for (int i = 0; i < read; i += 2)
        {
            if (!stopping)
            {
                if (speechMode == SpeechMixMode.Pause)
                {
                    speechGain = Math.Max(0.0, speechGain - PauseFadeDownStep);
                }
                else if (speechMode == SpeechMixMode.Duck)
                {
                    if (speechGain > DuckRatio) speechGain = Math.Max(DuckRatio, speechGain - DuckFadeDownStep);
                    else if (speechGain < DuckRatio) speechGain = Math.Min(DuckRatio, speechGain + PauseFadeUpStep);
                }
                else if (speechGain < 1.0)
                {
                    double upStep = speechGain < DuckRatio ? PauseFadeUpStep : DuckFadeUpStep;
                    speechGain = Math.Min(1.0, speechGain + upStep);
                }
            }
            long at = start + i / 2;
            double gain = (Cue.VolumePercent / 100.0) * speechGain;
            if (fadeIn > 0 && at < fadeIn) gain *= (double)at / fadeIn;
            if (!source.Loop && fadeOut > 0 && frames - at <= fadeOut) gain *= (double)(frames - at - 1) / fadeOut;
            if (panicLength >= 0) gain *= panicStart * (panicDuration - panicProgress - i / 2 - 1) / panicDuration;
            else if (releaseLength >= 0) gain *= (double)(releaseLength - releaseProgress - i / 2 - 1) / releaseLength;
            buffer[i] *= (float)gain;
            buffer[i + 1] *= (float)gain;
        }
        if (!stopping && speechMode == SpeechMixMode.Pause && speechGain < 0.0001) speechGain = 0.0;
        long next = start + read / 2;
        Volatile.Write(ref position, next);
        if (panicLength >= 0) panicProgress += read / 2;
        else if (releaseLength >= 0) releaseProgress += read / 2;
        bool fadeEnded = panicLength >= 0 ? panicProgress >= panicDuration : releaseLength >= 0 && releaseProgress >= releaseLength;
        ended = read < want || (!source.Loop && next >= frames) || fadeEnded;
        return read;
    }

    public void Dispose()
    {
        var attached = Interlocked.Exchange(ref cursor, null);
        if (attached != null) source.Detach(attached);
    }
}

internal sealed class AudioMix : ISampleProvider, IDisposable
{
    private readonly List<AudioVoice> voices = new List<AudioVoice>();
    private readonly object gate = new object();
    private readonly object renderGate = new object();
    private readonly List<AudioVoice> renderVoices = new List<AudioVoice>();
    private readonly List<AudioVoice> retired = new List<AudioVoice>();
    private bool rendering;
    private int generation;
    private int speechMode;
    private float[] scratch = new float[0];
    private HashSet<Cue> failures;
    private static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(AudioVoice.Rate, 2);
    public WaveFormat WaveFormat { get { return Format; } }

    internal SpeechMixMode SpeechMode { get { return (SpeechMixMode)Volatile.Read(ref speechMode); } }
    internal void SetSpeechMode(SpeechMixMode mode) { Volatile.Write(ref speechMode, (int)mode); }

    internal static bool Same(Cue a, Cue b) { return a.Key == b.Key && a.Modifiers == b.Modifiers; }
    internal bool IsPlaying(Cue cue) { lock (gate) return voices.Any(v => v.Playing && Same(v.Cue, cue)); }
    internal AudioVoice Last { get { lock (gate) return voices.LastOrDefault(v => v.Playing); } }
    internal bool HasVoices { get { lock (gate) return voices.Any(v => !v.Ended); } }
    internal Cue[] PlayingCues() { lock (gate) return voices.Where(v => v.Playing).Select(v => v.Cue).ToArray(); }
    internal double Fraction(Cue cue) { lock (gate) { var v = voices.LastOrDefault(x => x.Playing && Same(x.Cue, cue)); return v == null ? 0 : v.Fraction; } }
    internal void Add(AudioVoice voice) { lock (gate) voices.Add(voice); }
    internal void Release(Cue cue, int? milliseconds = null)
    { lock (gate) foreach (var v in voices.Where(v => Same(v.Cue, cue))) v.Release(milliseconds ?? v.Cue.FadeOutMs); }
    internal void ReleaseAll()
    { lock (gate) foreach (var v in voices) v.Release(v.Cue.FadeOutMs); }
    internal void FadeStop(int milliseconds)
    { lock (gate) foreach (var voice in voices) voice.FadeStop(milliseconds); }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (renderGate)
        {
            ClearSamples(buffer, offset, count);
            if (scratch.Length < count) scratch = new float[count];
            int currentGeneration;
            lock (gate)
            {
                if (voices.Count == 0) return count;
                rendering = true;
                currentGeneration = generation;
                renderVoices.AddRange(voices);
            }
            try
            {
                SpeechMixMode activeSpeech = (SpeechMixMode)Volatile.Read(ref speechMode);
                for (int index = renderVoices.Count - 1; index >= 0; index--)
                {
                    var voice = renderVoices[index];
                    Exception readFailure = null;
                    try
                    {
                        int read = voice.Read(scratch, count, activeSpeech);
                        for (int i = 0; i < read; i++) buffer[offset + i] += scratch[i];
                        if (!voice.Ended) continue;
                    }
                    catch (Exception ex) { readFailure = ex; }
                    lock (gate)
                    {
                        if (!voices.Remove(voice)) continue;
                        if (readFailure != null && voice.Playing)
                        {
                            if (failures == null) failures = new HashSet<Cue>();
                            failures.Add(voice.Cue);
                        }
                        retired.Add(voice);
                    }
                }
                for (int i = offset; i < offset + count; i++) buffer[i] = SoftLimit(buffer[i]);
            }
            finally
            {
                lock (gate)
                {
                    if (generation != currentGeneration) ClearSamples(buffer, offset, count);
                    renderVoices.Clear();
                    // When rendering ends, swap ownership of the retired voices before disposing them.
                    renderVoices.AddRange(retired);
                    retired.Clear();
                    rendering = false;
                }
                foreach (var voice in renderVoices) voice.Dispose();
                renderVoices.Clear();
            }
            return count;
        }
    }

    private static void ClearSamples(float[] buffer, int offset, int count)
    {
        for (int i = 0; i < count; i++) buffer[offset + i] = 0f;
    }

    private static float SoftLimit(float value)
    {
        float amplitude = Math.Abs(value);
        if (amplitude <= .9f) return value;
        float limited = 1f - .01f / (amplitude - .8f);
        return value < 0f ? -limited : limited;
    }

    internal HashSet<Cue> TakeFailures() { lock (gate) { var value = failures; failures = null; return value; } }
    internal void Clear()
    {
        AudioVoice[] dispose = null;
        lock (gate)
        {
            generation++;
            failures = null;
            if (rendering)
            {
                foreach (var voice in voices) voice.Release(0);
                retired.AddRange(voices);
            }
            else if (voices.Count > 0) dispose = voices.ToArray();
            voices.Clear();
        }
        if (dispose != null) foreach (var voice in dispose) voice.Dispose();
    }
    public void Dispose() { Clear(); }
}

internal sealed class WaveformData
{
    internal readonly double Duration;
    internal readonly float[] Peaks;
    private WaveformData(double duration, float[] peaks) { Duration = duration; Peaks = peaks; }

    internal static WaveformData Read(string file, int bins, CancellationToken token, bool requirePlayableAudio = false)
    {
        token.ThrowIfCancellationRequested();
        using (var stream = AudioSource.Open(file))
        {
            var reader = stream.ToSampleProvider();
            if (requirePlayableAudio && (reader.WaveFormat.Channels < 1 || reader.WaveFormat.Channels > 2))
                throw new CueException("本地混音支持单声道或双声道音频。");
            double duration = AudioSource.DurationMilliseconds(stream, file);
            long samples = Math.Max(1, (long)(duration * reader.WaveFormat.SampleRate * reader.WaveFormat.Channels / 1000.0));
            var peaks = new float[bins];
            var buffer = new float[8192];
            long total = 0;
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                for (int i = 0; i < read; i++)
                {
                    int bin = (int)Math.Min(bins - 1, (total + i) * bins / samples);
                    peaks[bin] = Math.Max(peaks[bin], Math.Min(1, Math.Abs(buffer[i])));
                }
                total += read;
            }
            if (requirePlayableAudio && total == 0) throw new InvalidDataException("音频文件没有可解码的样本。");
            return new WaveformData(duration, peaks);
        }
    }
}
