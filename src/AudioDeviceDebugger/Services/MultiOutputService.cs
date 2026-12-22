using AudioDeviceDebugger.Interop;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudioDeviceDebugger.Services;

/// <summary>Describes an active multi-output audio mirror session.</summary>
public sealed record MultiOutputSessionInfo(
    string SourceLabel,
    string? SourceDeviceId,
    int? TargetProcessId,
    string TargetDeviceId,
    string TargetDeviceName,
    int DelayMs,
    string? EchoWarning);

public interface IMultiOutputService : IDisposable
{
    MultiOutputSessionInfo? ActiveSession { get; }
    int DelayMs { get; set; }

    event EventHandler<MultiOutputSessionInfo?>? SessionChanged;
    event EventHandler<string>? ErrorOccurred;

    /// <summary>Mirrors all audio playing on <paramref name="sourceDeviceId"/> to <paramref name="targetDeviceId"/> via WASAPI loopback.</summary>
    void StartDeviceMirror(string sourceDeviceId, string sourceDeviceName, string targetDeviceId, string targetDeviceName, int delayMs = 0, bool hasActiveCallApp = false);

    /// <summary>Mirrors only one app's audio (via Windows 10 2004+ process loopback) to <paramref name="targetDeviceId"/>.</summary>
    void StartAppMirror(int processId, string appName, string? processName, string targetDeviceId, string targetDeviceName, int delayMs = 0);

    void Stop();
}

/// <summary>Pure, unit-testable helpers for multi-output mirroring (call-app echo warning, validation, delay).</summary>
public static class MultiOutputHelpers
{
    public const int MinDelayMs = 0;
    public const int MaxDelayMs = 400;

    private static readonly string[] CallAppKeywords =
    [
        "teams", "ms-teams", "webex", "ciscocollabhost", "atmgr",
        "zoom", "discord", "slack", "skype", "meet", "facetime",
        "ringcentral", "gotomeeting", "chime", "softphone", "jabra",
    ];

    public static int ClampDelayMs(int delayMs) => Math.Clamp(delayMs, MinDelayMs, MaxDelayMs);

