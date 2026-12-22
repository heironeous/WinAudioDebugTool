using AudioDeviceDebugger.Models;
using NAudio.Dsp;

namespace AudioDeviceDebugger.Services;

public enum BandwidthClass
{
    InsufficientSignal,
    Narrowband,
    Wideband,
    SuperWideband,
    FullBand,
}

public sealed record SpectrumBand(double CenterHz, double LevelDb);

/// <summary>Signal quality metrics extracted from a recording alongside its bandwidth analysis.</summary>
public sealed record MicQualityMetrics(
    double NoiseFloorDb,
    double SignalRmsDb,
    double SnrDb,
    int ClippedSamples,
    double DcOffset,
    bool IsDeadMic)
{
    public string ShortSummary
    {
        get
        {
            if (IsDeadMic) return "Dead mic (all-zero samples — check hardware mute or privacy)";
            var parts = new List<string>
            {
                $"Floor {FormatDb(NoiseFloorDb)}",
                $"SNR {SnrDb:0.0} dB",
            };
            if (ClippedSamples > 0) parts.Add($"{ClippedSamples} clipped");
            if (Math.Abs(DcOffset) >= 0.01) parts.Add($"DC {DcOffset:+0.000;-0.000}");
            return string.Join(" · ", parts);
        }
    }

    private static string FormatDb(double db) =>
        double.IsNegativeInfinity(db) ? "−∞ dB" : $"{db:0.0} dB".Replace('-', '−');
}

/// <summary>Result of Welch FFT bandwidth estimation and mic quality analysis on a <see cref="RecordedTake"/>.</summary>
public sealed record BandwidthResult(
    BandwidthClass Classification,
    double CutoffHz,
    double NyquistHz,
    int SampleRate,
    bool IsSharpCutoff,
    bool IsFormatLimited,
    double ReferenceDb,
    double ActiveSeconds,
    IReadOnlyList<SpectrumBand> Bands,
    MicQualityMetrics Quality,
    string SummaryText,
    string BadgeText);

/// <summary>
/// Estimates the effective audio bandwidth reaching Windows from a recorded take using Welch's averaged periodogram
/// (4,096-point Hann-windowed FFT, 50% overlap, 1/6-octave smoothing), detecting Bluetooth call-mode codecs
/// (narrowband ~4 kHz, wideband ~8 kHz, super-wideband ~16 kHz) even behind USB dongles, plus mic quality metrics.
/// </summary>
public static class BandwidthAnalyzer
{
    public const int FftSize = 4096;
    private const int FftLog2 = 12;
    private const int HopSize = FftSize / 2;
    private const double MinSignalDb = -55.0;
    private const double MinActiveSeconds = 0.85;
    private const double CutoffDropDb = 28.0;
    private const double SharpDropThresholdDb = 20.0;

    private static readonly float[] HannWindow = BuildHannWindow(FftSize);

