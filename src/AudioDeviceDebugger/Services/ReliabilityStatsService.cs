using System.Text;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>Long-term reliability summary for one audio endpoint across saved daily event logs.</summary>
public sealed record DeviceReliabilityStats(
    string DeviceKey,
    string DeviceName,
    AudioDirection? Direction,
    int Disconnects,
    double DisconnectsPerDay,
    int StreamResetsAndGlitches,
    int DefaultChanges,
    int MicSessions,
    TimeSpan CallModeDuration);

/// <summary>Aggregated multi-day audio reliability report across all devices.</summary>
public sealed record ReliabilityReport(
    int DaysCovered,
    int TotalEvents,
    int TotalDisconnects,
    int TotalDefaultChanges,
    int TotalStreamResetsAndGlitches,
    TimeSpan TotalCallModeDuration,
    IReadOnlyList<DeviceReliabilityStats> Devices);

/// <summary>
/// Computes long-term per-device reliability statistics (disconnects per day, stream resets/glitches,
/// time spent in call mode, and default-device changes) from persisted daily <see cref="AudioEvent"/> logs.
/// </summary>
public static class ReliabilityStatsService
{
    public static ReliabilityReport SummarizeFromDirectory(string logDirectory, IReadOnlyList<AudioEvent>? unsavedLiveEvents = null)
    {
        var days = EventLogFile.ListLogDays(logDirectory);
        var events = EventLogFile.ReadDays(logDirectory, days).ToList();
        if (unsavedLiveEvents is { Count: > 0 })
        {
            var seen = new HashSet<(DateTimeOffset, AudioEventKind, string)>(
                events.Select(e => (e.Timestamp, e.Kind, e.Detail)));
            foreach (var live in unsavedLiveEvents)
            {
                if (seen.Add((live.Timestamp, live.Kind, live.Detail)))
                {
                    events.Add(live);
                }
            }
        }
        return Summarize(events, Math.Max(1, days.Count));
    }

    /// <summary>Summarizes a collection of events (in any order) into per-device reliability statistics.</summary>
    public static ReliabilityReport Summarize(IReadOnlyList<AudioEvent> events, int daysCovered = 1)
    {
        int effectiveDays = Math.Max(1, daysCovered);
        if (events.Count == 0)
        {
            return new ReliabilityReport(effectiveDays, 0, 0, 0, 0, TimeSpan.Zero, []);
        }

        // Process chronologically (oldest first) so SessionStarted -> SessionStopped durations pair accurately.
        var ordered = events.OrderBy(e => e.Timestamp).ToList();
        var builders = new Dictionary<string, DeviceAccumulator>(StringComparer.OrdinalIgnoreCase);

        DeviceAccumulator GetOrAdd(AudioEvent e)
        {
            string key = e.DeviceId ?? e.DeviceName ?? "(unknown)";
            if (!builders.TryGetValue(key, out var acc))
            {
                acc = new DeviceAccumulator(key, e.DeviceName ?? key, e.Direction);
                builders[key] = acc;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(e.DeviceName)) acc.DeviceName = e.DeviceName;
                if (e.Direction is not null) acc.Direction = e.Direction;
            }
            return acc;
        }

        int totalDisconnects = 0;
        int totalDefaults = 0;
        int totalGlitches = 0;

        foreach (var e in ordered)
        {
            if (e.DeviceId is null && e.DeviceName is null)
            {
                if (e.Kind == AudioEventKind.Glitch) totalGlitches += Math.Max(1, e.Count);
                continue;
            }

            var acc = GetOrAdd(e);

            switch (e.Kind)
            {
                case AudioEventKind.DeviceRemoved:
                    acc.Disconnects++;
                    totalDisconnects++;
                    acc.CloseOpenSessionsAt(e.Timestamp);
                    break;

                case AudioEventKind.StateChanged:
                    if (IsDisconnectTransition(e.Detail))
                    {
                        acc.Disconnects++;
                        totalDisconnects++;
                        acc.CloseOpenSessionsAt(e.Timestamp);
                    }
                    break;

                case AudioEventKind.DefaultChanged:
                    acc.DefaultChanges++;
                    totalDefaults++;
                    break;

                case AudioEventKind.Glitch:
                    int count = Math.Max(1, e.Count);
                    acc.StreamResetsAndGlitches += count;
                    totalGlitches += count;
                    break;

                case AudioEventKind.Error:
                case AudioEventKind.TestFinished when e.Detail.Contains("failed", StringComparison.OrdinalIgnoreCase):
                    acc.StreamResetsAndGlitches++;
                    totalGlitches++;
                    break;

                case AudioEventKind.SessionStarted when acc.Direction == AudioDirection.Input || e.DeviceId?.StartsWith("{0.0.1.", StringComparison.OrdinalIgnoreCase) == true:
                    acc.MicSessions++;
                    string appKey = ExtractAppKey(e.Detail);
                    acc.OpenMicSessions[appKey] = e.Timestamp;
                    break;

                case AudioEventKind.SessionStopped when acc.Direction == AudioDirection.Input || e.DeviceId?.StartsWith("{0.0.1.", StringComparison.OrdinalIgnoreCase) == true:
                    string stopKey = ExtractAppKey(e.Detail);
                    if (acc.OpenMicSessions.Remove(stopKey, out var startedAt) && e.Timestamp > startedAt)
                    {
                        var span = e.Timestamp - startedAt;
                        // Cap single unpaired session at 12 hours in case the app crashed before logging SessionStopped.
                        if (span <= TimeSpan.FromHours(12)) acc.CallModeDuration += span;
                    }
                    break;
            }
        }

