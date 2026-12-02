using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

// One decoder per trigger. Render threads share sample blocks but never share a read cursor.
internal sealed class SharedAudioStream : IDisposable
{
    internal const int BlockSamples = 4096;
    internal const int MaxBufferedBlocks = 96;
    private const int BlockFrames = BlockSamples / 2;
    private readonly object gate = new object();
    private readonly WaveStream source;
    private ISampleProvider reader;
    private readonly TimeSpan startTime;
    internal readonly bool Loop;
    private long segmentFramesRead;
    private long cycleFrames;
    private readonly List<Cursor> consumers;
    private readonly float[][] blocks;
    private readonly bool singleConsumer;
    private float[] spare;
    private long head, decoded;
    private bool ownerReleased, eof;
    private ExceptionDispatchInfo readError;
    private int started;

    internal sealed class Cursor { internal long Frame; }

    private SharedAudioStream(WaveStream source, ISampleProvider reader, long frames, int outputs, TimeSpan startTime, bool loop)
    {
        this.source = source;
        this.reader = reader;
        this.startTime = startTime;
        Loop = loop;
        Frames = frames;
        cycleFrames = frames;
        singleConsumer = outputs == 1;
        consumers = new List<Cursor>(outputs);
        blocks = new float[singleConsumer ? 1 : MaxBufferedBlocks][];
    }

    internal long Frames { get; private set; }
    internal long CycleFrames { get { return Volatile.Read(ref cycleFrames); } }
    internal bool Started { get { return Volatile.Read(ref started) != 0; } }
    internal void Start() { Volatile.Write(ref started, 1); }

    internal static SharedAudioStream Open(Cue cue, int outputs, CancellationToken cancellation = default(CancellationToken))
    {
        var source = AudioSource.Open(cue.LocalFile, singleDecoder: true);
        try
        {
            double duration = AudioSource.DurationMilliseconds(source, cue.LocalFile);
            bool fallbackFlac = source.TotalTime.TotalMilliseconds <= 0 &&
                string.Equals(System.IO.Path.GetExtension(cue.LocalFile), ".flac", StringComparison.OrdinalIgnoreCase);
            if ((!fallbackFlac || duration > 0) && cue.StartMilliseconds >= duration)
                throw new CueException("片段范围超出音频时长：" + Cue.FormatTime((long)duration));
            if (cue.StopMilliseconds <= cue.StartMilliseconds) throw new CueException("结束点须晚于起点。");

            double end = cue.StopMilliseconds.HasValue ? (duration > 0 ? Math.Min(duration, cue.StopMilliseconds.Value) : cue.StopMilliseconds.Value) : duration;
            var startTime = TimeSpan.FromMilliseconds(cue.StartMilliseconds);
            long frames = (long)Math.Round((end - cue.StartMilliseconds) * AudioVoice.Rate / 1000.0);
            if (fallbackFlac && (cue.Loop || cue.StartMilliseconds > 0 || duration <= 0))
            {
                var decodedSource = AudioSource.CacheFlacSegment(source, startTime, end, cancellation);
                source.Dispose();
                source = decodedSource;
                startTime = TimeSpan.Zero;
                frames = (long)Math.Round(source.TotalTime.TotalSeconds * AudioVoice.Rate);
            }
            else if (startTime != TimeSpan.Zero) source.CurrentTime = startTime;
            cancellation.ThrowIfCancellationRequested();
            var stream = new SharedAudioStream(source, BuildReader(source), frames, outputs, startTime, cue.Loop);
            stream.DecodeBlock();
            return stream;
        }
        catch { source.Dispose(); throw; }
    }

    private static ISampleProvider BuildReader(WaveStream source)
    {
        ISampleProvider input = source.ToSampleProvider();
        if (input.WaveFormat.Channels == 1) input = new MonoToStereoSampleProvider(input);
        if (input.WaveFormat.Channels != 2) throw new CueException("本地混音支持单声道或双声道音频。");
        return input.WaveFormat.SampleRate == AudioVoice.Rate ? input : new WdlResamplingSampleProvider(input, AudioVoice.Rate);
    }

    internal Cursor Attach()
    {
        lock (gate)
        {
            if (ownerReleased || Started || (singleConsumer && consumers.Count != 0)) throw new InvalidOperationException();
            var cursor = new Cursor();
            consumers.Add(cursor);
            return cursor;
        }
    }

