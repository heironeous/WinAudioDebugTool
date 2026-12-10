using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using NAudio.Wave;

namespace AudioDeviceDebugger.Tests;

public class TestSignalGeneratorTests
{
    [Fact]
    public void GenerateSineMono_peaks_sharply_at_1kHz()
    {
        const int sr = 48_000;
        float[] samples = TestSignalGenerator.GenerateSineMono(sr, 1000.0, TimeSpan.FromSeconds(1.0), amplitude: 0.25f);

        Assert.Equal(sr, samples.Length);
        Assert.All(samples, s => Assert.True(float.IsFinite(s) && MathF.Abs(s) <= 0.26f));

        // Measure Goertzel / DFT magnitude at 1000 Hz vs 500 Hz and 2000 Hz over the steady middle section.
        double mag1000 = DftMagnitude(samples, 4800, 4800, sr, 1000.0);
        double mag500 = DftMagnitude(samples, 4800, 4800, sr, 500.0);
        double mag2000 = DftMagnitude(samples, 4800, 4800, sr, 2000.0);

        Assert.True(mag1000 > 0.20, $"Expected strong 1 kHz peak, got {mag1000}");
        Assert.True(mag1000 > mag500 * 50, $"Expected 1 kHz >> 500 Hz ({mag1000} vs {mag500})");
        Assert.True(mag1000 > mag2000 * 50, $"Expected 1 kHz >> 2 kHz ({mag1000} vs {mag2000})");
    }

    [Fact]
    public void GenerateLogSweepMono_rises_from_low_to_high_frequency()
    {
        const int sr = 48_000;
        float[] samples = TestSignalGenerator.GenerateLogSweepMono(sr, 50.0, 12_000.0, TimeSpan.FromSeconds(2.0));

        // Zero-crossing rate in first 200 ms should be much lower than in the last 200 ms.
        double earlyFreq = EstimateZeroCrossingFrequency(samples, 2000, 9600, sr);
        double lateFreq = EstimateZeroCrossingFrequency(samples, samples.Length - 11_600, 9600, sr);

        Assert.True(earlyFreq < 300, $"Expected low start frequency, got {earlyFreq:0.0} Hz");
        Assert.True(lateFreq > 5000, $"Expected high end frequency, got {lateFreq:0.0} Hz");
    }

    [Fact]
    public void GeneratePinkNoiseMono_has_negative_spectral_slope()
    {
        const int sr = 48_000;
        float[] samples = TestSignalGenerator.GeneratePinkNoiseMono(sr, TimeSpan.FromSeconds(2.0), targetRms: 0.16f);

        // RMS should be close to targetRms.
        double rms = Math.Sqrt(samples.Select(s => (double)s * s).Average());
        Assert.InRange(rms, 0.12, 0.20);

        // Pink noise (-3 dB/oct) must have substantially more energy per Hz at 200 Hz than at 8000 Hz.
        double lowEnergy = AverageBandPower(samples, sr, 150, 400);
        double highEnergy = AverageBandPower(samples, sr, 6000, 10_000);
        Assert.True(lowEnergy > highEnergy * 5.0, $"Expected pink slope (low {lowEnergy} >> high {highEnergy})");
    }

    [Fact]
    public void GeneratePolarityStereo_is_in_phase_first_and_inverted_second()
    {
        const int sr = 48_000;
        var phase = TimeSpan.FromSeconds(0.5);
        var gap = TimeSpan.FromSeconds(0.1);
        var (left, right) = TestSignalGenerator.GeneratePolarityStereo(sr, phase, gap);

        int phaseFrames = (int)(phase.TotalSeconds * sr);
        int gapFrames = (int)(gap.TotalSeconds * sr);

        double corrInPhase = Correlation(left, right, 1000, phaseFrames - 2000);
        double corrOutOfPhase = Correlation(left, right, phaseFrames + gapFrames + 1000, phaseFrames - 2000);

        Assert.True(corrInPhase > 0.99, $"Expected in-phase correlation > 0.99, got {corrInPhase}");
        Assert.True(corrOutOfPhase < -0.99, $"Expected out-of-phase correlation < -0.99, got {corrOutOfPhase}");
    }

    [Fact]
    public void CreateOutputProvider_spoken_labels_isolates_left_and_right_channels()
    {
        var mix = WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2);
        var (provider, duration) = TestSignalGenerator.CreateOutputProvider(
            OutputTestSignal.SpokenChannelLabels, mix, trySapi: false);

