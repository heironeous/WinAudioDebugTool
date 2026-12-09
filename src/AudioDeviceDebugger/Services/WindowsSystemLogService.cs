using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>A relevant Windows System event log entry (Bluetooth, USB, Power/Sleep, Audio service).</summary>
public sealed record SystemLogEntry(
    DateTimeOffset Timestamp,
    string Provider,
    int EventId,
    string Category,
    string Summary);

public interface IWindowsSystemLogService
{
    Task<IReadOnlyList<SystemLogEntry>> QueryRecentAsync(TimeSpan lookback, int maxEvents = 200);
}

/// <summary>
/// Queries Windows' <c>System</c> event log via native <c>wevtapi.dll</c> (no admin rights or extra packages needed)
/// for Bluetooth disconnects, USB resets/suspends, power/sleep transitions, and Audio service restarts so they can be
/// correlated on the same timeline as audio device drops.
/// </summary>
public sealed class WindowsSystemLogService : IWindowsSystemLogService
{
    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryReverseDirection = 0x200;
    private const uint EvtRenderEventXml = 1;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorNoMoreItems = 259;

    // Providers relevant to audio hardware drops: power/sleep, Bluetooth, USB hubs/xHCI, PnP, and Service Control Manager.
    internal static readonly string[] RelevantProviders =
    [
        "Microsoft-Windows-Kernel-Power",
        "Microsoft-Windows-Power-Troubleshooter",
        "BTHUSB",
        "BthEnum",
        "Microsoft-Windows-BTH-BTHPORT",
        "Microsoft-Windows-USB-USBXHCI",
        "Microsoft-Windows-USB-USBHUB3",
        "USBHUB3",
        "usbhub",
        "Microsoft-Windows-Kernel-PnP",
        "Service Control Manager",
    ];

    public Task<IReadOnlyList<SystemLogEntry>> QueryRecentAsync(TimeSpan lookback, int maxEvents = 200) =>
        Task.Run(() => QueryRecent(lookback, maxEvents));

    /// <summary>Builds the Windows Event Log XPath query for relevant providers within <paramref name="lookback"/>.</summary>
    public static string BuildXPathQuery(TimeSpan lookback)
    {
        long ms = Math.Max(1000, (long)lookback.TotalMilliseconds);
        string providers = string.Join(" or ", RelevantProviders.Select(p => $"@Name='{p}'"));
        return $"*[System[Provider[{providers}] and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
    }

