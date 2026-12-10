using AudioDeviceDebugger.Services;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class AudioLatencyTests
{
    [Theory]
    [InlineData(100_000L, 10.0)]
    [InlineData(30_000L, 3.0)]
    [InlineData(26_667L, 2.6667)]
    public void TicksToMs_converts_100ns_units(long ticks, double expectedMs) =>
        Assert.Equal(expectedMs, WasapiLatencyFormat.TicksToMs(ticks), precision: 4);

    [Theory]
    [InlineData(480u, 48000, 10.0)]
    [InlineData(128u, 48000, 2.6667)]
    [InlineData(441u, 44100, 10.0)]
    public void FramesToMs_converts_frames_at_sample_rate(uint frames, int rate, double expectedMs) =>
        Assert.Equal(expectedMs, WasapiLatencyFormat.FramesToMs(frames, rate), precision: 3);

    [Fact]
    public void ToInventoryRows_formats_all_wasapi_metrics_cleanly()
    {
        var metrics = new WasapiLatencyMetrics(
            SampleRate: 48000,
            DefaultPeriodMs: 10.0,
            MinimumPeriodMs: 3.0,
            BufferMinMs: 2.67,
            BufferMaxMs: 200.0,
            StreamLatencyMs: 5.33,
            EngineDefaultPeriodFrames: 480,
            EngineFundamentalPeriodFrames: 16,
            EngineMinPeriodFrames: 128,
            EngineMaxPeriodFrames: 480,
            EngineCurrentPeriodFrames: 480);

        var rows = WasapiLatencyFormat.ToInventoryRows(metrics);

        Assert.Equal(5, rows.Count);
        Assert.Contains(rows, r => r.Label == "Device period" && r.Value.Contains("10 ms") && r.Value.Contains("3 ms"));
        Assert.Contains(rows, r => r.Label == "Low-latency engine (Client3)" && r.Value.Contains("128 frames"));
        Assert.Contains(rows, r => r.Label == "Current engine period" && r.Value.Contains("480 frames"));
        Assert.Contains(rows, r => r.Label == "Buffer limits (event)" && r.Value.Contains("2.67 ms"));
        Assert.Contains(rows, r => r.Label == "Stream latency" && r.Value.Contains("5.33 ms"));
    }

    [Fact]
    public void ToInventoryRows_omits_optional_metrics_when_null()
    {
        var metrics = new WasapiLatencyMetrics(48000, 10.0, 3.0, null, null, null, null, null, null, null, null);
        var rows = WasapiLatencyFormat.ToInventoryRows(metrics);
        Assert.Single(rows);
        Assert.Equal("Device period", rows[0].Label);
    }
}
