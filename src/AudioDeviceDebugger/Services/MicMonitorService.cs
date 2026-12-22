using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudioDeviceDebugger.Services;

/// <summary>Describes an active live mic monitoring ("Listen to this device" / sidetone) session.</summary>
public sealed record MicMonitorSessionInfo(
    string MicDeviceId,
    string MicDeviceName,
    string OutputDeviceId,
    string OutputDeviceName,
    float Gain,
    string? FeedbackWarning);

public interface IMicMonitorService : IDisposable
{
    MicMonitorSessionInfo? ActiveSession { get; }
    float Gain { get; set; }

    event EventHandler<MicMonitorSessionInfo?>? SessionChanged;
    event EventHandler<string>? ErrorOccurred;

    /// <summary>Starts low-latency live monitoring from <paramref name="micDeviceId"/> to <paramref name="outputDeviceId"/>.</summary>
    void Start(string micDeviceId, string micDeviceName, string outputDeviceId, string outputDeviceName,
        int outputFormFactor = 0, float gain = MicMonitorHelpers.DefaultGain);

    void Stop();
}

/// <summary>Pure, unit-testable helpers for live mic monitoring (gain clamping, validation, feedback warning).</summary>
public static class MicMonitorHelpers
{
    public const float MinGain = 0f;
    public const float MaxGain = 1.5f;
    public const float DefaultGain = 1.0f;

    public static float ClampGain(float gain) =>
        float.IsNaN(gain) || float.IsInfinity(gain) ? DefaultGain : Math.Clamp(gain, MinGain, MaxGain);

    public static int GainToPercent(float gain) => (int)Math.Round(ClampGain(gain) * 100f);

    public static float PercentToGain(double percent) => ClampGain((float)(percent / 100.0));

    public static void Validate(string micDeviceId, string outputDeviceId)
    {
        if (string.IsNullOrWhiteSpace(micDeviceId))
            throw new ArgumentException("Microphone device ID is required.", nameof(micDeviceId));
        if (string.IsNullOrWhiteSpace(outputDeviceId))
            throw new ArgumentException("Output device ID is required.", nameof(outputDeviceId));
    }

    /// <summary>Warns when routing a microphone to speakers (form factor 1 or speaker/monitor name), which can howl.</summary>
    public static string? BuildFeedbackWarning(string? outputName, int outputFormFactor)
    {
        // Form factor 1 = Speakers, 9 = DigitalAudioDisplayDevice (HDMI/DP monitor speakers).
        bool likelySpeakers = outputFormFactor is 1 or 9
            || (!string.IsNullOrEmpty(outputName)
                && (outputName.Contains("speaker", StringComparison.OrdinalIgnoreCase)
                    || outputName.Contains("monitor", StringComparison.OrdinalIgnoreCase)));

        return likelySpeakers
            ? "Feedback warning: listening to a microphone through speakers can cause loud howling — use headphones or lower the monitor level."
            : null;
    }

    /// <summary>Converts WAVE_FORMAT_EXTENSIBLE to a standard PCM/IEEE-float WaveFormat so NAudio's sample pipeline accepts it.</summary>
    public static WaveFormat ToSampleWaveFormat(WaveFormat format) =>
        format is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat() : format;
}

/// <summary>Lock-free inline gain multiplier for live sidetone volume control.</summary>
public sealed class GainSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private float _gain;

    public GainSampleProvider(ISampleProvider source, float initialGain = MicMonitorHelpers.DefaultGain)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        WaveFormat = source.WaveFormat;
        _gain = MicMonitorHelpers.ClampGain(initialGain);
    }

    public WaveFormat WaveFormat { get; }

    public float Gain
    {
        get => Volatile.Read(ref _gain);
        set => Volatile.Write(ref _gain, MicMonitorHelpers.ClampGain(value));
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        float g = Volatile.Read(ref _gain);
        if (read <= 0 || Math.Abs(g - 1f) < 1e-6f) return read;
        for (int i = 0; i < read; i++)
        {
            buffer[offset + i] = Math.Clamp(buffer[offset + i] * g, -1f, 1f);
        }
        return read;
    }
}

/// <summary>
/// Low-latency live microphone monitor ("Listen to this device" / sidetone) routing a selected input directly to a
/// chosen output via event-driven shared WASAPI capture and render (20 ms buffers), with resampling, channel matching,
/// and live gain control.
/// </summary>
public sealed class MicMonitorService : IMicMonitorService
{
    private const int LowLatencyMs = 20;

    private readonly object _gate = new();
    private MMDevice? _micDevice;
    private MMDevice? _outputDevice;
    private WasapiCapture? _capture;
    private WasapiOut? _output;
    private GainSampleProvider? _gainProvider;
    private MicMonitorSessionInfo? _activeSession;
    private float _gain = MicMonitorHelpers.DefaultGain;
    private long _sessionGeneration;

    public MicMonitorSessionInfo? ActiveSession
    {
        get { lock (_gate) return _activeSession; }
    }

