using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

public enum SpeechAction
{
    Pause = 0,
    Duck = 1
}

internal sealed class VoiceDetectorDsp
{
    private const double MinMeterDb = -60.0;
    private const double MaxMeterDb = -8.0;
    private const double HysteresisDb = 3.5;
    private const int AttackFramesRequired = 4;
    private const int HangoverMilliseconds = 950;

    private int sampleRate = 48000;
    private int channels = 1;
    private int frameSamples = 960;
    private double hpAlpha = 0.989;
    private double lpAlpha = 0.320;

    private int sensitivity = 55;
    private double thresholdDb = SensitivityToDb(55);
    private int thresholdPercent = DbToPercent(SensitivityToDb(55));

    private double prevRaw;
    private double prevHp;
    private double lpState;
    private double sumHpSq;
    private double sumBandSq;
    private int zeroCrossings;
    private int samplesInFrame;

    private int attackScore;
    private int hangoverMs;
    private bool speaking;
    private double smoothedPercent;

    internal VoiceDetectorDsp(int initialSensitivity = 55)
    {
        ConfigureFormat(48000, 1);
        SetSensitivity(initialSensitivity);
    }

    internal int Sensitivity { get { return sensitivity; } }
    internal bool IsSpeaking { get { return speaking; } }
    internal int LevelPercent { get { return (int)Math.Round(smoothedPercent); } }
    internal int ThresholdPercent { get { return thresholdPercent; } }

    internal static int ClampSensitivity(int value)
    {
        return Math.Max(1, Math.Min(100, value));
    }

    internal static double SensitivityToDb(int value)
    {
        int clamped = ClampSensitivity(value);
        return -16.0 - (clamped - 1) * (36.0 / 99.0);
    }

    internal static int DbToPercent(double db)
    {
        double normalized = (db - MinMeterDb) * 100.0 / (MaxMeterDb - MinMeterDb);
        return Math.Max(0, Math.Min(100, (int)Math.Round(normalized)));
    }

    internal void SetSensitivity(int value)
    {
        sensitivity = ClampSensitivity(value);
        thresholdDb = SensitivityToDb(sensitivity);
        thresholdPercent = DbToPercent(thresholdDb);
    }

    internal void ConfigureFormat(int rate, int channelCount)
    {
        sampleRate = Math.Max(8000, Math.Min(192000, rate));
        channels = Math.Max(1, Math.Min(16, channelCount));
        frameSamples = Math.Max(64, sampleRate * 20 / 1000);
        double dt = 1.0 / sampleRate;
        double rcHp = 1.0 / (2.0 * Math.PI * 85.0);
        double rcLp = 1.0 / (2.0 * Math.PI * 3600.0);
        hpAlpha = rcHp / (rcHp + dt);
        lpAlpha = dt / (rcLp + dt);
        Reset();
    }

    internal void Reset()
    {
        prevRaw = 0;
        prevHp = 0;
        lpState = 0;
        sumHpSq = 0;
        sumBandSq = 0;
        zeroCrossings = 0;
        samplesInFrame = 0;
        attackScore = 0;
        hangoverMs = 0;
        speaking = false;
        smoothedPercent = 0;
    }

    internal bool ProcessMonoSamples(float[] samples, int offset, int count)
    {
        bool changed = false;
        int end = offset + count;
        for (int i = offset; i < end; i++)
        {
            if (PushMonoSample(samples[i])) changed = true;
        }
        return changed;
    }

    internal bool ProcessInterleavedFloat(float[] samples, int frameCount)
    {
        bool changed = false;
        int index = 0;
        for (int frame = 0; frame < frameCount; frame++)
        {
            float dominant = 0f;
            float maxAbs = -1f;
            for (int ch = 0; ch < channels; ch++)
            {
                float s = samples[index++];
                float abs = Math.Abs(s);
                if (abs > maxAbs) { maxAbs = abs; dominant = s; }
            }
            if (PushMonoSample(dominant)) changed = true;
        }
        return changed;
    }

