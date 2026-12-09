using System.IO;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public sealed class EventLogHistoryTests
{
    [Fact]
    public void TryParseJsonLine_roundtrips_exported_event_and_handles_invalid_lines()
    {
        var t0 = new DateTimeOffset(2026, 12, 8, 14, 3, 12, 456, TimeSpan.FromHours(1));
        var t1 = t0.AddMilliseconds(800);
        var original = new AudioEvent
        {
            Timestamp = t0,
            LastTimestamp = t1,
            Kind = AudioEventKind.VolumeChanged,
            Source = AudioEventSource.Windows,
            DeviceId = "{0.0.0.00000000}.{abc}",
            DeviceName = "Speakers",
            Direction = AudioDirection.Output,
            Detail = "Volume 50 % → 75 %",
            Count = 4,
        };

        string json = EventLogExporter.ToJsonLine(original);
        var parsed = EventLogExporter.TryParseJsonLine(json);

        Assert.NotNull(parsed);
        Assert.Equal(original.Timestamp, parsed.Timestamp);
        Assert.Equal(original.LastTimestamp, parsed.LastTimestamp);
        Assert.Equal(original.Kind, parsed.Kind);
        Assert.Equal(original.Source, parsed.Source);
        Assert.Equal(original.DeviceId, parsed.DeviceId);
        Assert.Equal(original.DeviceName, parsed.DeviceName);
        Assert.Equal(original.Direction, parsed.Direction);
        Assert.Equal(original.Detail, parsed.Detail);
        Assert.Equal(original.Count, parsed.Count);

        Assert.Null(EventLogExporter.TryParseJsonLine(""));
        Assert.Null(EventLogExporter.TryParseJsonLine("{not valid json"));
    }

    [Fact]
    public void EventLogFile_lists_and_reads_multiple_saved_days_newest_first()
    {
        string dir = Path.Combine(Path.GetTempPath(), "add-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var day1 = new DateOnly(2026, 12, 7);
            var day2 = new DateOnly(2026, 12, 8);
            var e1 = new AudioEvent
            {
                Timestamp = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero),
                LastTimestamp = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero),
                Kind = AudioEventKind.Started,
                Source = AudioEventSource.ThisApp,
                Detail = "Day 1 start",
            };
            var e2 = new AudioEvent
            {
                Timestamp = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero),
                LastTimestamp = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero),
                Kind = AudioEventKind.DefaultChanged,
                Source = AudioEventSource.Windows,
                DeviceName = "Jabra",
                Detail = "Default changed",
            };

            File.WriteAllLines(Path.Combine(dir, EventLogFile.FileName(day1)), [EventLogExporter.ToJsonLine(e1), "corrupt line"]);
            File.WriteAllLines(Path.Combine(dir, EventLogFile.FileName(day2)), [EventLogExporter.ToJsonLine(e2)]);

            var days = EventLogFile.ListLogDays(dir);
            Assert.Equal([day2, day1], days);

            var all = EventLogFile.ReadDays(dir, days);
            Assert.Equal(2, all.Count);
            Assert.Equal("Default changed", all[0].Detail);
            Assert.Equal("Day 1 start", all[1].Detail);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EventLogViewModel_history_mode_preserves_live_events_and_does_not_mark_history_unsaved()
    {
        var vm = new EventLogViewModel();
        var t0 = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        vm.Add(new AudioEvent { Timestamp = t0, Kind = AudioEventKind.Started, Source = AudioEventSource.ThisApp, Detail = "Live 1" });
        _ = vm.TakeUnsaved(null); // clear unsaved

        var hist = new AudioEvent { Timestamp = t0.AddDays(-1), LastTimestamp = t0.AddDays(-1), Kind = AudioEventKind.Error, Source = AudioEventSource.Windows, Detail = "Old error" };
        vm.ShowHistory([hist], "2026-12-08");

        Assert.True(vm.IsViewingHistory);
        Assert.Single(vm.Events);
        Assert.Equal("Old error", vm.Events[0].Detail);
        Assert.Empty(vm.TakeUnsaved(null)); // history is NOT queued for re-saving

        // New live event arriving while viewing history goes to live backup + unsaved queue.
        vm.Add(new AudioEvent { Timestamp = t0.AddSeconds(5), Kind = AudioEventKind.MuteChanged, Source = AudioEventSource.Windows, Detail = "Live 2" });
        Assert.Single(vm.Events); // still viewing history
        Assert.Single(vm.TakeUnsaved(null));

        vm.ExitHistoryMode();
        Assert.False(vm.IsViewingHistory);
        Assert.Equal(["Live 2", "Live 1"], vm.Events.Select(e => e.Detail).ToArray());
    }
}
