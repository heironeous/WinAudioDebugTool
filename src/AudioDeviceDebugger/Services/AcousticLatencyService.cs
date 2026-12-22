using System.IO;
using AudioDeviceDebugger.Interop;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioDeviceDebugger.Services;

public sealed record AcousticMatchResult(
    bool Detected,
    double DelayMs,
    double CorrelationPeak,
    double PeakToNoiseRatio,
    double AcousticCouplingDb);

public sealed record AcousticLatencyResult(
    bool Detected,
    double RoundTripMs,
    double AcousticCouplingDb,
    double CorrelationPeak,
    string OutputName,
    string InputName,
    string Explanation,
    string Summary);

/// <summary>
/// Pure, unit-testable chirp generator, normalized cross-correlation delay estimator, and latency guidance
/// for acoustic round-trip latency and echo-path checks.
/// </summary>
public static class AcousticChirpMatcher
{
    public const double DefaultChirpDurationMs = 60.0;
    public const double DefaultStartHz = 1000.0;
    public const double DefaultEndHz = 4200.0;
    private const double MinCorrelationPeak = 0.25;
    private const double MinPeakToNoiseRatio = 4.5;

    /// <summary>Generates a Hann-tapered logarithmic swept-sine chirp in the speech/midband range (1–4.2 kHz).</summary>
    public static float[] GenerateChirp(
        int sampleRate,
        double durationMs = DefaultChirpDurationMs,
        double fStartHz = DefaultStartHz,
        double fEndHz = DefaultEndHz,
        float amplitude = 0.5f)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        int length = Math.Max(32, (int)Math.Round(sampleRate * (durationMs / 1000.0)));
        // Cap end frequency safely below Nyquist.
        double hi = Math.Min(fEndHz, sampleRate * 0.42);
        double lo = Math.Min(fStartHz, hi * 0.5);
        double T = length / (double)sampleRate;
        double ratio = hi / Math.Max(1.0, lo);
        double lnRatio = Math.Log(Math.Max(1.0001, ratio));