    internal bool ProcessWaveBuffer(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        if (buffer == null || bytesRecorded <= 0 || format == null) return false;
        int chCount = Math.Max(1, format.Channels);
        if (sampleRate != format.SampleRate || channels != chCount)
            ConfigureFormat(format.SampleRate, chCount);

        bool changed = false;
        var encoding = format.Encoding;
        int bits = format.BitsPerSample;

        // Extensible WASAPI capture formats commonly wrap IEEE float (32-bit) or PCM (16/24/32-bit).
        bool isFloat = encoding == WaveFormatEncoding.IeeeFloat;
        if (encoding == WaveFormatEncoding.Extensible && format is WaveFormatExtensible)
        {
            var ext = (WaveFormatExtensible)format;
            if (ext.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT) isFloat = true;
        }

        if (isFloat && bits == 32)
        {
            int frameStride = chCount * 4;
            int frames = bytesRecorded / frameStride;
            for (int f = 0; f < frames; f++)
            {
                int baseOffset = f * frameStride;
                float dominant = 0f;
                float maxAbs = -1f;
                for (int c = 0; c < chCount; c++)
                {
                    float s = BitConverter.ToSingle(buffer, baseOffset + c * 4);
                    if (float.IsNaN(s) || float.IsInfinity(s)) s = 0f;
                    float abs = Math.Abs(s);
                    if (abs > maxAbs) { maxAbs = abs; dominant = s; }
                }
                if (PushMonoSample(dominant)) changed = true;
            }
        }
        else if (bits == 16)
        {
            int frameStride = chCount * 2;
            int frames = bytesRecorded / frameStride;
            for (int f = 0; f < frames; f++)
            {
                int baseOffset = f * frameStride;
                float dominant = 0f;
                float maxAbs = -1f;
                for (int c = 0; c < chCount; c++)
                {
                    short raw = BitConverter.ToInt16(buffer, baseOffset + c * 2);
                    float s = raw / 32768f;
                    float abs = Math.Abs(s);
                    if (abs > maxAbs) { maxAbs = abs; dominant = s; }
                }
                if (PushMonoSample(dominant)) changed = true;
            }
        }
        else if (bits == 24)
        {
            int frameStride = chCount * 3;
            int frames = bytesRecorded / frameStride;
            for (int f = 0; f < frames; f++)
            {
                int baseOffset = f * frameStride;
                float dominant = 0f;
                float maxAbs = -1f;
                for (int c = 0; c < chCount; c++)
                {
                    int o = baseOffset + c * 3;
                    int sample24 = (buffer[o] << 8) | (buffer[o + 1] << 16) | (buffer[o + 2] << 24);
                    float s = sample24 / 2147483648f;
                    float abs = Math.Abs(s);
                    if (abs > maxAbs) { maxAbs = abs; dominant = s; }
                }
                if (PushMonoSample(dominant)) changed = true;
            }
        }
        else if (bits == 32)
        {
            int frameStride = chCount * 4;
            int frames = bytesRecorded / frameStride;
            for (int f = 0; f < frames; f++)
            {
                int baseOffset = f * frameStride;
                float dominant = 0f;
                float maxAbs = -1f;
                for (int c = 0; c < chCount; c++)
                {
                    int raw = BitConverter.ToInt32(buffer, baseOffset + c * 4);
                    float s = raw / 2147483648f;
                    float abs = Math.Abs(s);
                    if (abs > maxAbs) { maxAbs = abs; dominant = s; }
                }
                if (PushMonoSample(dominant)) changed = true;
            }
        }
        return changed;
    }

    private bool PushMonoSample(float raw)
    {
        double x = Math.Max(-1.0, Math.Min(1.0, raw));
        double hp = hpAlpha * (prevHp + x - prevRaw);
        prevRaw = x;
        if ((hp > 0.0004 && prevHp < -0.0004) || (hp < -0.0004 && prevHp > 0.0004))
            zeroCrossings++;
        prevHp = hp;

        lpState += lpAlpha * (hp - lpState);
        sumHpSq += hp * hp;
        sumBandSq += lpState * lpState;
        samplesInFrame++;

        if (samplesInFrame < frameSamples) return false;
        return CompleteFrame();
    }