    public static bool IsLikelyCallApp(string? processName, string? displayName)
    {
        foreach (string kw in CallAppKeywords)
        {
            if (!string.IsNullOrEmpty(processName) && processName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(displayName) && displayName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string? BuildEchoWarning(string? processName, string? displayName, bool hasActiveCallApp)
    {
        if (IsLikelyCallApp(processName, displayName))
        {
            return $"Echo warning: \"{displayName ?? processName}\" looks like a call app — playing call audio on a second output (especially speakers) can feed back into your microphone.";
        }
        if (hasActiveCallApp)
        {
            return "Echo warning: a call app is currently active — mirroring all audio onto speakers can feed the far end back into your microphone.";
        }
        return null;
    }

    public static void ValidateDeviceMirror(string sourceDeviceId, string targetDeviceId)
    {
        if (string.IsNullOrWhiteSpace(sourceDeviceId))
            throw new ArgumentException("Source output device ID is required.", nameof(sourceDeviceId));
        if (string.IsNullOrWhiteSpace(targetDeviceId))
            throw new ArgumentException("Target output device ID is required.", nameof(targetDeviceId));
        if (string.Equals(sourceDeviceId, targetDeviceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Cannot mirror an output onto itself (would cause a feedback loop).");
    }
}

/// <summary>
/// Configurable circular delay buffer (0–400 ms) for compensating Bluetooth vs. wired speaker latency differences
/// when playing audio on multiple outputs at once.
/// </summary>
public sealed class DelaySampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly float[] _ring;
    private readonly int _maxDelaySamples;
    private int _writeIndex;
    private int _delaySamples;

    public DelaySampleProvider(ISampleProvider source, int initialDelayMs = 0, int maxDelayMs = MultiOutputHelpers.MaxDelayMs)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        WaveFormat = source.WaveFormat;
        int channels = WaveFormat.Channels;
        int maxFrames = Math.Max(1, (int)Math.Ceiling(WaveFormat.SampleRate * (Math.Max(1, maxDelayMs) / 1000.0)));
        _maxDelaySamples = maxFrames * channels;
        _ring = new float[_maxDelaySamples + channels];
        DelayMs = initialDelayMs;
    }

    public WaveFormat WaveFormat { get; }

    public int DelayMs
    {
        get => (int)Math.Round(_delaySamples / (double)WaveFormat.Channels / WaveFormat.SampleRate * 1000.0);
        set
        {
            int clamped = MultiOutputHelpers.ClampDelayMs(value);
            int frames = (int)Math.Round(WaveFormat.SampleRate * (clamped / 1000.0));
            int samples = Math.Clamp(frames * WaveFormat.Channels, 0, _maxDelaySamples);
            Volatile.Write(ref _delaySamples, samples);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        int delay = Volatile.Read(ref _delaySamples);
        if (delay <= 0 || read <= 0) return read;

        int ringLen = _ring.Length;
        for (int i = 0; i < read; i++)
        {
            float input = buffer[offset + i];
            _ring[_writeIndex] = input;
            int readIndex = _writeIndex - delay;
            if (readIndex < 0) readIndex += ringLen;
            buffer[offset + i] = _ring[readIndex];
            _writeIndex++;
            if (_writeIndex >= ringLen) _writeIndex = 0;
        }
        return read;
    }
}

/// <summary>
/// Plays audio on a second output at once: either everything on a source output (via WASAPI loopback) or a single
/// app's audio (via Windows 10 2004+ process loopback), with resampling, channel matching, and adjustable sync delay.
/// </summary>
public sealed class MultiOutputService : IMultiOutputService
{
    private readonly object _gate = new();
    private WasapiLoopbackCapture? _deviceLoopback;
    private ProcessLoopbackCapture? _processLoopback;
    private WasapiOut? _targetOut;
    private MMDevice? _sourceDevice;
    private MMDevice? _targetDevice;
    private DelaySampleProvider? _delayProvider;
    private MultiOutputSessionInfo? _activeSession;
    private int _delayMs;
    private long _sessionGeneration;

    public MultiOutputSessionInfo? ActiveSession
    {
        get { lock (_gate) return _activeSession; }
    }

    public int DelayMs
    {
        get { lock (_gate) return _delayMs; }
        set
        {
            int clamped = MultiOutputHelpers.ClampDelayMs(value);
            MultiOutputSessionInfo? updated = null;
            lock (_gate)
            {
                _delayMs = clamped;
                if (_delayProvider is not null) _delayProvider.DelayMs = clamped;
                if (_activeSession is not null)
                {
                    _activeSession = _activeSession with { DelayMs = clamped };
                    updated = _activeSession;
                }
            }
            if (updated is not null) SessionChanged?.Invoke(this, updated);
        }
    }

    public event EventHandler<MultiOutputSessionInfo?>? SessionChanged;
    public event EventHandler<string>? ErrorOccurred;

    public void StartDeviceMirror(string sourceDeviceId, string sourceDeviceName, string targetDeviceId, string targetDeviceName, int delayMs = 0, bool hasActiveCallApp = false)
    {
        MultiOutputHelpers.ValidateDeviceMirror(sourceDeviceId, targetDeviceId);
        Stop();

        int clampedDelay = MultiOutputHelpers.ClampDelayMs(delayMs);
        string? warning = MultiOutputHelpers.BuildEchoWarning(null, null, hasActiveCallApp);

        MMDevice? src = null;
        MMDevice? dst = null;
        WasapiLoopbackCapture? capture = null;
        WasapiOut? output = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            src = enumerator.GetDevice(sourceDeviceId);
            dst = enumerator.GetDevice(targetDeviceId);

            capture = new WasapiLoopbackCapture(src);
            var sampleFormat = MicMonitorHelpers.ToSampleWaveFormat(capture.WaveFormat);
            var buffered = new BufferedWaveProvider(sampleFormat)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(500),
                ReadFully = true,
            };

            (output, var delay) = CreateTargetOutput(dst, buffered, clampedDelay);

            long generation;
            lock (_gate)
            {
                generation = ++_sessionGeneration;
                _sourceDevice = src; src = null;
                _targetDevice = dst; dst = null;
                _deviceLoopback = capture; capture = null;
                _targetOut = output; output = null;
                _delayProvider = delay;
                _delayMs = clampedDelay;
                _activeSession = new MultiOutputSessionInfo(
                    SourceLabel: sourceDeviceName,
                    SourceDeviceId: sourceDeviceId,
                    TargetProcessId: null,
                    TargetDeviceId: targetDeviceId,
                    TargetDeviceName: targetDeviceName,
                    DelayMs: clampedDelay,
                    EchoWarning: warning);
            }

            _deviceLoopback!.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded > 0) buffered.AddSamples(e.Buffer, 0, e.BytesRecorded);
            };
            _deviceLoopback.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    DispatchPipelineError(generation, $"Loopback capture stopped: {AudioErrorText.Describe(e.Exception)}");
            };
            _targetOut!.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    DispatchPipelineError(generation, $"Mirror output stopped: {AudioErrorText.Describe(e.Exception)}");
            };

