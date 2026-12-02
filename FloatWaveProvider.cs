using System;
using NAudio.Wave;

internal sealed class FloatWaveProvider : IWaveProvider
{
    private readonly ISampleProvider source;
    private float[] samples = new float[0];

    internal FloatWaveProvider(ISampleProvider source) { this.source = source; }

    public WaveFormat WaveFormat { get { return source.WaveFormat; } }

    public int Read(byte[] buffer, int offset, int count)
    {
        int requested = count / sizeof(float);
        if (requested == 0) return 0;
        if (samples.Length < requested) samples = new float[requested];
        int size = source.Read(samples, 0, requested) * sizeof(float);
        Buffer.BlockCopy(samples, 0, buffer, offset, size);
        return size;
    }
}
