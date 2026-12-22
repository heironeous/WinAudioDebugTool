using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;

namespace AudioDeviceDebugger.Services;

public interface ILiveSpectrumService : IDisposable
{
    bool IsRunning { get; }
    string? DeviceId { get; }

    event EventHandler<BandwidthResult>? SpectrumUpdated;
    event EventHandler<string>? ErrorOccurred;

    void Start(string deviceId, bool isOutput);
    void Stop();
}

/// <summary>
/// Pure, unit-testable streaming FFT accumulator for the live spectrum analyzer: feeds mono samples into a
/// 4,096-point Hann-windowed FFT with 50% overlap and exponential power smoothing, emitting <see cref="BandwidthResult"/>
/// frames (with live narrowband / wideband / super-wideband / full-band classification).
/// </summary>
public sealed class LiveSpectrumAccumulator
{
    private const int FftSize = BandwidthAnalyzer.FftSize;
    private const int FftLog2 = 12;
    private const int HopSize = FftSize / 2;
    private const double Alpha = 0.35;
    private const double MinActiveDb = -55.0;

    private static readonly float[] Hann = BuildHann(FftSize);

    private readonly int _sampleRate;
    private readonly float[] _ring = new float[FftSize];
    private readonly Complex[] _fft = new Complex[FftSize];
    private readonly double[] _smoothedPower = new double[FftSize / 2];
    private int _filled;
    private int _sinceHop;
    private bool _hasSmoothed;

    public LiveSpectrumAccumulator(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _sampleRate = sampleRate;
    }

    /// <summary>Pushes interleaved float samples (downmixed to mono). Returns the latest <see cref="BandwidthResult"/>
    /// whenever a new FFT hop completes, or null if more samples are needed.</summary>
    public BandwidthResult? PushInterleaved(ReadOnlySpan<float> interleaved, int channels)
    {
        channels = Math.Max(1, channels);
        int frames = interleaved.Length / channels;
        BandwidthResult? latest = null;

        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += interleaved[f * channels + c];
            float mono = sum / channels;

            if (_filled < FftSize)
            {
                _ring[_filled++] = mono;
            }
            else
            {
                // Shift ring left by 1 only when filling a hop; optimize by batch-shifting per hop below.
                // Using circular shift via HopSize batching:
                _ring[FftSize - HopSize + _sinceHop] = mono;
                _sinceHop++;
            }

            if (_filled == FftSize && (_sinceHop == 0 || _sinceHop >= HopSize))
            {
                latest = ComputeFrame();
                // Slide the second half of the buffer to the front for 50% overlap.
                Array.Copy(_ring, HopSize, _ring, 0, FftSize - HopSize);
                _sinceHop = 0;
            }
        }

        return latest;
    }

    private BandwidthResult ComputeFrame()
    {
        double sumSq = 0;
        int clipped = 0;
        double dc = 0;
        for (int i = 0; i < FftSize; i++)
        {
            float s = _ring[i];
            sumSq += (double)s * s;
            dc += s;
            if (Math.Abs(s) >= 0.99f) clipped++;
            _fft[i].X = s * Hann[i];
            _fft[i].Y = 0;
        }
        double rms = Math.Sqrt(sumSq / FftSize);
        double rmsDb = rms > 1e-9 ? 20.0 * Math.Log10(rms) : -180.0;

        FastFourierTransform.FFT(true, FftLog2, _fft);
        int half = FftSize / 2;
        double norm = 1.0 / (FftSize * FftSize);
        for (int b = 0; b < half; b++)
        {
            double p = ((double)_fft[b].X * _fft[b].X + (double)_fft[b].Y * _fft[b].Y) * norm;
            _smoothedPower[b] = _hasSmoothed ? Alpha * p + (1.0 - Alpha) * _smoothedPower[b] : p;
        }
        _hasSmoothed = true;

        var quality = new MicQualityMetrics(
            NoiseFloorDb: rmsDb,
            SignalRmsDb: rmsDb,
            SnrDb: 0,
            ClippedSamples: clipped,
            DcOffset: dc / FftSize,
            IsDeadMic: rms < 1e-7);

        if (rmsDb < MinActiveDb)
        {
            // Still return the live noise-floor spectrum bands, labelled as quiet/idle.
            var quiet = BandwidthAnalyzer.EvaluateSpectrum(_smoothedPower, null, _sampleRate, 0, quality);
            return quiet with
            {
                Classification = BandwidthClass.InsufficientSignal,
                CutoffHz = 0,
                BadgeText = "Quiet / idle",
                SummaryText = "Live spectrum: quiet / waiting for signal.",
            };
        }

        return BandwidthAnalyzer.EvaluateSpectrum(_smoothedPower, null, _sampleRate, (double)FftSize / _sampleRate, quality);
    }

    private static float[] BuildHann(int n)
    {
        var w = new float[n];
        for (int i = 0; i < n; i++)
        {
            w[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1))));
        }
        return w;
    }
}