        var deviceStats = builders.Values
            .Where(a => a.Disconnects > 0 || a.StreamResetsAndGlitches > 0 || a.DefaultChanges > 0 || a.MicSessions > 0)
            .Select(a => new DeviceReliabilityStats(
                DeviceKey: a.Key,
                DeviceName: a.DeviceName,
                Direction: a.Direction,
                Disconnects: a.Disconnects,
                DisconnectsPerDay: Math.Round((double)a.Disconnects / effectiveDays, 2),
                StreamResetsAndGlitches: a.StreamResetsAndGlitches,
                DefaultChanges: a.DefaultChanges,
                MicSessions: a.MicSessions,
                CallModeDuration: a.CallModeDuration))
            .OrderByDescending(s => s.Disconnects + s.StreamResetsAndGlitches)
            .ThenByDescending(s => s.DefaultChanges)
            .ThenBy(s => s.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var totalCall = TimeSpan.FromTicks(deviceStats.Sum(d => d.CallModeDuration.Ticks));

        return new ReliabilityReport(
            DaysCovered: effectiveDays,
            TotalEvents: ordered.Count,
            TotalDisconnects: totalDisconnects,
            TotalDefaultChanges: totalDefaults,
            TotalStreamResetsAndGlitches: totalGlitches,
            TotalCallModeDuration: totalCall,
            Devices: deviceStats);
    }

    public static string FormatReport(ReliabilityReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Audio Reliability Summary ({report.DaysCovered} day{(report.DaysCovered == 1 ? "" : "s")}, {report.TotalEvents} events)");
        sb.AppendLine(new string('─', 64));
        sb.AppendLine($"Disconnects: {report.TotalDisconnects}  |  Glitches/resets: {report.TotalStreamResetsAndGlitches}  |  Default switches: {report.TotalDefaultChanges}  |  Mic/call time: {FormatDuration(report.TotalCallModeDuration)}");
        sb.AppendLine();

        if (report.Devices.Count == 0)
        {
            sb.AppendLine("No disconnects, default changes, glitches, or mic sessions recorded yet.");
            return sb.ToString();
        }

        foreach (var d in report.Devices)
        {
            string dir = d.Direction switch
            {
                AudioDirection.Output => "Output",
                AudioDirection.Input => "Input",
                _ => "Device",
            };
            sb.AppendLine($"• {d.DeviceName} ({dir})");
            sb.AppendLine($"    Disconnects: {d.Disconnects} ({d.DisconnectsPerDay:0.00}/day)   Glitches/resets: {d.StreamResetsAndGlitches}   Default changes: {d.DefaultChanges}");
            if (d.MicSessions > 0 || d.CallModeDuration > TimeSpan.Zero)
            {
                sb.AppendLine($"    Call/mic sessions: {d.MicSessions}   Time in call mode: {FormatDuration(d.CallModeDuration)}");
            }
        }
        return sb.ToString();
    }

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.FromSeconds(1)) return "0 s";
        if (duration < TimeSpan.FromMinutes(1)) return $"{(int)duration.TotalSeconds} s";
        if (duration < TimeSpan.FromHours(1)) return $"{(int)duration.TotalMinutes} m {duration.Seconds} s";
        return $"{(int)duration.TotalHours} h {duration.Minutes} m";
    }

    internal static bool IsDisconnectTransition(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return false;
        return detail.Contains("→ Unplugged", StringComparison.OrdinalIgnoreCase)
               || detail.Contains("→ Not present", StringComparison.OrdinalIgnoreCase)
               || detail.Contains("→ Disabled", StringComparison.OrdinalIgnoreCase)
               || detail.Contains("Now Unplugged", StringComparison.OrdinalIgnoreCase)
               || detail.Contains("Now Not present", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractAppKey(string detail)
    {
        int idx = detail.IndexOf(" started ", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return detail[..idx].Trim();
        idx = detail.IndexOf(" stopped ", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return detail[..idx].Trim();
        return detail;
    }

    private sealed class DeviceAccumulator(string key, string deviceName, AudioDirection? direction)
    {
        public string Key { get; } = key;
        public string DeviceName { get; set; } = deviceName;
        public AudioDirection? Direction { get; set; } = direction;
        public int Disconnects { get; set; }
        public int StreamResetsAndGlitches { get; set; }
        public int DefaultChanges { get; set; }
        public int MicSessions { get; set; }
        public TimeSpan CallModeDuration { get; set; }
        public Dictionary<string, DateTimeOffset> OpenMicSessions { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void CloseOpenSessionsAt(DateTimeOffset at)
        {
            foreach (var started in OpenMicSessions.Values)
            {
                if (at > started && at - started <= TimeSpan.FromHours(12))
                {
                    CallModeDuration += at - started;
                }
            }
            OpenMicSessions.Clear();
        }
    }
}
