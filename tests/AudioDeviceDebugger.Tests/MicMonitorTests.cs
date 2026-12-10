using AudioDeviceDebugger.Services;
using NAudio.Wave;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class MicMonitorTests
{
    [Theory]
    [InlineData(-0.5f, 0f)]
    [InlineData(0f, 0f)]
    [InlineData(0.75f, 0.75f)]
    [InlineData(1.5f, 1.5f)]
    [InlineData(3.0f, 1.5f)]
    [InlineData(float.NaN, 1.0f)]
    [InlineData(float.PositiveInfinity, 1.0f)]
    public void ClampGain_clamps_into_valid_range(float input, float expected) =>
        Assert.Equal(expected, MicMonitorHelpers.ClampGain(input));

    [Theory]
    [InlineData(0, 0f)]
    [InlineData(100, 1.0f)]
    [InlineData(150, 1.5f)]
    [InlineData(200, 1.5f)]
    public void PercentToGain_and_GainToPercent_roundtrip(double percent, float expectedGain)
    {
        float g = MicMonitorHelpers.PercentToGain(percent);
        Assert.Equal(expectedGain, g, precision: 3);
        Assert.Equal((int)Math.Round(expectedGain * 100), MicMonitorHelpers.GainToPercent(g));
    }

    [Fact]
    public void Validate_rejects_empty_device_ids()
    {
        Assert.Throws<ArgumentException>(() => MicMonitorHelpers.Validate("", "out"));
        Assert.Throws<ArgumentException>(() => MicMonitorHelpers.Validate("mic", "  "));
        MicMonitorHelpers.Validate("mic", "out");
    }

    [Theory]
    [InlineData("Speakers (Realtek(R) Audio)", 1, true)]
    [InlineData("ASUS VP28U (NVIDIA High Definition Audio)", 9, true)]
    [InlineData("USB Speaker Bar", 0, true)]
    [InlineData("Headphones (Jabra Evolve3 75)", 3, false)]
    [InlineData("Headset Earphone (Jabra Link 390)", 5, false)]
    public void BuildFeedbackWarning_warns_for_speakers_only(string name, int formFactor, bool expectWarning)
    {
        string? warning = MicMonitorHelpers.BuildFeedbackWarning(name, formFactor);
        Assert.Equal(expectWarning, warning is not null);
    }

    [Fact]
    public void GainSampleProvider_scales_and_clamps_samples()
    {
        var source = new FixedSampleProvider([0.5f, -0.5f, 0.8f, -0.9f]);
        var provider = new GainSampleProvider(source, initialGain: 1.5f);
        var buf = new float[4];

        int read = provider.Read(buf, 0, 4);

        Assert.Equal(4, read);
        Assert.Equal(0.75f, buf[0], precision: 4);
        Assert.Equal(-0.75f, buf[1], precision: 4);
        Assert.Equal(1.0f, buf[2], precision: 4);
        Assert.Equal(-1.0f, buf[3], precision: 4);
    }

    [Fact]
    public void GainSampleProvider_unity_gain_passes_through_unchanged()
    {
        var source = new FixedSampleProvider([0.25f, -0.4f]);
        var provider = new GainSampleProvider(source, initialGain: 1.0f);
        var buf = new float[2];

        int read = provider.Read(buf, 0, 2);

        Assert.Equal(2, read);
        Assert.Equal(0.25f, buf[0], precision: 4);
        Assert.Equal(-0.4f, buf[1], precision: 4);
    }

    private sealed class FixedSampleProvider(float[] samples) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, samples.Length);
            Array.Copy(samples, 0, buffer, offset, n);
            return n;
        }
    }
}