            _deviceLoopback.StartRecording();
            _targetOut.Play();
            SessionChanged?.Invoke(this, ActiveSession);
        }
        catch
        {
            try { capture?.Dispose(); } catch { }
            try { output?.Dispose(); } catch { }
            try { src?.Dispose(); } catch { }
            try { dst?.Dispose(); } catch { }
            Stop();
            throw;
        }
    }

    public void StartAppMirror(int processId, string appName, string? processName, string targetDeviceId, string targetDeviceName, int delayMs = 0)
    {
        if (processId <= 0) throw new ArgumentOutOfRangeException(nameof(processId));
        if (string.IsNullOrWhiteSpace(targetDeviceId)) throw new ArgumentException("Target output device ID is required.", nameof(targetDeviceId));
        Stop();

        int clampedDelay = MultiOutputHelpers.ClampDelayMs(delayMs);
        string? warning = MultiOutputHelpers.BuildEchoWarning(processName, appName, hasActiveCallApp: false);

        MMDevice? dst = null;
        ProcessLoopbackCapture? capture = null;
        WasapiOut? output = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            dst = enumerator.GetDevice(targetDeviceId);

            capture = new ProcessLoopbackCapture(processId, ProcessLoopbackMode.IncludeTargetProcessTree);
            var buffered = new BufferedWaveProvider(capture.WaveFormat)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(500),
                ReadFully = true,
            };

            (output, var delay) = CreateTargetOutput(dst, buffered, clampedDelay);

            long generation;
            lock (_gate)
            {
                generation = ++_sessionGeneration;
                _targetDevice = dst; dst = null;
                _processLoopback = capture; capture = null;
                _targetOut = output; output = null;
                _delayProvider = delay;
                _delayMs = clampedDelay;
                _activeSession = new MultiOutputSessionInfo(
                    SourceLabel: $"{appName} (PID {processId})",
                    SourceDeviceId: null,
                    TargetProcessId: processId,
                    TargetDeviceId: targetDeviceId,
                    TargetDeviceName: targetDeviceName,
                    DelayMs: clampedDelay,
                    EchoWarning: warning);
            }

            _processLoopback!.DataAvailable += (buf, count) =>
            {
                if (count > 0) buffered.AddSamples(buf, 0, count);
            };
            _processLoopback.Stopped += ex =>
            {
                if (ex is not null)
                    DispatchPipelineError(generation, $"App loopback capture stopped: {AudioErrorText.Describe(ex)}");
            };
            _targetOut!.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    DispatchPipelineError(generation, $"Mirror output stopped: {AudioErrorText.Describe(e.Exception)}");
            };

            _processLoopback.Start();
            _targetOut.Play();
            SessionChanged?.Invoke(this, ActiveSession);
        }
        catch
        {
            try { capture?.Dispose(); } catch { }
            try { output?.Dispose(); } catch { }
            try { dst?.Dispose(); } catch { }
            Stop();
            throw;
        }
    }

    private static (WasapiOut Output, DelaySampleProvider Delay) CreateTargetOutput(MMDevice target, BufferedWaveProvider buffered, int delayMs)
    {
        WaveFormat mixFormat;
        using (var client = target.AudioClient)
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
        var delay = new DelaySampleProvider(pipeline, delayMs);

        var output = new WasapiOut(target, AudioClientShareMode.Shared, useEventSync: true, latency: 40);
        output.Init(delay);
        return (output, delay);
    }

    private void DispatchPipelineError(long generation, string message)
    {
        // Marshal off the NAudio callback thread so Stop() never self-joins its own capture/render thread.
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
        WasapiLoopbackCapture? devCap;
        ProcessLoopbackCapture? procCap;
        WasapiOut? targetOut;
        MMDevice? src;
        MMDevice? dst;
        bool hadSession;

        lock (_gate)
        {
            hadSession = _activeSession is not null;
            _activeSession = null;
            devCap = _deviceLoopback; _deviceLoopback = null;
            procCap = _processLoopback; _processLoopback = null;
            targetOut = _targetOut; _targetOut = null;
            src = _sourceDevice; _sourceDevice = null;
            dst = _targetDevice; _targetDevice = null;
            _delayProvider = null;
        }

        try { devCap?.StopRecording(); } catch { /* ignore */ }
        try { devCap?.Dispose(); } catch { /* ignore */ }
        try { procCap?.Dispose(); } catch { /* ignore */ }
        try { targetOut?.Stop(); } catch { /* ignore */ }
        try { targetOut?.Dispose(); } catch { /* ignore */ }
        try { src?.Dispose(); } catch { /* ignore */ }
        try { dst?.Dispose(); } catch { /* ignore */ }

        if (hadSession) SessionChanged?.Invoke(this, null);
    }

    public void Dispose() => Stop();
}
