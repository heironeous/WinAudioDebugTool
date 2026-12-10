using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Tests;

public class LevelGraphTests
{
    [Fact]
    public void LevelScale_SupportsQuiet90DbFloor()
    {
        // -72 dBFS is below the default -60 dB floor, so 0 on -60 dB scale, but 0.2 on -90 dB scale.
        double peakMinus72 = Math.Pow(10.0, -72.0 / 20.0);

        Assert.Equal(0.0, LevelScale.ToMeter(peakMinus72, LevelScale.FloorDb), 4);
        Assert.Equal(0.2, LevelScale.ToMeter(peakMinus72, LevelScale.QuietFloorDb), 3);
        Assert.Equal("< -60 dBFS", LevelScale.Format(peakMinus72, LevelScale.FloorDb));
        Assert.Equal("-72.0 dBFS", LevelScale.Format(peakMinus72, LevelScale.QuietFloorDb));
    }

    [Fact]
    public void LevelScale_IsClippingDetectsMinusHalfDbThreshold()
    {
        double below = Math.Pow(10.0, -0.6 / 20.0);
        double at = Math.Pow(10.0, -0.5 / 20.0);
        double full = 1.0;

        Assert.False(LevelScale.IsClipping(below));
        Assert.True(LevelScale.IsClipping(at + 1e-6));
        Assert.True(LevelScale.IsClipping(full));
        Assert.False(LevelScale.IsClipping(0));
    }

    [Fact]
    public void SampleIndexAtX_MapsPartialAndFullRollingBuffers()
    {
        // 150 max samples, 300 px wide -> stepX = 300/149.
        // Only 10 samples populated -> slots 140..149.
        Assert.Equal(-1, LevelGraphMath.SampleIndexAtX(10, 300, 150, 10));
        Assert.Equal(9, LevelGraphMath.SampleIndexAtX(300, 300, 150, 10));
        Assert.Equal(0, LevelGraphMath.SampleIndexAtX(0, 300, 150, 150));
        Assert.Equal(149, LevelGraphMath.SampleIndexAtX(300, 300, 150, 150));
    }

    [Fact]
    public void EventMarkerX_MapsWithinWindowAndReturnsNullWhenExpired()
    {
        var newest = new DateTimeOffset(2026, 12, 10, 12, 0, 15, TimeSpan.Zero);
        // 150 samples at 0.1 s -> 14.9 s window, 298 px wide
        double? xNow = LevelGraphMath.EventMarkerX(newest, newest, 298, 150, 0.1);
        double? xMid = LevelGraphMath.EventMarkerX(newest.AddSeconds(-7.45), newest, 298, 150, 0.1);
        double? xOld = LevelGraphMath.EventMarkerX(newest.AddSeconds(-20), newest, 298, 150, 0.1);

        Assert.NotNull(xNow);
        Assert.Equal(298, xNow!.Value, 2);
        Assert.NotNull(xMid);
        Assert.Equal(149, xMid!.Value, 2);
        Assert.Null(xOld);
    }

    [Fact]
    public void FormatHoverReadout_IncludesAgeDbAndOptionalEventLabel()
    {
        double peakMinus20 = Math.Pow(10.0, -20.0 / 20.0);

        Assert.Equal("now · -20.0 dBFS", LevelGraphMath.FormatHoverReadout(peakMinus20, -60, TimeSpan.Zero));
        Assert.Equal("-3.5s · -20.0 dBFS · Mute: Muted",
            LevelGraphMath.FormatHoverReadout(peakMinus20, -60, TimeSpan.FromSeconds(3.5), "Mute: Muted"));
    }
}