    public static BandwidthResult Analyze(RecordedTake take)
    {
        ArgumentNullException.ThrowIfNull(take);
        int channels = Math.Max(1, take.Channels);
        int sr = Math.Max(1, take.SampleRate);
        int totalFrames = take.Frames;
        double nyquist = sr / 2.0;

        // Pick the loudest channel by RMS (handles multi-capsule mic arrays where individual capsules may be quieter).
        int bestChannel = 0;
        double bestRms = double.NegativeInfinity;
        for (int c = 0; c < take.ChannelRmsDb.Count; c++)
        {
            if (take.ChannelRmsDb[c] > bestRms)
            {
                bestRms = take.ChannelRmsDb[c];
                bestChannel = c;
            }
        }

        // Compute clipped samples across all channels and extract mono loudest channel + DC offset.
        int clipped = 0;
        var interleaved = take.Interleaved;
        for (int i = 0; i < interleaved.Length; i++)
        {
            if (Math.Abs(interleaved[i]) >= 0.99f) clipped++;
        }

        var mono = new float[totalFrames];
        double dcSum = 0;
        float maxAbs = 0;
        for (int f = 0; f < totalFrames; f++)
        {
            float s = interleaved[f * channels + bestChannel];
            mono[f] = s;
            dcSum += s;
            float a = Math.Abs(s);
            if (a > maxAbs) maxAbs = a;
        }
        double dcOffset = totalFrames > 0 ? dcSum / totalFrames : 0;
        bool isDeadMic = maxAbs < 1e-6f;

        if (totalFrames < FftSize || isDeadMic)
        {
            var q = new MicQualityMetrics(
                NoiseFloorDb: isDeadMic ? double.NegativeInfinity : bestRms,
                SignalRmsDb: bestRms,
                SnrDb: 0,
                ClippedSamples: clipped,
                DcOffset: dcOffset,
                IsDeadMic: isDeadMic);
            string msg = isDeadMic
                ? "Dead microphone (all-zero digital signal — check hardware mute or privacy settings)."
                : "Not enough audio for bandwidth analysis — speak during the test.";
            return new BandwidthResult(BandwidthClass.InsufficientSignal, 0, nyquist, sr, false, false,
                double.NegativeInfinity, 0, Array.Empty<SpectrumBand>(), q, msg, "No signal");
        }

        int numFrames = 1 + (totalFrames - FftSize) / HopSize;
        var frameRmsDb = new double[numFrames];
        var frameSpectra = new double[numFrames][];
        int halfBins = FftSize / 2;
        var fftBuf = new Complex[FftSize];

        for (int fi = 0; fi < numFrames; fi++)
        {
            int start = fi * HopSize;
            double sumSq = 0;
            for (int i = 0; i < FftSize; i++)
            {
                float s = mono[start + i];
                sumSq += (double)s * s;
                fftBuf[i].X = s * HannWindow[i];
                fftBuf[i].Y = 0;
            }
            double rms = Math.Sqrt(sumSq / FftSize);
            frameRmsDb[fi] = rms > 1e-9 ? 20.0 * Math.Log10(rms) : -180.0;

            FastFourierTransform.FFT(true, FftLog2, fftBuf);
            var magSq = new double[halfBins];
            double norm = 1.0 / (FftSize * FftSize);
            for (int b = 0; b < halfBins; b++)
            {
                double re = fftBuf[b].X;
                double im = fftBuf[b].Y;
                magSq[b] = (re * re + im * im) * norm;
            }
            frameSpectra[fi] = magSq;
        }

        var sortedRms = (double[])frameRmsDb.Clone();
        Array.Sort(sortedRms);
        double medianDb = sortedRms[sortedRms.Length / 2];
        double p10Db = sortedRms[Math.Max(0, (int)(sortedRms.Length * 0.10))];
        double maxDb = sortedRms[^1];

        // Distinguish speech with quiet pauses from steady continuous signals.
        bool hasQuietPauses = (maxDb - medianDb) >= 10.0;
        double activeThreshold = hasQuietPauses ? Math.Max(medianDb + 10.0, MinSignalDb) : Math.Max(maxDb - 12.0, MinSignalDb);
        double quietThreshold = hasQuietPauses ? medianDb + 3.0 : double.NegativeInfinity;

        var activeAvg = new double[halfBins];
        var quietAvg = new double[halfBins];
        int activeCount = 0;
        int quietCount = 0;
        double activeRmsSum = 0;
        double quietRmsSum = 0;

        for (int fi = 0; fi < numFrames; fi++)
        {
            if (frameRmsDb[fi] >= activeThreshold)
            {
                activeCount++;
                activeRmsSum += Math.Pow(10.0, frameRmsDb[fi] / 10.0);
                var sp = frameSpectra[fi];
                for (int b = 0; b < halfBins; b++) activeAvg[b] += sp[b];
            }
            else if (frameRmsDb[fi] <= quietThreshold)
            {
                quietCount++;
                quietRmsSum += Math.Pow(10.0, frameRmsDb[fi] / 10.0);
                var sp = frameSpectra[fi];
                for (int b = 0; b < halfBins; b++) quietAvg[b] += sp[b];
            }
        }

        double activeSeconds = (double)(activeCount * HopSize) / sr;
        double signalRmsDb = activeCount > 0 ? 10.0 * Math.Log10(Math.Max(activeRmsSum / activeCount, 1e-18)) : maxDb;
        double noiseFloorDb = quietCount >= 3 ? 10.0 * Math.Log10(Math.Max(quietRmsSum / quietCount, 1e-18)) : p10Db;
        double snrDb = Math.Max(0.0, signalRmsDb - noiseFloorDb);
        var quality = new MicQualityMetrics(noiseFloorDb, signalRmsDb, snrDb, clipped, dcOffset, IsDeadMic: false);

        if (maxDb < MinSignalDb || activeCount == 0 || activeSeconds < MinActiveSeconds)
        {
            return new BandwidthResult(BandwidthClass.InsufficientSignal, 0, nyquist, sr, false, false,
                double.NegativeInfinity, activeSeconds, Array.Empty<SpectrumBand>(), quality,
                $"Not enough signal ({activeSeconds:0.1} s active) — speak during the test.", "Low signal");
        }

        for (int b = 0; b < halfBins; b++) activeAvg[b] /= activeCount;
        bool hasNoiseFloor = quietCount >= 3;
        if (hasNoiseFloor)
        {
            for (int b = 0; b < halfBins; b++) quietAvg[b] /= quietCount;
        }

        return EvaluateSpectrum(activeAvg, hasNoiseFloor ? quietAvg : null, sr, activeSeconds, quality);
    }