    public float Gain
    {
        get { lock (_gate) return _gain; }
        set
        {
            float clamped = MicMonitorHelpers.ClampGain(value);
            MicMonitorSessionInfo? updated = null;
            lock (_gate)
            {
                _gain = clamped;
                if (_gainProvider is not null) _gainProvider.Gain = clamped;
                if (_activeSession is not null)
                {
                    _activeSession = _activeSession with { Gain = clamped };
                    updated = _activeSession;
                }
            }
            if (updated is not null) SessionChanged?.Invoke(this, updated);
        }
    }

    public event EventHandler<MicMonitorSessionInfo?>? SessionChanged;
    public event EventHandler<string>? ErrorOccurred;

    public void Start(string micDeviceId, string micDeviceName, string outputDeviceId, string outputDeviceName,
        int outputFormFactor = 0, float gain = MicMonitorHelpers.DefaultGain)
    {
        MicMonitorHelpers.Validate(micDeviceId, outputDeviceId);
        Stop();

        float clampedGain = MicMonitorHelpers.ClampGain(gain);
        string? warning = MicMonitorHelpers.BuildFeedbackWarning(outputDeviceName, outputFormFactor);

        MMDevice? mic = null;
        MMDevice? dst = null;
        WasapiCapture? capture = null;
        WasapiOut? output = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            mic = enumerator.GetDevice(micDeviceId);
            dst = enumerator.GetDevice(outputDeviceId);

            capture = new WasapiCapture(mic, useEventSync: true, audioBufferMillisecondsLength: LowLatencyMs);
            var sampleFormat = MicMonitorHelpers.ToSampleWaveFormat(capture.WaveFormat);
            var buffered = new BufferedWaveProvider(sampleFormat)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(120),
                ReadFully = true,
            };

            WaveFormat mixFormat;
            using (var client = dst.AudioClient)
            {
                mixFormat = client.MixFormat;
            }

            ISampleProvider pipeline = buffered.ToSampleProvider();
            if (pipeline.WaveFormat.SampleRate != mixFormat.SampleRate)
            {
                pipeline = new WdlResamplingSampleProvider(pipeline, mixFormat.SampleRate);
            }
            if (pipeline.WaveFormat.Channels != mixFormat.Channels)
            {
                pipeline = new ChannelMatchingSampleProvider(pipeline, mixFormat.Channels);
            }
            var gainProvider = new GainSampleProvider(pipeline, clampedGain);

            output = new WasapiOut(dst, AudioClientShareMode.Shared, useEventSync: true, latency: LowLatencyMs);
            output.Init(gainProvider);

            long generation;
            lock (_gate)
            {
                generation = ++_sessionGeneration;
                _micDevice = mic; mic = null;
                _outputDevice = dst; dst = null;
                _capture = capture; capture = null;
                _output = output; output = null;
                _gainProvider = gainProvider;
                _gain = clampedGain;
                _activeSession = new MicMonitorSessionInfo(
                    MicDeviceId: micDeviceId,
                    MicDeviceName: micDeviceName,
                    OutputDeviceId: outputDeviceId,
                    OutputDeviceName: outputDeviceName,
                    Gain: clampedGain,
                    FeedbackWarning: warning);
            }

            _capture!.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded > 0) buffered.AddSamples(e.Buffer, 0, e.BytesRecorded);
            };
            _capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    DispatchPipelineError(generation, $"Mic monitor capture stopped: {AudioErrorText.Describe(e.Exception)}");
            };
            _output!.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    DispatchPipelineError(generation, $"Mic monitor output stopped: {AudioErrorText.Describe(e.Exception)}");
            };

            _capture.StartRecording();
            _output.Play();
            SessionChanged?.Invoke(this, ActiveSession);
        }
        catch
        {
            try { capture?.Dispose(); } catch { }
            try { output?.Dispose(); } catch { }
            try { mic?.Dispose(); } catch { }
            try { dst?.Dispose(); } catch { }
            Stop();
            throw;
        }
    }

    private void DispatchPipelineError(long generation, string message)
    {
        Task.Run(() =>
        {
            lock (_gate)
            {
                if (_sessionGeneration != generation || _activeSession is null) return;
            }
            Stop();
            ErrorOccurred?.Invoke(this, message);
        });
    }

    public void Stop()
    {
        WasapiCapture? capture;
        WasapiOut? output;
        MMDevice? mic;
        MMDevice? dst;
        bool hadSession;

        lock (_gate)
        {
            hadSession = _activeSession is not null;
            capture = _capture; _capture = null;
            output = _output; _output = null;
            mic = _micDevice; _micDevice = null;
            dst = _outputDevice; _outputDevice = null;
            _gainProvider = null;
            _activeSession = null;
        }

        try { capture?.StopRecording(); } catch { /* shutting down */ }
        try { output?.Stop(); } catch { /* shutting down */ }
        try { capture?.Dispose(); } catch { /* shutting down */ }
        try { output?.Dispose(); } catch { /* shutting down */ }
        try { mic?.Dispose(); } catch { /* shutting down */ }
        try { dst?.Dispose(); } catch { /* shutting down */ }

        if (hadSession) SessionChanged?.Invoke(this, null);
    }

    public void Dispose() => Stop();
}