/// <summary>Captures live audio from any active input (WASAPI capture) or output (WASAPI loopback) and emits
/// smoothed real-time spectrum frames for <see cref="Views.SpectrumView"/>.</summary>
public sealed class LiveSpectrumService : ILiveSpectrumService
{
    private readonly object _gate = new();
    private MMDevice? _device;
    private IWaveIn? _capture;
    private string? _deviceId;
    private long _lastEmitTicks;
    private long _sessionGeneration;

    public bool IsRunning
    {
        get { lock (_gate) return _capture is not null; }
    }

    public string? DeviceId
    {
        get { lock (_gate) return _deviceId; }
    }

    public event EventHandler<BandwidthResult>? SpectrumUpdated;
    public event EventHandler<string>? ErrorOccurred;

    public void Start(string deviceId, bool isOutput)
    {
        Stop();
        MMDevice? device = null;
        IWaveIn? capture = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            device = enumerator.GetDevice(deviceId);
            capture = isOutput
                ? new WasapiLoopbackCapture(device)
                : new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 40);

            var sampleFormat = MicMonitorHelpers.ToSampleWaveFormat(capture.WaveFormat);
            var accumulator = new LiveSpectrumAccumulator(sampleFormat.SampleRate);
            int channels = sampleFormat.Channels;
            bool isIeeeFloat = sampleFormat.Encoding == WaveFormatEncoding.IeeeFloat && sampleFormat.BitsPerSample == 32;
            var floatScratch = isIeeeFloat ? Array.Empty<float>() : new float[8192];

            long generation;
            lock (_gate)
            {
                generation = ++_sessionGeneration;
                _device = device; device = null;
                _capture = capture; capture = null;
                _deviceId = deviceId;
            }

            _capture!.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0) return;
                try
                {
                    BandwidthResult? latest = null;
                    if (isIeeeFloat)
                    {
                        var floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(
                            e.Buffer.AsSpan(0, e.BytesRecorded));
                        latest = accumulator.PushInterleaved(floats, channels);
                    }
                    else
                    {
                        using var ms = new MemoryStream(e.Buffer, 0, e.BytesRecorded, writable: false);
                        using var raw = new RawSourceWaveStream(ms, sampleFormat);
                        var sp = raw.ToSampleProvider();
                        int read;
                        while ((read = sp.Read(floatScratch, 0, floatScratch.Length)) > 0)
                        {
                            var frame = accumulator.PushInterleaved(floatScratch.AsSpan(0, read), channels);
                            if (frame is not null) latest = frame;
                        }
                    }

                    if (latest is not null)
                    {
                        long now = Environment.TickCount64;
                        if (now - Volatile.Read(ref _lastEmitTicks) >= 75)
                        {
                            Volatile.Write(ref _lastEmitTicks, now);
                            SpectrumUpdated?.Invoke(this, latest);
                        }
                    }
                }
                catch
                {
                    // Ignore transient conversion glitch during shutdown.
                }
            };

            _capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null)
                {
                    string message = $"Live spectrum stopped: {AudioErrorText.Describe(e.Exception)}";
                    Task.Run(() =>
                    {
                        lock (_gate)
                        {
                            if (_sessionGeneration != generation || _capture is null) return;
                        }
                        Stop();
                        ErrorOccurred?.Invoke(this, message);
                    });
                }
            };

            _capture.StartRecording();
        }
        catch
        {
            try { capture?.Dispose(); } catch { }
            try { device?.Dispose(); } catch { }
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        IWaveIn? capture;
        MMDevice? device;
        lock (_gate)
        {
            capture = _capture; _capture = null;
            device = _device; _device = null;
            _deviceId = null;
        }
        try { capture?.StopRecording(); } catch { /* shutting down */ }
        try { capture?.Dispose(); } catch { /* shutting down */ }
        try { device?.Dispose(); } catch { /* shutting down */ }
    }

    public void Dispose() => Stop();
}