    private bool CompleteFrame()
    {
        double count = samplesInFrame;
        double rmsFull = Math.Sqrt(sumHpSq / count);
        double rmsBand = Math.Sqrt(sumBandSq / count);
        double frameSeconds = count / sampleRate;
        double zcrHz = frameSeconds > 0 ? (zeroCrossings * 0.5) / frameSeconds : 0;

        sumHpSq = 0;
        sumBandSq = 0;
        zeroCrossings = 0;
        samplesInFrame = 0;

        double db = 20.0 * Math.Log10(Math.Max(rmsBand, 1e-6));
        int rawPercent = DbToPercent(db);
        if (rawPercent >= smoothedPercent)
            smoothedPercent = smoothedPercent * 0.35 + rawPercent * 0.65;
        else
            smoothedPercent = smoothedPercent * 0.80 + rawPercent * 0.20;

        double effectiveThreshold = speaking ? thresholdDb - HysteresisDb : thresholdDb;
        double bandRatio = rmsFull > 1e-5 ? rmsBand / rmsFull : 0.0;
        bool voicedFrame = db >= effectiveThreshold && bandRatio >= 0.45 && zcrHz <= 4600.0;

        bool wasSpeaking = speaking;
        int frameMs = Math.Max(10, (int)Math.Round(frameSeconds * 1000.0));
        if (voicedFrame)
        {
            if (!speaking)
            {
                attackScore++;
                if (attackScore >= AttackFramesRequired)
                {
                    speaking = true;
                    hangoverMs = HangoverMilliseconds;
                }
            }
            else
            {
                hangoverMs = HangoverMilliseconds;
            }
        }
        else
        {
            if (!speaking)
            {
                if (attackScore > 0) attackScore--;
            }
            else
            {
                hangoverMs -= frameMs;
                if (hangoverMs <= 0)
                {
                    speaking = false;
                    attackScore = 0;
                    hangoverMs = 0;
                }
            }
        }
        return speaking != wasSpeaking;
    }

    private static class AudioMediaSubtypes
    {
        internal static readonly Guid MEDIASUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00aa00389b71");
    }
}

internal interface IMicrophoneMonitor : IDisposable
{
    bool IsCapturing { get; }
    bool IsSpeaking { get; }
    int LevelPercent { get; }
    int ThresholdPercent { get; }
    string ErrorMessage { get; }
    event Action StateChanged;
    void Configure(string deviceId, int sensitivity);
    void SetActive(bool active);
}

internal sealed class WasapiMicrophoneMonitor : IMicrophoneMonitor
{
    internal const string DefaultDevice = "";
    private readonly object lifecycleGate = new object();
    private readonly object dspGate = new object();
    private readonly VoiceDetectorDsp dsp = new VoiceDetectorDsp();
    private WasapiCapture capture;
    private MMDevice openedDevice;
    private string targetDeviceId = DefaultDevice;
    private string activeDeviceId = DefaultDevice;
    private bool wantedActive;
    private bool disposed;
    private volatile bool isCapturing;
    private volatile bool isSpeaking;
    private volatile int levelPercent;
    private volatile int thresholdPercent = VoiceDetectorDsp.DbToPercent(VoiceDetectorDsp.SensitivityToDb(55));
    private volatile string errorMessage;

    public bool IsCapturing { get { return isCapturing; } }
    public bool IsSpeaking { get { return isSpeaking; } }
    public int LevelPercent { get { return levelPercent; } }
    public int ThresholdPercent { get { return thresholdPercent; } }
    public string ErrorMessage { get { return errorMessage; } }
    public event Action StateChanged;

