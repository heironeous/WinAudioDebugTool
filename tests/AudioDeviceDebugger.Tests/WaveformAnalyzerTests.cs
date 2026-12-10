using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public sealed class WaveformAnalyzerTests
{
    [Fact]
    public void Analyze_detects_clips_silence_gaps_discontinuities_and_noise_floor()
    {
        int sr = 10000; // 10 kHz mono, 1.0 s = 10000 frames
        var samples = new float[sr];

        // First 0.3 s: clean -20 dB tone (0.1 amp)
        for (int i = 0; i < 3000; i++) samples[i] = 0.1f * (float)Math.Sin(2 * Math.PI * 440 * i / sr);

        // Middle 0.3 s (3000..6000): complete silence gap (0.3 s >= 0.1 s)
        // Last 0.4 s (6000..10000): normal signal + 5 clipped samples at frame 8000
        for (int i = 6000; i < 10000; i++) samples[i] = 0.2f * (float)Math.Sin(2 * Math.PI * 440 * i / sr);
        for (int i = 8000; i < 8005; i++) samples[i] = 1.0f;

        var take = new RecordedTake(samples, 1, sr, CaptureMode.Raw, glitches: 1, discontinuityFrames: [5000]);
        var summary = WaveformAnalyzer.Analyze(take, bucketCount: 100);

        Assert.Equal(100, summary.Buckets.Count);
        Assert.Equal(5, summary.ClippedSampleCount);
        Assert.Contains(summary.Buckets, b => b.HasClip);
        Assert.Single(summary.SilenceGaps);
        Assert.InRange(summary.SilenceGaps[0].DurationSeconds, 0.25, 0.35);
        Assert.Single(summary.DiscontinuityFractions);
        Assert.InRange(summary.DiscontinuityFractions[0], 0.49, 0.51);
        Assert.Contains("5 clips", summary.Caption);
        Assert.Contains("1 silence gap", summary.Caption);
        Assert.Contains("1 glitch", summary.Caption);
    }

    [Fact]
    public void Analyze_handles_empty_take()
    {
        var take = new RecordedTake([], 1, 48000);
        var summary = WaveformAnalyzer.Analyze(take);
        Assert.Empty(summary.Buckets);
        Assert.Equal(0, summary.ClippedSampleCount);
    }
}
