using AudioDeviceDebugger.Services;
using NAudio.Wave;

namespace AudioDeviceDebugger.Tests;

public sealed class MultiOutputTests
{
    [Theory]
    [InlineData("ms-teams", "Microsoft Teams", true)]
    [InlineData("CiscoCollabHost", "Webex", true)]
    [InlineData("Zoom", "Zoom Workplace", true)]
    [InlineData("Discord", "Discord", true)]
    [InlineData("chrome", "Google Chrome", false)]
    [InlineData("Spotify", "Spotify", false)]
    [InlineData(null, null, false)]
    public void IsLikelyCallApp_detects_conferencing_apps(string? processName, string? displayName, bool expected)
    {
        Assert.Equal(expected, MultiOutputHelpers.IsLikelyCallApp(processName, displayName));
    }

    [Fact]
    public void BuildEchoWarning_warns_for_call_app_or_active_call()
    {
        Assert.Contains("Echo warning", MultiOutputHelpers.BuildEchoWarning("ms-teams", "Teams", false));
        Assert.Contains("Echo warning", MultiOutputHelpers.BuildEchoWarning("chrome", "Chrome", true));
        Assert.Null(MultiOutputHelpers.BuildEchoWarning("Spotify", "Spotify", false));
    }

    [Fact]
    public void ValidateDeviceMirror_rejects_same_source_and_target()
    {
        Assert.Throws<InvalidOperationException>(() =>
            MultiOutputHelpers.ValidateDeviceMirror("{0.0.0.00000000}.{1}", "{0.0.0.00000000}.{1}"));

        MultiOutputHelpers.ValidateDeviceMirror("{0.0.0.00000000}.{1}", "{0.0.0.00000000}.{2}");
    }

    [Fact]
    public void ClampDelayMs_bounds_to_supported_range()
    {
        Assert.Equal(0, MultiOutputHelpers.ClampDelayMs(-50));
        Assert.Equal(150, MultiOutputHelpers.ClampDelayMs(150));
        Assert.Equal(400, MultiOutputHelpers.ClampDelayMs(999));
    }

    [Fact]
    public void DelaySampleProvider_zero_delay_passes_through_unchanged()
    {
        float[] input = [0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f];
        var source = new ArraySampleProvider(input, WaveFormat.CreateIeeeFloatWaveFormat(1000, 2));
        var delay = new DelaySampleProvider(source, initialDelayMs: 0);

        float[] output = new float[input.Length];
        int read = delay.Read(output, 0, output.Length);

        Assert.Equal(input.Length, read);
        Assert.Equal(input, output);
    }

    [Fact]
    public void DelaySampleProvider_shifts_signal_by_exact_delay_frames()
    {
        // 1000 Hz stereo => 2 ms = 2 frames = 4 samples.
        float[] input = [1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f];
        var source = new ArraySampleProvider(input, WaveFormat.CreateIeeeFloatWaveFormat(1000, 2));
        var delay = new DelaySampleProvider(source, initialDelayMs: 2);

        float[] output = new float[input.Length];
        int read = delay.Read(output, 0, output.Length);

        Assert.Equal(8, read);
        Assert.Equal([0f, 0f, 0f, 0f, 1f, 2f, 3f, 4f], output);
    }

    private sealed class ArraySampleProvider(float[] samples, WaveFormat format) : ISampleProvider
    {
        private int _pos;
        public WaveFormat WaveFormat => format;

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, samples.Length - _pos);
            Array.Copy(samples, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
    }
}