    private static IReadOnlyList<SystemLogEntry> QueryRecent(TimeSpan lookback, int maxEvents)
    {
        var results = new List<SystemLogEntry>();
        string xpath = BuildXPathQuery(lookback);

        IntPtr query = EvtQuery(IntPtr.Zero, "System", xpath, EvtQueryChannelPath | EvtQueryReverseDirection);
        if (query == IntPtr.Zero) return results;

        try
        {
            var handles = new IntPtr[32];
            while (results.Count < maxEvents)
            {
                int batch = Math.Min(handles.Length, maxEvents - results.Count);
                if (!EvtNext(query, (uint)batch, handles, 2000, 0, out uint returned))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorNoMoreItems) break;
                    break;
                }
                if (returned == 0) break;

                for (uint i = 0; i < returned; i++)
                {
                    try
                    {
                        if (RenderEventXml(handles[i]) is { } xml && ParseEventXml(xml) is { } entry)
                        {
                            results.Add(entry);
                        }
                    }
                    finally
                    {
                        EvtClose(handles[i]);
                    }
                }
            }
        }
        finally
        {
            EvtClose(query);
        }

        return results;
    }

    /// <summary>Parses a Windows Event XML record into a <see cref="SystemLogEntry"/>, returning null if irrelevant or malformed.</summary>
    public static SystemLogEntry? ParseEventXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root is null) return null;
            XNamespace ns = root.Name.Namespace;
            var sys = root.Element(ns + "System");
            if (sys is null) return null;

            string provider = sys.Element(ns + "Provider")?.Attribute("Name")?.Value ?? "";
            if (!int.TryParse(sys.Element(ns + "EventID")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int eventId))
                return null;
            string? timeStr = sys.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
            if (!DateTimeOffset.TryParse(timeStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var utcTime))
                return null;

            var dataItems = root.Element(ns + "EventData")?.Elements(ns + "Data")
                .Select(d => d.Value?.Trim())
                .Where(v => !string.IsNullOrEmpty(v))
                .ToList() ?? [];
            string joinedData = string.Join(" · ", dataItems.Take(4));

            var classified = Classify(provider, eventId, joinedData);
            if (classified is null) return null;

            return new SystemLogEntry(utcTime.ToLocalTime(), provider, eventId, classified.Value.Category, classified.Value.Summary);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Classifies a Windows System log event into a human-readable category and summary, or null if noise.</summary>
    public static (string Category, string Summary)? Classify(string provider, int eventId, string? data)
    {
        if (provider.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase))
        {
            return eventId switch
            {
                42 => ("Power", "System entering sleep"),
                107 => ("Power", "System resumed from sleep"),
                506 => ("Power", "System entering Modern Standby"),
                507 => ("Power", "System exiting Modern Standby"),
                _ => null,
            };
        }

        if (provider.Equals("Microsoft-Windows-Power-Troubleshooter", StringComparison.OrdinalIgnoreCase))
        {
            return eventId == 1 ? ("Power", "System resumed from low-power state") : null;
        }

        if (provider.Contains("BTH", StringComparison.OrdinalIgnoreCase))
        {
            string extra = string.IsNullOrWhiteSpace(data) ? "" : $" ({TrimData(data)})";
            return ("Bluetooth", $"Bluetooth event #{eventId} ({provider}){extra}");
        }

        if (provider.Contains("USB", StringComparison.OrdinalIgnoreCase))
        {
            string extra = string.IsNullOrWhiteSpace(data) ? "" : $" ({TrimData(data)})";
            return ("USB", $"USB hub/controller event #{eventId} ({provider}){extra}");
        }

        if (provider.Equals("Microsoft-Windows-Kernel-PnP", StringComparison.OrdinalIgnoreCase))
        {
            if (eventId is not (219 or 400 or 410 or 411 or 420 or 430)) return null;
            string extra = string.IsNullOrWhiteSpace(data) ? "" : $" ({TrimData(data)})";
            return ("PnP", $"Device PnP event #{eventId}{extra}");
        }

        if (provider.Equals("Service Control Manager", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(data)
                || (!data.Contains("Audio", StringComparison.OrdinalIgnoreCase)
                    && !data.Contains("Audiosrv", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            return ("Audio service", $"Service event #{eventId}: {TrimData(data)}");
        }

        return null;
    }

    /// <summary>
    /// Converts system log entries into timeline <see cref="AudioEvent"/>s, adding correlation hints when an audio
    /// drop/state change occurred within <paramref name="correlationWindow"/> of the system event.
    /// </summary>
    public static IReadOnlyList<AudioEvent> CorrelateToTimelineEvents(
        IReadOnlyList<SystemLogEntry> systemEntries,
        IReadOnlyList<AudioEvent> audioEvents,
        TimeSpan? correlationWindow = null)
    {
        var window = correlationWindow ?? TimeSpan.FromSeconds(15);
        var drops = audioEvents
            .Where(e => e.Kind is AudioEventKind.StateChanged or AudioEventKind.DeviceRemoved or AudioEventKind.Glitch or AudioEventKind.Error)
            .ToList();

        var output = new List<AudioEvent>(systemEntries.Count);
        foreach (var sys in systemEntries)
        {
            string detail = $"[{sys.Category}] {sys.Summary}";
            AudioEvent? nearest = null;
            TimeSpan bestDelta = TimeSpan.MaxValue;
            foreach (var drop in drops)
            {
                var delta = (drop.Timestamp - sys.Timestamp).Duration();
                if (delta <= window && delta < bestDelta)
                {
                    bestDelta = delta;
                    nearest = drop;
                }
            }

            if (nearest is not null)
            {
                double secs = (nearest.Timestamp - sys.Timestamp).TotalSeconds;
                string relation = secs >= 0
                    ? $"{secs:0.0} s before"
                    : $"{Math.Abs(secs):0.0} s after";
                string target = nearest.DeviceName ?? nearest.KindText;
                detail += $" — {relation} {target} ({nearest.Detail})";
            }

            output.Add(new AudioEvent
            {
                Timestamp = sys.Timestamp,
                LastTimestamp = sys.Timestamp,
                Kind = AudioEventKind.SystemEvent,
                Source = AudioEventSource.Windows,
                DeviceName = $"Windows {sys.Category}",
                Detail = detail,
            });
        }
        return output;
    }

    private static string TrimData(string s) => s.Length <= 100 ? s : s[..97] + "...";

    private static string? RenderEventXml(IntPtr eventHandle)
    {
        EvtRender(IntPtr.Zero, eventHandle, EvtRenderEventXml, 0, IntPtr.Zero, out uint bufferUsed, out _);
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || bufferUsed == 0 || bufferUsed > 256 * 1024)
            return null;

        IntPtr buf = Marshal.AllocHGlobal((int)bufferUsed);
        try
        {
            if (!EvtRender(IntPtr.Zero, eventHandle, EvtRenderEventXml, bufferUsed, buf, out _, out _))
                return null;
            return Marshal.PtrToStringUni(buf);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr EvtQuery(IntPtr session, string path, string query, uint flags);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(IntPtr resultSet, uint eventsSize, [Out] IntPtr[] events, uint timeout, uint flags, out uint returned);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtRender(IntPtr context, IntPtr fragment, uint flags, uint bufferSize, IntPtr buffer, out uint bufferUsed, out uint propertyCount);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtClose(IntPtr handle);
}
