using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public sealed class ReliabilityStatsTests
{
    [Fact]
    public void Summarize_counts_disconnects_per_day_glitches_defaults_and_call_mode_duration()
    {
        var t0 = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
        const string micId = "{0.0.1.00000000}.{11111111-1111-1111-1111-111111111111}";
        const string spkId = "{0.0.0.00000000}.{22222222-2222-2222-2222-222222222222}";

        var events = new[]
        {
            new AudioEvent { Timestamp = t0, Kind = AudioEventKind.SessionStarted, Source = AudioEventSource.Windows, DeviceId = micId, DeviceName = "Jabra Mic", Direction = AudioDirection.Input, Detail = "Webex started streaming (PID 100)" },
            new AudioEvent { Timestamp = t0.AddMinutes(15), Kind = AudioEventKind.SessionStopped, Source = AudioEventSource.Windows, DeviceId = micId, DeviceName = "Jabra Mic", Direction = AudioDirection.Input, Detail = "Webex stopped streaming (PID 100)" },
            new AudioEvent { Timestamp = t0.AddMinutes(20), Kind = AudioEventKind.StateChanged, Source = AudioEventSource.Windows, DeviceId = micId, DeviceName = "Jabra Mic", Direction = AudioDirection.Input, Detail = "Active → Unplugged" },
            new AudioEvent { Timestamp = t0.AddMinutes(25), Kind = AudioEventKind.StateChanged, Source = AudioEventSource.Windows, DeviceId = micId, DeviceName = "Jabra Mic", Direction = AudioDirection.Input, Detail = "Unplugged → Active" },
            new AudioEvent { Timestamp = t0.AddMinutes(30), Kind = AudioEventKind.Glitch, Source = AudioEventSource.Windows, DeviceId = spkId, DeviceName = "Jabra Speakers", Direction = AudioDirection.Output, Detail = "Audio engine glitch", Count = 3 },
            new AudioEvent { Timestamp = t0.AddMinutes(31), Kind = AudioEventKind.DefaultChanged, Source = AudioEventSource.Windows, DeviceId = spkId, DeviceName = "Jabra Speakers", Direction = AudioDirection.Output, Detail = "Became default output" },
            new AudioEvent { Timestamp = t0.AddMinutes(40), Kind = AudioEventKind.StateChanged, Source = AudioEventSource.Windows, DeviceId = micId, DeviceName = "Jabra Mic", Direction = AudioDirection.Input, Detail = "Active → Not present" },
        };

        var report = ReliabilityStatsService.Summarize(events, daysCovered: 2);

        Assert.Equal(2, report.DaysCovered);
        Assert.Equal(7, report.TotalEvents);
        Assert.Equal(2, report.TotalDisconnects);
        Assert.Equal(3, report.TotalStreamResetsAndGlitches);
        Assert.Equal(1, report.TotalDefaultChanges);
        Assert.Equal(TimeSpan.FromMinutes(15), report.TotalCallModeDuration);

        var mic = report.Devices.Single(d => d.DeviceKey == micId);
        Assert.Equal(2, mic.Disconnects);
        Assert.Equal(1.0, mic.DisconnectsPerDay);
        Assert.Equal(1, mic.MicSessions);
        Assert.Equal(TimeSpan.FromMinutes(15), mic.CallModeDuration);

        var spk = report.Devices.Single(d => d.DeviceKey == spkId);
        Assert.Equal(3, spk.StreamResetsAndGlitches);
        Assert.Equal(1, spk.DefaultChanges);

        string formatted = ReliabilityStatsService.FormatReport(report);
        Assert.Contains("Jabra Mic", formatted);
        Assert.Contains("15 m 0 s", formatted);
        Assert.Contains("Jabra Speakers", formatted);
    }

    [Fact]
    public void Summarize_handles_empty_events_cleanly()
    {
        var report = ReliabilityStatsService.Summarize([], daysCovered: 5);
        Assert.Equal(5, report.DaysCovered);
        Assert.Empty(report.Devices);
        Assert.Contains("No disconnects", ReliabilityStatsService.FormatReport(report));
    }
}