        Assert.Equal(2, provider.WaveFormat.Channels);
        Assert.True(duration.TotalSeconds > 1.0);

        var buf = new float[(int)(duration.TotalSeconds * 48_000) * 2 + 4096];
        int totalRead = 0;
        int n;
        while ((n = provider.Read(buf, totalRead, Math.Min(4096, buf.Length - totalRead))) > 0)
        {
            totalRead += n;
        }
        Assert.True(totalRead > 0);

        int totalFrames = totalRead / 2;
        int firstQuarter = totalFrames / 4;
        int thirdQuarter = totalFrames * 3 / 4;

        // During Left segment (early), L has energy and R is silent; during Right segment (late), R has energy and L is silent.
        double earlyL = 0, earlyR = 0, lateL = 0, lateR = 0;
        for (int f = 0; f < firstQuarter; f++)
        {
            earlyL += buf[f * 2] * buf[f * 2];
            earlyR += buf[f * 2 + 1] * buf[f * 2 + 1];
        }
        for (int f = thirdQuarter; f < totalFrames; f++)
        {
            lateL += buf[f * 2] * buf[f * 2];
            lateR += buf[f * 2 + 1] * buf[f * 2 + 1];
        }

        Assert.True(earlyL > 1.0 && earlyR == 0.0, $"Expected Left-only early (L={earlyL}, R={earlyR})");
        Assert.True(lateR > 1.0 && lateL == 0.0, $"Expected Right-only late (L={lateL}, R={lateR})");
    }

    [Theory]
    [InlineData(OutputTestSignal.Sine1kHz, 1)]
    [InlineData(OutputTestSignal.FrequencySweep, 2)]
    [InlineData(OutputTestSignal.PinkNoise, 6)]
    [InlineData(OutputTestSignal.StereoPolarity, 2)]
    [InlineData(OutputTestSignal.StereoPolarity, 6)]
    public void CreateOutputProvider_matches_target_mix_channel_count(OutputTestSignal signal, int channels)
    {
        var mix = WaveFormat.CreateIeeeFloatWaveFormat(44_100, channels);
        var (provider, duration) = TestSignalGenerator.CreateOutputProvider(signal, mix, trySapi: false);

        Assert.Equal(44_100, provider.WaveFormat.SampleRate);
        Assert.Equal(channels, provider.WaveFormat.Channels);
        Assert.True(duration.TotalSeconds > 1.0);

        var chunk = new float[channels * 512];
        int read = provider.Read(chunk, 0, chunk.Length);
        Assert.Equal(chunk.Length, read);
    }

    private static double DftMagnitude(float[] samples, int offset, int length, int sampleRate, double freqHz)
    {
        double re = 0, im = 0;
        double step = 2.0 * Math.PI * freqHz / sampleRate;
        for (int i = 0; i < length; i++)
        {
            double angle = step * i;
            re += samples[offset + i] * Math.Cos(angle);
            im -= samples[offset + i] * Math.Sin(angle);
        }
        return 2.0 * Math.Sqrt(re * re + im * im) / length;
    }

    private static double EstimateZeroCrossingFrequency(float[] samples, int offset, int length, int sampleRate)
    {
        int crossings = 0;
        for (int i = 1; i < length; i++)
        {
            if ((samples[offset + i - 1] <= 0 && samples[offset + i] > 0) ||
                (samples[offset + i - 1] >= 0 && samples[offset + i] < 0))
            {
                crossings++;
            }
        }
        double seconds = (double)length / sampleRate;
        return crossings / (2.0 * seconds);
    }

    private static double AverageBandPower(float[] samples, int sampleRate, double minHz, double maxHz)
    {
        double sum = 0;
        int steps = 10;
        for (int k = 0; k < steps; k++)
        {
            double f = minHz + (maxHz - minHz) * k / (steps - 1);
            double m = DftMagnitude(samples, 4096, 8192, sampleRate, f);
            sum += m * m;
        }
        return sum / steps;
    }

    private static double Correlation(float[] a, float[] b, int offset, int length)
    {
        double num = 0, da = 0, db = 0;
        for (int i = 0; i < length; i++)
        {
            double va = a[offset + i];
            double vb = b[offset + i];
            num += va * vb;
            da += va * va;
            db += vb * vb;
        }
        return num / Math.Sqrt(da * db);
    }
}