    internal static List<AudioDeviceChoice> Devices()
    {
        var list = new List<AudioDeviceChoice> { new AudioDeviceChoice(DefaultDevice, "Windows 默认麦克风") };
        using (var enumerator = new MMDeviceEnumerator())
        {
            foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (endpoint) list.Add(new AudioDeviceChoice(endpoint.ID, endpoint.FriendlyName));
            }
        }
        return list;
    }

    public void Configure(string deviceId, int sensitivity)
    {
        string normalized = string.IsNullOrWhiteSpace(deviceId) ? DefaultDevice : deviceId.Trim();
        bool reopen = false;
        lock (dspGate)
        {
            dsp.SetSensitivity(sensitivity);
            thresholdPercent = dsp.ThresholdPercent;
        }
        lock (lifecycleGate)
        {
            if (disposed) return;
            if (!string.Equals(targetDeviceId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                targetDeviceId = normalized;
                reopen = wantedActive;
            }
            else if (wantedActive && (!isCapturing || !string.Equals(activeDeviceId, normalized, StringComparison.OrdinalIgnoreCase)) && errorMessage != null)
            {
                reopen = true;
            }
        }
        if (reopen) RestartCapture();
    }

    public void SetActive(bool active)
    {
        bool start = false;
        bool stop = false;
        lock (lifecycleGate)
        {
            if (disposed) return;
            if (wantedActive == active && (active ? isCapturing : !isCapturing)) return;
            wantedActive = active;
            if (active) start = true;
            else stop = true;
        }
        if (start) RestartCapture();
        else if (stop) StopCaptureInternal(clearError: true);
    }

    private void RestartCapture()
    {
        StopCaptureInternal(clearError: true);
        string requestedId;
        lock (lifecycleGate)
        {
            if (disposed || !wantedActive) return;
            requestedId = targetDeviceId;
        }

        MMDevice device = null;
        WasapiCapture nextCapture = null;
        try
        {
            using (var enumerator = new MMDeviceEnumerator())
            {
                if (string.IsNullOrEmpty(requestedId))
                {
                    if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications) &&
                        !enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia))
                        throw new InvalidOperationException("未检测到可用的麦克风设备。");
                    device = enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                        ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                        : enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                }
                else
                {
                    device = enumerator.GetDevice(requestedId);
                    if (device == null || device.State != DeviceState.Active)
                        throw new InvalidOperationException("所选麦克风已断开，请在设置中重新选择。");
                }
            }

            try
            {
                nextCapture = new WasapiCapture(device, false, 30);
            }
            catch (Exception ex)
            {
                if (!(ex is COMException || ex is ArgumentException || ex is NotSupportedException || ex is InvalidOperationException)) throw;
                nextCapture = new WasapiCapture(device, true, 40);
            }

            lock (dspGate)
            {
                dsp.ConfigureFormat(nextCapture.WaveFormat.SampleRate, nextCapture.WaveFormat.Channels);
                levelPercent = 0;
                isSpeaking = false;
            }

            nextCapture.DataAvailable += OnDataAvailable;
            nextCapture.RecordingStopped += OnRecordingStopped;
            nextCapture.StartRecording();

            bool discard = false;
            lock (lifecycleGate)
            {
                if (disposed || !wantedActive || !string.Equals(targetDeviceId, requestedId, StringComparison.OrdinalIgnoreCase))
                {
                    discard = true;
                }
                else
                {
                    capture = nextCapture;
                    openedDevice = device;
                    activeDeviceId = requestedId;
                    isCapturing = true;
                    errorMessage = null;
                }
            }
            if (discard)
            {
                SafeDisposeCapture(nextCapture, device);
                return;
            }
            NotifyStateChanged();
        }
        catch (UnauthorizedAccessException)
        {
            SafeDisposeCapture(nextCapture, device);
            RecordFailure("麦克风访问被拒绝，请在 Windows 隐私设置中允许桌面应用访问麦克风。");
        }
        catch (InvalidOperationException ex)
        {
            SafeDisposeCapture(nextCapture, device);
            RecordFailure(ex.Message);
        }
        catch (COMException ex)
        {
            SafeDisposeCapture(nextCapture, device);
            string msg = ex.HResult == unchecked((int)0x80070005)
                ? "麦克风访问被拒绝，请在 Windows 隐私设置中允许桌面应用访问麦克风。"
                : "无法打开麦克风，请检查麦克风连接或系统隐私权限。";
            RecordFailure(msg);
        }
        catch (Exception)
        {
            SafeDisposeCapture(nextCapture, device);
            RecordFailure("无法启动麦克风监听，请检查音频输入设备。");
        }
    }

    private void RecordFailure(string message)
    {
        lock (dspGate)
        {
            dsp.Reset();
            isSpeaking = false;
            levelPercent = 0;
        }
        lock (lifecycleGate)
        {
            isCapturing = false;
            errorMessage = message;
        }
        NotifyStateChanged();
    }

    private void OnDataAvailable(object sender, WaveInEventArgs e)
    {
        if (!isCapturing) return;
        var source = sender as WasapiCapture;
        if (source == null) return;
        bool speakingChanged;
        int prevLevel = levelPercent;
        int newLevel;
        lock (dspGate)
        {
            speakingChanged = dsp.ProcessWaveBuffer(e.Buffer, e.BytesRecorded, source.WaveFormat);
            isSpeaking = dsp.IsSpeaking;
            newLevel = dsp.LevelPercent;
            levelPercent = newLevel;
        }
        if (speakingChanged || Math.Abs(newLevel - prevLevel) >= 2)
            NotifyStateChanged();
    }

    private void OnRecordingStopped(object sender, StoppedEventArgs e)
    {
        WasapiCapture stopped = null;
        MMDevice device = null;
        bool unexpected = false;
        lock (lifecycleGate)
        {
            if (ReferenceEquals(sender, capture))
            {
                stopped = capture;
                device = openedDevice;
                capture = null;
                openedDevice = null;
                activeDeviceId = null;
                isCapturing = false;
                unexpected = wantedActive && !disposed;
                if (unexpected && e.Exception != null)
                    errorMessage = "麦克风连接已中断，已自动恢复正常播放。";
            }
        }
        if (stopped != null) SafeDisposeCapture(stopped, device);
        bool resetState = false;
        lock (dspGate)
        {
            if (isSpeaking || levelPercent != 0)
            {
                dsp.Reset();
                isSpeaking = false;
                levelPercent = 0;
                resetState = true;
            }
        }
        if (unexpected || resetState) NotifyStateChanged();
    }

    private void StopCaptureInternal(bool clearError)
    {
        WasapiCapture oldCapture;
        MMDevice oldDevice;
        lock (lifecycleGate)
        {
            oldCapture = capture;
            oldDevice = openedDevice;
            capture = null;
            openedDevice = null;
            activeDeviceId = null;
            isCapturing = false;
            if (clearError) errorMessage = null;
        }
        bool wasSpeaking;
        lock (dspGate)
        {
            wasSpeaking = isSpeaking;
            dsp.Reset();
            isSpeaking = false;
            levelPercent = 0;
        }
        if (oldCapture != null) SafeDisposeCapture(oldCapture, oldDevice);
        if (wasSpeaking || oldCapture != null) NotifyStateChanged();
    }

    private void SafeDisposeCapture(WasapiCapture instance, MMDevice device)
    {
        if (instance != null)
        {
            instance.DataAvailable -= OnDataAvailable;
            instance.RecordingStopped -= OnRecordingStopped;
            try { instance.StopRecording(); } catch (Exception) { }
            try { instance.Dispose(); } catch (Exception) { }
        }
        if (device != null)
        {
            try { device.Dispose(); } catch (Exception) { }
        }
    }

    private void NotifyStateChanged()
    {
        var handler = StateChanged;
        if (handler != null)
        {
            try { handler(); } catch (Exception) { }
        }
    }

    public void Dispose()
    {
        lock (lifecycleGate)
        {
            if (disposed) return;
            disposed = true;
            wantedActive = false;
        }
        StopCaptureInternal(clearError: false);
    }
}
