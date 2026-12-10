using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using NAudio.Dsp;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class BandwidthAnalyzerTests
{
    private static RecordedTake MakeFilteredNoise(int sampleRate, double durationSec, double? lowPassHz, float amplitude = 0.25f)
    {
        int frames = (int)(sampleRate * durationSec);
        var samples = new float[frames];
        var rng = new Random(42);
        for (int i = 0; i < frames; i++)
        {
            samples[i] = (float)((rng.NextDouble() * 2.0 - 1.0) * amplitude);
        }

        if (lowPassHz is { } fc && fc < sampleRate / 2.0)
        {
            // Cascade 8 second-order Butterworth stages (16th-order low-pass, ~96 dB/oct) to simulate a codec brick-wall cutoff.
            var stages = Enumerable.Range(0, 8)
                .Select(_ => BiQuadFilter.LowPassFilter(sampleRate, (float)fc, 0.707f))
                .ToArray();
            for (int i = 0; i < frames; i++)
            {
                float s = samples[i];
                for (int k = 0; k < stages.Length; k++) s = stages[k].Transform(s);
                samples[i] = s;
            }
        }

        return new RecordedTake(samples, channels: 1, sampleRate: sampleRate, CaptureMode.Standard);
    }

    [Theory]
    [InlineData(3400.0, BandwidthClass.Narrowband)]
    [InlineData(7000.0, BandwidthClass.Wideband)]
    [InlineData(14000.0, BandwidthClass.SuperWideband)]
    public void Analyze_classifies_low_passed_noise_cutoffs(double lowPassHz, BandwidthClass expected)
    {
        var take = MakeFilteredNoise(sampleRate: 48000, durationSec: 2.5, lowPassHz: lowPassHz);
        var result = BandwidthAnalyzer.Analyze(take);

        Assert.Equal(expected, result.Classification);
        Assert.False(result.IsFormatLimited);
        Assert.NotEmpty(result.Bands);
        Assert.Contains("Bandwidth:", result.SummaryText);
    }

    [Fact]
    public void Analyze_classifies_unfiltered_48khz_noise_as_full_band()
    {
        var take = MakeFilteredNoise(sampleRate: 48000, durationSec: 2.5, lowPassHz: null);
        var result = BandwidthAnalyzer.Analyze(take);

        Assert.Equal(BandwidthClass.FullBand, result.Classification);
        Assert.True(result.IsFormatLimited);
        Assert.Contains("limited by device format", result.SummaryText);
    }

    [Fact]
    public void Analyze_marks_16khz_format_as_format_limited_wideband()
    {
        var take = MakeFilteredNoise(sampleRate: 16000, durationSec: 2.5, lowPassHz: null);
        var result = BandwidthAnalyzer.Analyze(take);

        Assert.Equal(BandwidthClass.Wideband, result.Classification);
        Assert.True(result.IsFormatLimited);
        Assert.Contains("16 kHz", result.SummaryText);
    }

    [Fact]
    public void Analyze_detects_dead_mic_all_zero_buffer()
    {
        var take = new RecordedTake(new float[48000 * 2], channels: 1, sampleRate: 48000, CaptureMode.Standard);
        var result = BandwidthAnalyzer.Analyze(take);

        Assert.Equal(BandwidthClass.InsufficientSignal, result.Classification);
        Assert.True(result.Quality.IsDeadMic);
        Assert.Contains("Dead mic", result.Quality.ShortSummary);
    }

    [Fact]
    public void Analyze_returns_insufficient_signal_for_short_or_quiet_recording()
    {
        // Too short (< 1 s)
        var shortTake = MakeFilteredNoise(48000, 0.3, null);
        Assert.Equal(BandwidthClass.InsufficientSignal, BandwidthAnalyzer.Analyze(shortTake).Classification);

        // Very quiet room noise (-75 dBFS)
        var quietTake = MakeFilteredNoise(48000, 2.5, null, amplitude: 0.0002f);
        Assert.Equal(BandwidthClass.InsufficientSignal, BandwidthAnalyzer.Analyze(quietTake).Classification);
    }

    [Fact]
    public void Analyze_reports_clipped_samples_and_dc_offset()
    {
        var take = MakeFilteredNoise(48000, 2.0, null, amplitude: 0.25f);
        var samples = (float[])take.Interleaved.Clone();
        for (int i = 0; i < samples.Length; i++) samples[i] = Math.Clamp(samples[i] + 0.05f, -1f, 1f);
        samples[10] = 1.0f;
        samples[11] = -0.995f;

        var modded = new RecordedTake(samples, 1, 48000, CaptureMode.Standard);
        var result = BandwidthAnalyzer.Analyze(modded);

        Assert.True(result.Quality.ClippedSamples >= 2);
        Assert.InRange(result.Quality.DcOffset, 0.03, 0.07);
        Assert.Contains("clipped", result.Quality.ShortSummary);
        Assert.Contains("DC", result.Quality.ShortSummary);
    }

    [Fact]
    public void LiveSpectrumAccumulator_emits_frames_for_active_and_quiet_streams()
    {
        var acc = new LiveSpectrumAccumulator(48000);
        // Push silence: should emit a quiet/idle frame once 4096 samples arrive.
        var silence = new float[4096];
        var quiet = acc.PushInterleaved(silence, channels: 1);
        Assert.NotNull(quiet);
        Assert.Equal("Quiet / idle", quiet!.BadgeText);
        Assert.NotEmpty(quiet.Bands);

        // Push broadband noise for several hops: should classify as FullBand.
        var noiseTake = MakeFilteredNoise(48000, 0.5, null, amplitude: 0.3f);
        var active = acc.PushInterleaved(noiseTake.Interleaved, channels: 1);
        Assert.NotNull(active);
        Assert.Equal(BandwidthClass.FullBand, active!.Classification);
        Assert.Contains("Full band", active.BadgeText);
    }
}
