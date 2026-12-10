using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>One time bucket of a take's waveform envelope.</summary>
public readonly record struct WaveformBucket(float Min, float Max, float Rms, bool HasClip, bool IsSilent);

/// <summary>A contiguous silence gap in normalized [0..1] timeline coordinates.</summary>
public readonly record struct SilenceGap(double StartFraction, double EndFraction, double DurationSeconds);

/// <summary>Precomputed waveform envelope and diagnostic markers (noise floor, clipping spikes, silence gaps,
/// WASAPI discontinuity timestamps) for rendering and comparing recorded takes.</summary>
public sealed record WaveformSummary(
    IReadOnlyList<WaveformBucket> Buckets,
    IReadOnlyList<SilenceGap> SilenceGaps,
    IReadOnlyList<double> DiscontinuityFractions,
    int ClippedSampleCount,
    double NoiseFloorDb,
    double DurationSeconds)
{
    public string Caption
    {
        get
        {
            string floor = double.IsNegativeInfinity(NoiseFloorDb) ? "−∞ dB" : $"{NoiseFloorDb:0.0} dB".Replace('-', '−');
            var parts = new List<string> { $"Floor {floor}" };
            if (ClippedSampleCount > 0) parts.Add($"{ClippedSampleCount} clip{(ClippedSampleCount == 1 ? "" : "s")}");
            if (SilenceGaps.Count > 0) parts.Add($"{SilenceGaps.Count} silence gap{(SilenceGaps.Count == 1 ? "" : "s")}");
            if (DiscontinuityFractions.Count > 0) parts.Add($"{DiscontinuityFractions.Count} glitch{(DiscontinuityFractions.Count == 1 ? "" : "es")}");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>Pure waveform and marker extractor for <see cref="RecordedTake"/>.</summary>
public static class WaveformAnalyzer
{
    public const float ClipThreshold = 0.99f;
    public const double SilenceThresholdDb = -60.0;
    public const double MinSilenceGapSeconds = 0.10;

    public static WaveformSummary Analyze(RecordedTake take, int bucketCount = 180)
    {
        ArgumentNullException.ThrowIfNull(take);
        int frames = take.Frames;
        if (frames <= 0 || take.Channels <= 0 || take.SampleRate <= 0)
        {
            return new WaveformSummary([], [], [], 0, double.NegativeInfinity, 0);
        }

        int buckets = Math.Clamp(bucketCount, 16, Math.Max(16, frames));
        var result = new WaveformBucket[buckets];
        double silenceAmp = Math.Pow(10.0, SilenceThresholdDb / 20.0);
        int channels = take.Channels;
        float[] samples = take.Interleaved;
        int totalClipped = 0;

        var bucketRmsList = new double[buckets];

        for (int b = 0; b < buckets; b++)
        {
            int startFrame = (int)((long)b * frames / buckets);
            int endFrame = Math.Max(startFrame + 1, (int)((long)(b + 1) * frames / buckets));
            if (endFrame > frames) endFrame = frames;

            float min = 0f, max = 0f;
            double sumSq = 0;
            int count = 0;
            bool clipped = false;

            for (int f = startFrame; f < endFrame; f++)
            {
                int baseIdx = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    float s = samples[baseIdx + c];
                    if (s < min) min = s;
                    if (s > max) max = s;
                    sumSq += (double)s * s;
                    count++;
                    if (Math.Abs(s) >= ClipThreshold)
                    {
                        clipped = true;
                        totalClipped++;
                    }
                }
            }

            float rms = count > 0 ? (float)Math.Sqrt(sumSq / count) : 0f;
            bucketRmsList[b] = rms;
            bool isSilent = rms < silenceAmp;
            result[b] = new WaveformBucket(min, max, rms, clipped, isSilent);
        }

        double durationSec = (double)frames / take.SampleRate;
        double bucketDuration = durationSec / buckets;

        // Detect contiguous silence runs >= MinSilenceGapSeconds.
        var gaps = new List<SilenceGap>();
        int runStart = -1;
        for (int b = 0; b <= buckets; b++)
        {
            bool silent = b < buckets && result[b].IsSilent;
            if (silent && runStart < 0)
            {
                runStart = b;
            }
            else if (!silent && runStart >= 0)
            {
                double gapDur = (b - runStart) * bucketDuration;
                if (gapDur >= MinSilenceGapSeconds)
                {
                    gaps.Add(new SilenceGap((double)runStart / buckets, (double)b / buckets, gapDur));
                }
                runStart = -1;
            }
        }

        // Noise floor = 10th percentile of bucket RMS in dBFS.
        Array.Sort(bucketRmsList);
        int p10Index = Math.Clamp((int)(buckets * 0.10), 0, buckets - 1);
        double noiseFloorDb = LevelScale.ToDb(bucketRmsList[p10Index]);

        // Map WASAPI discontinuity frames to [0..1].
        var discontinuities = take.DiscontinuityFrames
            .Select(f => Math.Clamp((double)f / frames, 0.0, 1.0))
            .ToList();

        return new WaveformSummary(result, gaps, discontinuities, totalClipped, noiseFloorDb, durationSec);
    }
}