    internal int Read(Cursor cursor, float[] buffer, int samples, out long firstFrame)
    {
        lock (gate)
        {
            // If an output fell behind the bounded queue, restart it at the oldest retained block.
            cursor.Frame = Math.Max(cursor.Frame, head);
            firstFrame = cursor.Frame;
            if (readError != null) readError.Throw();
            int written = 0;
            try
            {
                while (written < samples)
                {
                    if (cursor.Frame == decoded)
                    {
                        if (eof || (!Loop && decoded >= Frames)) break;
                        if (singleConsumer)
                        {
                            int requested = Loop ? (samples - written) & ~1 : (int)Math.Min((samples - written) / 2, Frames - decoded) * 2;
                            int count = ReadContinuous(buffer, written, requested);
                            decoded += count / 2;
                            cursor.Frame = head = decoded;
                            written += count;
                            if (!Loop) eof = count < requested;
                            break;
                        }

                        DecodeBlock();
                        if (cursor.Frame == decoded) break;
                    }
                    int countToCopy = (int)Math.Min(Math.Min(decoded - cursor.Frame, BlockFrames - cursor.Frame % BlockFrames),
                        (samples - written) / 2) * 2;
                    if (countToCopy == 0) break;
                    Array.Copy(blocks[Slot(cursor.Frame)], (int)(cursor.Frame % BlockFrames) * 2, buffer, written, countToCopy);
                    written += countToCopy;
                    cursor.Frame += countToCopy / 2;
                    Trim();
                }
            }
            catch (Exception error)
            {
                readError = ExceptionDispatchInfo.Capture(error);
                throw;
            }
            return written;
        }
    }

    private int Slot(long position) { return (int)(position / BlockFrames % blocks.Length); }

    private void DecodeBlock()
    {
        int requested = Loop ? BlockSamples : (int)Math.Min(BlockFrames, Frames - decoded) * 2;
        if (requested <= 0) { eof = true; return; }
        if (decoded - head >= (long)blocks.Length * BlockFrames) DropHead();
        var samples = spare ?? new float[BlockSamples];
        spare = null;
        int read = ReadContinuous(samples, 0, requested);
        if (!Loop) eof = read < requested || decoded + read / 2 >= Frames;
        if (read == 0) return;
        blocks[Slot(decoded)] = samples;
        decoded += read / 2;
    }

    // Absolute frame indices stay monotonic across restarts so all consumers see the same seam.
    private int ReadContinuous(float[] buffer, int offset, int count)
    {
        if (!Loop) return ReadSamples(buffer, offset, count);
        if (Frames <= 0) { eof = true; return 0; }
        int total = 0, emptyPasses = 0;
        while (total < count)
        {
            int requested = (int)Math.Min((count - total) / 2, Frames - segmentFramesRead) * 2;
            if (requested > 0)
            {
                int read = ReadSamples(buffer, offset + total, requested);
                total += read;
                segmentFramesRead += read / 2;
                if (read > 0) emptyPasses = 0;
                if (read == requested) continue;
                if (segmentFramesRead > 0) Volatile.Write(ref cycleFrames, segmentFramesRead);
                else if (++emptyPasses >= 2) { eof = true; break; }
            }
            source.CurrentTime = startTime;
            // A resampler holds samples from the old segment. Recreate it after each seek.
            if (source.WaveFormat.SampleRate != AudioVoice.Rate) reader = BuildReader(source);
            segmentFramesRead = 0;
        }
        return total;
    }

    private int ReadSamples(float[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read = reader.Read(buffer, offset + total, count - total);
            if (read == 0) break;
            total += read;
        }
        return total & ~1;
    }

    private void Trim()
    {
        long earliest = decoded;
        foreach (var cursor in consumers) earliest = Math.Min(earliest, cursor.Frame);
        while (head < decoded && Math.Min(head + BlockFrames, decoded) <= earliest) DropHead();
    }

    private void DropHead()
    {
        int index = Slot(head);
        if (spare == null) spare = blocks[index];
        blocks[index] = null;
        head = Math.Min(head + BlockFrames, decoded);
    }

    internal void Detach(Cursor cursor)
    {
        bool close;
        lock (gate)
        {
            if (!consumers.Remove(cursor)) return;
            Trim();
            close = ownerReleased && consumers.Count == 0;
        }
        if (close) source.Dispose();
    }

    public void Dispose()
    {
        bool close;
        lock (gate)
        {
            if (ownerReleased) return;
            ownerReleased = true;
            close = consumers.Count == 0;
        }
        if (close) source.Dispose();
    }
}