        var chirp = new float[length];
        for (int n = 0; n < length; n++)
        {
            double t = n / (double)sampleRate;
            double phase = 2.0 * Math.PI * lo * T / lnRatio * (Math.Exp(lnRatio * t / T) - 1.0);
            double window = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * n / (length - 1)));
            chirp[n] = (float)(Math.Sin(phase) * window * amplitude);
        }
        return chirp;
    }

    /// <summary>Finds the delay (in ms relative to <paramref name="searchStartFrame"/>) where <paramref name="chirp"/>
    /// best matches <paramref name="recordedMono"/> via normalized cross-correlation.</summary>
    public static AcousticMatchResult FindChirpDelay(
        ReadOnlySpan<float> recordedMono,
        ReadOnlySpan<float> chirp,
        int sampleRate,
        int searchStartFrame = 0,
        int? maxSearchFrames = null)
    {
        if (sampleRate <= 0 || chirp.Length == 0 || recordedMono.Length < chirp.Length)
        {
            return new AcousticMatchResult(false, 0, 0, 0, double.NegativeInfinity);
        }

        double chirpEnergy = 0;
        for (int i = 0; i < chirp.Length; i++) chirpEnergy += (double)chirp[i] * chirp[i];
        if (chirpEnergy <= 1e-12)
        {
            return new AcousticMatchResult(false, 0, 0, 0, double.NegativeInfinity);
        }
        double chirpNorm = Math.Sqrt(chirpEnergy);

        int start = Math.Clamp(searchStartFrame, 0, Math.Max(0, recordedMono.Length - chirp.Length));
        int maxEnd = recordedMono.Length - chirp.Length;
        int end = maxSearchFrames is { } cap ? Math.Min(maxEnd, start + Math.Max(0, cap)) : maxEnd;
        if (end < start)
        {
            return new AcousticMatchResult(false, 0, 0, 0, double.NegativeInfinity);
        }

        // Prefix sum of squared signal for O(1) local window energy.
        var prefixSq = new double[recordedMono.Length + 1];
        for (int i = 0; i < recordedMono.Length; i++)
        {
            double s = recordedMono[i];
            prefixSq[i + 1] = prefixSq[i] + s * s;
        }

        // Coarse search (step 1 at <= 16 kHz so narrowband HFP peaks aren't straddled; step 2 at higher rates),
        // then refine ±4 frames around the best peak for speed + single-sample accuracy.
        int step = sampleRate <= 16000 ? 1 : 2;
        int count = end - start + 1;
        var absCorrs = new List<double>(count / step + 1);
        double bestCorr = 0;
        int bestLag = start;

        for (int lag = start; lag <= end; lag += step)
        {
            double c = EvalAt(recordedMono, chirp, prefixSq, chirpNorm, lag);
            absCorrs.Add(c);
            if (c > bestCorr)
            {
                bestCorr = c;
                bestLag = lag;
            }
        }

        // Fine single-sample refinement around the coarse winner.
        int refineLo = Math.Max(start, bestLag - 4);
        int refineHi = Math.Min(end, bestLag + 4);
        for (int lag = refineLo; lag <= refineHi; lag++)
        {
            double c = EvalAt(recordedMono, chirp, prefixSq, chirpNorm, lag);
            if (c > bestCorr)
            {
                bestCorr = c;
                bestLag = lag;
            }
        }

        absCorrs.Sort();
        double medianCorr = absCorrs.Count > 0 ? Math.Max(absCorrs[absCorrs.Count / 2], 1e-6) : 1e-6;
        double peakToNoise = bestCorr / medianCorr;

        double matchedEnergy = prefixSq[bestLag + chirp.Length] - prefixSq[bestLag];
        double couplingDb = matchedEnergy > 1e-12 ? 10.0 * Math.Log10(matchedEnergy / chirpEnergy) : double.NegativeInfinity;
        bool detected = bestCorr >= MinCorrelationPeak && peakToNoise >= MinPeakToNoiseRatio && matchedEnergy > 1e-9;
        double delayMs = Math.Max(0.0, (bestLag - start) * 1000.0 / sampleRate);

        return new AcousticMatchResult(detected, delayMs, bestCorr, peakToNoise, couplingDb);
    }

    private static double EvalAt(ReadOnlySpan<float> recordedMono, ReadOnlySpan<float> chirp, double[] prefixSq, double chirpNorm, int lag)
    {
        double segEnergy = prefixSq[lag + chirp.Length] - prefixSq[lag];
        if (segEnergy <= 1e-12) return 0;
        double dot = 0;
        for (int i = 0; i < chirp.Length; i++)
        {
            dot += (double)recordedMono[lag + i] * chirp[i];
        }
        return Math.Abs(dot) / (chirpNorm * Math.Sqrt(segEnergy));
    }

    /// <summary>Explains what a round-trip latency number means in practical audio/call/video terms.</summary>
    public static string ExplainLatency(double roundTripMs) => roundTripMs switch
    {
        < 10.0 => "Under 10 ms — not noticeable, even when monitoring yourself live.",
        < 20.0 => "10–20 ms — responsive for calls and video; barely perceptible on live self-monitoring.",
        < 35.0 => "20–35 ms — fine for calls and video; hearing yourself live starts to sound like a slight echo.",
        < 45.0 => "35–45 ms — fine for calls; audible echo if monitoring yourself live.",
        < 150.0 => "45–150 ms — fine for calls (one-way up to ~150 ms is comfortable), though lip-sync drift becomes noticeable above ~45 ms behind video (ITU-R BT.1359).",
        < 400.0 => "150–400 ms — noticeable delay in calls and video lip-sync (typical of Bluetooth A2DP/HFP buffering).",
        _ => "Over 400 ms — conversation timing breaks down (ITU-T G.114); check Bluetooth link or audio buffers.",
    };
}

/// <summary>Plays a short chirp on an output, records it back through a microphone, and measures round-trip latency and acoustic coupling.</summary>
public static class AcousticLatencyService
{
    public static Task<AcousticLatencyResult> MeasureAsync(string outputDeviceId, string inputDeviceId, CancellationToken ct = default) =>
        Task.Run(() => Measure(outputDeviceId, inputDeviceId, ct), ct);

    private static AcousticLatencyResult Measure(string outputDeviceId, string inputDeviceId, CancellationToken ct)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var outputDevice = enumerator.GetDevice(outputDeviceId);
        using var inputDevice = enumerator.GetDevice(inputDeviceId);

        string outputName;
        string inputName;
        using (var reader = new EndpointPropertyReader())
        {
            outputName = reader.TryGetString(outputDeviceId, PropertyKeys.PKEY_Device_FriendlyName) ?? outputDeviceId;
            inputName = reader.TryGetString(inputDeviceId, PropertyKeys.PKEY_Device_FriendlyName) ?? inputDeviceId;
        }

        using var capStream = new MemoryStream();
        using var capStopped = new ManualResetEventSlim(false);
        long capturedBytes = 0;
        Exception? capErr = null;
        int capChannels;
        int capRate;
        int capBlockAlign;
        WaveFormat capFormat;
        int playStartFrame;

