using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public class PerformanceOptimizationTests
{
    [Fact]
    public void VolumeWriteCoalescer_writes_first_edit_immediately_and_coalesces_drag_burst()
    {
        var now = new DateTimeOffset(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);
        var writes = new List<(string DeviceId, float Scalar)>();
        var coalescer = new VolumeWriteCoalescer(
            TimeSpan.FromMilliseconds(35),
            (id, v) => writes.Add((id, v)),
            () => now);

        // First edit goes through immediately.
        Assert.True(coalescer.Submit("dev-1", 0.20f));
        Assert.Single(writes);
        Assert.Equal(("dev-1", 0.20f), writes[0]);
        Assert.False(coalescer.HasPending);

        // Rapid drag updates within 35 ms are coalesced to the latest value only.
        now = now.AddMilliseconds(10);
        Assert.False(coalescer.Submit("dev-1", 0.30f));
        now = now.AddMilliseconds(10);
        Assert.False(coalescer.Submit("dev-1", 0.55f));
        now = now.AddMilliseconds(5);
        Assert.False(coalescer.Submit("dev-1", 0.72f));
        Assert.Single(writes);
        Assert.True(coalescer.HasPending);

        // Flushing before interval elapsed does nothing.
        Assert.Equal(0, coalescer.FlushPending());
        Assert.Single(writes);

        // Once 35 ms have passed since the last write, FlushPending emits only the final 0.72f value.
        now = now.AddMilliseconds(15);
        Assert.Equal(1, coalescer.FlushPending());
        Assert.Equal(2, writes.Count);
        Assert.Equal(("dev-1", 0.72f), writes[1]);
        Assert.False(coalescer.HasPending);
    }

    [Fact]
    public void VolumeWriteCoalescer_tracks_devices_independently_and_flushes_immediately_when_forced()
    {
        var now = new DateTimeOffset(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);
        var writes = new List<(string DeviceId, float Scalar)>();
        var coalescer = new VolumeWriteCoalescer(
            TimeSpan.FromMilliseconds(50),
            (id, v) => writes.Add((id, v)),
            () => now);

        Assert.True(coalescer.Submit("dev-1", 0.1f));
        Assert.True(coalescer.Submit("dev-2", 0.9f));
        Assert.Equal(2, writes.Count);

        now = now.AddMilliseconds(10);
        Assert.False(coalescer.Submit("dev-1", 0.4f));
        Assert.False(coalescer.Submit("dev-2", 0.8f));

        Assert.True(coalescer.Flush("dev-1"));
        Assert.Equal(3, writes.Count);
        Assert.Equal(("dev-1", 0.4f), writes[2]);

        Assert.Equal(1, coalescer.FlushAll());
        Assert.Equal(4, writes.Count);
        Assert.Equal(("dev-2", 0.8f), writes[3]);
        Assert.False(coalescer.HasPending);
    }

    [Fact]
    public void ProcessCacheKey_distinguishes_recycled_pids_with_different_creation_times()
    {
        var k1 = new AudioSessionService.ProcessCacheKey(4242, 133_000_000_000_000_000L);
        var k2 = new AudioSessionService.ProcessCacheKey(4242, 133_000_000_050_000_000L);
        var k1Same = new AudioSessionService.ProcessCacheKey(4242, 133_000_000_000_000_000L);

        Assert.NotEqual(k1, k2);
        Assert.Equal(k1, k1Same);
    }

    [Fact]
    public void LevelSnapshot_batches_multiple_device_samples()
    {
        var s1 = new LevelSample { Timestamp = DateTime.UtcNow, MasterPeak = 0.5f, ChannelPeaks = [0.5f, 0.4f] };
        var s2 = new LevelSample { Timestamp = DateTime.UtcNow, MasterPeak = 0.2f, ChannelPeaks = [0.2f] };
        var args = new LevelsUpdatedEventArgs(new LevelSnapshot(new Dictionary<string, LevelSample>
        {
            ["out-1"] = s1,
            ["in-1"] = s2,
        }));

        Assert.Equal(2, args.Snapshot.Samples.Count);
        Assert.Equal(0.5f, args.Snapshot.Samples["out-1"].MasterPeak);
        Assert.Equal(0.2f, args.Snapshot.Samples["in-1"].MasterPeak);
    }
}