    /// <summary>Evaluates an averaged linear-power spectrum (half-FFT bins) for live or recorded bandwidth classification.</summary>
    public static BandwidthResult EvaluateSpectrum(
        double[] powerBins,
        double[]? quietPowerBins,
        int sampleRate,
        double activeSeconds,
        MicQualityMetrics quality)
    {
        double nyquist = sampleRate / 2.0;
        double binHz = (double)sampleRate / (powerBins.Length * 2);

        // Smooth into 1/6-octave bands from 50 Hz up to 0.96 * Nyquist.
        var bands = new List<SpectrumBand>();
        var quietBands = quietPowerBins is not null ? new List<double>() : null;
        double step = Math.Pow(2.0, 1.0 / 6.0);
        double halfStep = Math.Pow(2.0, 1.0 / 12.0);
        double maxCenter = nyquist * 0.96;

        for (double center = 50.0; center <= maxCenter; center *= step)
        {
            double loHz = center / halfStep;
            double hiHz = Math.Min(nyquist, center * halfStep);
            int bLo = Math.Max(1, (int)Math.Floor(loHz / binHz));
            int bHi = Math.Min(powerBins.Length - 1, (int)Math.Ceiling(hiHz / binHz));
            if (bHi < bLo) continue;

            double sum = 0;
            double qSum = 0;
            int cnt = 0;
            for (int b = bLo; b <= bHi; b++)
            {
                sum += powerBins[b];
                if (quietPowerBins is not null) qSum += quietPowerBins[b];
                cnt++;
            }
            double avgDb = 10.0 * Math.Log10(Math.Max(sum / Math.Max(1, cnt), 1e-18));
            bands.Add(new SpectrumBand(center, avgDb));
            if (quietBands is not null)
            {
                quietBands.Add(10.0 * Math.Log10(Math.Max(qSum / Math.Max(1, cnt), 1e-18)));
            }
        }

        if (bands.Count == 0)
        {
            return new BandwidthResult(BandwidthClass.InsufficientSignal, 0, nyquist, sampleRate, false, false,
                double.NegativeInfinity, activeSeconds, bands, quality, "Not enough signal.", "No signal");
        }

        // Reference level: mean dB in the 300 Hz – 3,000 Hz speech band.
        double refSum = 0;
        int refCount = 0;
        foreach (var b in bands)
        {
            if (b.CenterHz >= 300.0 && b.CenterHz <= 3000.0)
            {
                refSum += b.LevelDb;
                refCount++;
            }
        }
        double refDb = refCount > 0 ? refSum / refCount : bands.Max(b => b.LevelDb);
        double levelFloor = refDb - CutoffDropDb;

        // Walk upward above 300 Hz to find the highest band still within 45 dB of reference and above the quiet floor.
        int cutoffIdx = -1;
        for (int i = 0; i < bands.Count; i++)
        {
            bool aboveRef = bands[i].LevelDb >= levelFloor;
            bool aboveQuiet = quietBands is null || bands[i].LevelDb >= quietBands[i] + 6.0;
            if (aboveRef && aboveQuiet)
            {
                cutoffIdx = i;
            }
        }

        if (cutoffIdx < 0)
        {
            return new BandwidthResult(BandwidthClass.InsufficientSignal, 0, nyquist, sampleRate, false, false,
                refDb, activeSeconds, bands, quality, "Not enough signal above noise floor to estimate bandwidth.", "No signal");
        }

        double cutoffHz = bands[cutoffIdx].CenterHz;

        // Check for a steep codec "brick wall" (>= 25 dB drop within one or two 1/6-octave steps after cutoff).
        bool isSharp = false;
        if (cutoffIdx + 1 < bands.Count)
        {
            double drop1 = bands[cutoffIdx].LevelDb - bands[cutoffIdx + 1].LevelDb;
            double drop2 = cutoffIdx + 2 < bands.Count ? bands[cutoffIdx].LevelDb - bands[cutoffIdx + 2].LevelDb : drop1;
            isSharp = drop1 >= SharpDropThresholdDb || drop2 >= SharpDropThresholdDb;
        }

        bool isFormatLimited = cutoffIdx >= bands.Count - 1 || cutoffHz >= nyquist * 0.85;
        BandwidthClass classification = Classify(cutoffHz);

        string formatText = $"{sampleRate / 1000.0:0.#} kHz";
        string cutoffText = cutoffHz >= 1000 ? $"{cutoffHz / 1000.0:0.0} kHz" : $"{cutoffHz:0} Hz";
        string slopeText = isFormatLimited ? "limited by device format" : isSharp ? "sharp cutoff" : "gradual roll-off";

        string classDesc = classification switch
        {
            BandwidthClass.Narrowband => "narrowband call quality (e.g. HFP CVSD)",
            BandwidthClass.Wideband => "wideband call quality (e.g. HFP mSBC)",
            BandwidthClass.SuperWideband => "super-wideband (e.g. LE Audio LC3)",
            BandwidthClass.FullBand => "full band",
            _ => "insufficient signal",
        };

        string badge = classification switch
        {
            BandwidthClass.Narrowband => $"Narrowband (~{cutoffText})",
            BandwidthClass.Wideband => $"Wideband (~{cutoffText})",
            BandwidthClass.SuperWideband => $"Super-wideband (~{cutoffText})",
            BandwidthClass.FullBand => $"Full band (~{cutoffText})",
            _ => "Low signal",
        };

        string summary = $"Bandwidth: ≈ {cutoffText} ({slopeText}) — {classDesc}. Format {formatText}.";
        return new BandwidthResult(classification, cutoffHz, nyquist, sampleRate, isSharp, isFormatLimited,
            refDb, activeSeconds, bands, quality, summary, badge);
    }

    public static BandwidthClass Classify(double cutoffHz) => cutoffHz switch
    {
        <= 0 => BandwidthClass.InsufficientSignal,
        <= 4500.0 => BandwidthClass.Narrowband,
        <= 8500.0 => BandwidthClass.Wideband,
        <= 16500.0 => BandwidthClass.SuperWideband,
        _ => BandwidthClass.FullBand,
    };

    private static float[] BuildHannWindow(int n)
    {
        var w = new float[n];
        for (int i = 0; i < n; i++)
        {
            w[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1))));
        }
        return w;
    }
}