        using (var capture = new WasapiCapture(inputDevice, useEventSync: true, audioBufferMillisecondsLength: 20))
        {
            capFormat = MicMonitorHelpers.ToSampleWaveFormat(capture.WaveFormat);
            capChannels = capFormat.Channels;
            capRate = capFormat.SampleRate;
            capBlockAlign = capFormat.BlockAlign;

            capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0) return;
                lock (capStream)
                {
                    capStream.Write(e.Buffer, 0, e.BytesRecorded);
                    Interlocked.Add(ref capturedBytes, e.BytesRecorded);
                }
            };
            capture.RecordingStopped += (_, e) =>
            {
                capErr = e.Exception;
                capStopped.Set();
            };

            WaveFormat outMix;
            using (var client = outputDevice.AudioClient) outMix = client.MixFormat;

            float[] outChirp = AcousticChirpMatcher.GenerateChirp(outMix.SampleRate);
            // Wrap mono chirp into output mix channel count with 120 ms trailing silence.
            int outFrames = outChirp.Length + (int)(outMix.SampleRate * 0.12);
            var outInterleaved = new float[outFrames * outMix.Channels];
            for (int f = 0; f < outChirp.Length; f++)
            {
                for (int c = 0; c < outMix.Channels; c++) outInterleaved[f * outMix.Channels + c] = outChirp[f];
            }
            using var output = new WasapiOut(outputDevice, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
            output.Init(new FloatArraySampleProvider(outInterleaved, WaveFormat.CreateIeeeFloatWaveFormat(outMix.SampleRate, outMix.Channels)));

            capture.StartRecording();
            try
            {
                // Capture 200 ms baseline before playing chirp.
                ct.WaitHandle.WaitOne(200);
                ct.ThrowIfCancellationRequested();

                playStartFrame = (int)(Interlocked.Read(ref capturedBytes) / Math.Max(1, capBlockAlign));
                output.Play();

                // Wait 850 ms to capture chirp + round-trip propagation.
                ct.WaitHandle.WaitOne(850);
                ct.ThrowIfCancellationRequested();
            }
            finally
            {
                try { output.Stop(); } catch { }
                try { capture.StopRecording(); } catch { }
                capStopped.Wait(TimeSpan.FromSeconds(2));
            }
        }

        if (capErr is not null)
        {
            throw new InvalidOperationException($"Microphone capture failed during latency test: {AudioErrorText.Describe(capErr)}", capErr);
        }

        byte[] rawBytes;
        lock (capStream) rawBytes = capStream.ToArray();
        if (rawBytes.Length == 0)
        {
            return new AcousticLatencyResult(false, 0, double.NegativeInfinity, 0, outputName, inputName,
                "No audio arrived from the microphone.", $"Latency test ({outputName} → {inputName}): no microphone audio captured.");
        }

        // Convert captured bytes to mono float samples.
        using var rawMs = new MemoryStream(rawBytes, writable: false);
        using var rawStream = new RawSourceWaveStream(rawMs, capFormat);
        var sp = rawStream.ToSampleProvider();
        var tmp = new float[capChannels * 4096];
        var mono = new List<float>(rawBytes.Length / Math.Max(1, capBlockAlign));
        int read;
        while ((read = sp.Read(tmp, 0, tmp.Length)) > 0)
        {
            int frames = read / capChannels;
            for (int f = 0; f < frames; f++)
            {
                float sum = 0;
                for (int c = 0; c < capChannels; c++) sum += tmp[f * capChannels + c];
                mono.Add(sum / capChannels);
            }
        }

        float[] refChirp = AcousticChirpMatcher.GenerateChirp(capRate);
        int maxSearch = (int)(capRate * 0.8);
        var match = AcousticChirpMatcher.FindChirpDelay(mono.ToArray(), refChirp, capRate, playStartFrame, maxSearch);

        if (!match.Detected)
        {
            return new AcousticLatencyResult(false, 0, match.AcousticCouplingDb, match.CorrelationPeak, outputName, inputName,
                "Chirp not heard by the microphone (good acoustic isolation if using headphones, or increase speaker volume / hold mic closer for a round-trip latency test).",
                $"Latency test ({outputName} → {inputName}): chirp not detected by microphone (no significant acoustic coupling).");
        }

        string explanation = AcousticChirpMatcher.ExplainLatency(match.DelayMs);
        string summary = $"Acoustic round-trip latency ({outputName} → {inputName}): {match.DelayMs:0.0} ms (coupling {match.AcousticCouplingDb:0.0} dB). {explanation}";
        return new AcousticLatencyResult(true, match.DelayMs, match.AcousticCouplingDb, match.CorrelationPeak,
            outputName, inputName, explanation, summary);
    }

    private sealed class FloatArraySampleProvider(float[] samples, WaveFormat waveFormat) : ISampleProvider
    {
        private int _pos;
        public WaveFormat WaveFormat { get; } = waveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int avail = Math.Min(count, samples.Length - _pos);
            if (avail <= 0) return 0;
            Array.Copy(samples, _pos, buffer, offset, avail);
            _pos += avail;
            return avail;
        }
    }
}
