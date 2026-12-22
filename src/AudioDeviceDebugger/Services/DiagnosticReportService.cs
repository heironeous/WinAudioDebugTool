using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AudioDeviceDebugger.Models;
using Microsoft.Win32;

namespace AudioDeviceDebugger.Services;

/// <summary>
/// Deterministic privacy redactor for diagnostic reports: masks USB serial numbers, Bluetooth MAC/DEV addresses,
/// machine/user names, and <c>C:\Users\&lt;user&gt;\</c> paths while keeping repeated identifiers distinguishable.
/// </summary>
public sealed class DiagnosticRedactor
{
    private static readonly Regex UsbSerialRegex = new(
        @"(?i)(USB[\\#]VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&MI_[0-9A-F]{2})?[\\#])([A-Za-z0-9&._-]{4,})",
        RegexOptions.Compiled);

    private static readonly Regex BtDevAddrRegex = new(
        @"(?i)(DEV_|BTH(?:ENUM|HFENUM|LE|LEDEVICE)[\\#][^\s\\#]+_)([0-9A-F]{12})",
        RegexOptions.Compiled);

    private static readonly Regex MacColonRegex = new(
        @"(?i)\b([0-9A-F]{2}(?:[:-][0-9A-F]{2}){5})\b",
        RegexOptions.Compiled);

    private static readonly Regex UserPathRegex = new(
        @"(?i)([A-Z]:\\Users\\)([^\\/\r\n""]+)",
        RegexOptions.Compiled);

    private readonly string? _machineName;
    private readonly string? _userName;
    private readonly Dictionary<string, string> _usbSerialMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _btMap = new(StringComparer.OrdinalIgnoreCase);

    public DiagnosticRedactor(string? machineName = null, string? userName = null)
    {
        _machineName = string.IsNullOrWhiteSpace(machineName) ? null : machineName;
        _userName = string.IsNullOrWhiteSpace(userName) ? null : userName;
    }

    public string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";
        string s = input;

        s = UserPathRegex.Replace(s, m => m.Groups[1].Value + "<USER>");

        s = UsbSerialRegex.Replace(s, m =>
        {
            string prefix = m.Groups[1].Value;
            string serial = m.Groups[2].Value;
            if (!_usbSerialMap.TryGetValue(serial, out string? token))
            {
                token = $"<SERIAL-{_usbSerialMap.Count + 1}>";
                _usbSerialMap[serial] = token;
            }
            return prefix + token;
        });

        s = BtDevAddrRegex.Replace(s, m =>
        {
            string prefix = m.Groups[1].Value;
            string addr = m.Groups[2].Value;
            if (!_btMap.TryGetValue(addr, out string? token))
            {
                token = $"<BT-{_btMap.Count + 1}>";
                _btMap[addr] = token;
            }
            return prefix + token;
        });

        s = MacColonRegex.Replace(s, m =>
        {
            string addr = m.Groups[1].Value.Replace(":", "").Replace("-", "");
            if (!_btMap.TryGetValue(addr, out string? token))
            {
                token = $"<BT-{_btMap.Count + 1}>";
                _btMap[addr] = token;
            }
            return token;
        });

        if (_machineName is { Length: >= 2 })
        {
            s = Regex.Replace(s, @"(?i)(?<=\\|\b)" + Regex.Escape(_machineName) + @"(?=\\|\b)", "<MACHINE>");
        }
        if (_userName is { Length: >= 2 })
        {
            s = Regex.Replace(s, @"(?i)(?<=\\|\b)" + Regex.Escape(_userName) + @"(?=\\|\b)", "<USER>");
        }

        return s;
    }

    public DiagnosticReport RedactReport(DiagnosticReport report)
    {
        return report with
        {
            Header = report.Header with { Redacted = true },
            Defaults = new DiagnosticDefaults(
                RedactOrNull(report.Defaults.RenderConsole),
                RedactOrNull(report.Defaults.RenderMultimedia),
                RedactOrNull(report.Defaults.RenderCommunications),
                RedactOrNull(report.Defaults.CaptureConsole),
                RedactOrNull(report.Defaults.CaptureMultimedia),
                RedactOrNull(report.Defaults.CaptureCommunications)),
            Devices = report.Devices.Select(d => d with
            {
                FriendlyName = Redact(d.FriendlyName),
                BandwidthSummary = RedactOrNull(d.BandwidthSummary),
                Sessions = d.Sessions.Select(s => s with
                {
                    AppName = Redact(s.AppName),
                    ProcessName = RedactOrNull(s.ProcessName),
                }).ToList(),
                Inventory = d.Inventory.Select(sec => sec with
                {
                    Rows = sec.Rows.Select(r => new DiagnosticKeyValue(r.Label, Redact(r.Value))).ToList(),
                }).ToList(),
                Properties = d.Properties?.Select(p => new DiagnosticPropertyEntry(p.Name, Redact(p.Value), p.RawKey)).ToList(),
            }).ToList(),
            Events = report.Events.Select(e => e with
            {
                DeviceName = RedactOrNull(e.DeviceName),
                Detail = Redact(e.Detail),
            }).ToList(),
        };
    }

    private string? RedactOrNull(string? s) => s is null ? null : Redact(s);
}

/// <summary>Serializes a <see cref="DiagnosticReport"/> to readable Markdown or indented JSON (enums as strings).</summary>
public static class DiagnosticReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ToJson(DiagnosticReport report) => JsonSerializer.Serialize(report, JsonOptions);

    public static DiagnosticReport? FromJson(string json) => JsonSerializer.Deserialize<DiagnosticReport>(json, JsonOptions);

    public static string ToMarkdown(DiagnosticReport report)
    {
        var sb = new StringBuilder();
        var h = report.Header;
        sb.AppendLine("# Audio Device Debugger — Diagnostic Report");
        sb.AppendLine();
        sb.AppendLine($"- **App version:** {h.AppVersion}");
        sb.AppendLine($"- **Generated:** {h.GeneratedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"- **Windows:** {h.WindowsEdition} {h.WindowsDisplayVersion} (Build {h.WindowsBuild})");
        sb.AppendLine($"- **.NET runtime:** {h.DotNetVersion}");
        sb.AppendLine($"- **Identifiers redacted:** {(h.Redacted ? "Yes" : "No")}");
        sb.AppendLine($"- **Property stores included:** {(h.PropertiesIncluded ? "Yes" : "No")}");
        if (h.AudioServices.Count > 0)
        {
            sb.AppendLine("- **Windows audio services:** " +
                string.Join(", ", h.AudioServices.Select(s => $"{s.DisplayName}: {s.State}")));
        }

        sb.AppendLine();
        sb.AppendLine("## Default Devices");
        sb.AppendLine();
        sb.AppendLine("| Role | Output | Input |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine($"| Console | {Esc(report.Defaults.RenderConsole)} | {Esc(report.Defaults.CaptureConsole)} |");
        sb.AppendLine($"| Multimedia | {Esc(report.Defaults.RenderMultimedia)} | {Esc(report.Defaults.CaptureMultimedia)} |");
        sb.AppendLine($"| Communications | {Esc(report.Defaults.RenderCommunications)} | {Esc(report.Defaults.CaptureCommunications)} |");

        sb.AppendLine();
        sb.AppendLine($"## Endpoints ({report.Devices.Count})");
        foreach (var d in report.Devices)
        {
            var roles = new List<string>();
            if (d.IsDefaultConsole && d.IsDefaultMultimedia) roles.Add("Default");
            else
            {
                if (d.IsDefaultConsole) roles.Add("Console");
                if (d.IsDefaultMultimedia) roles.Add("Multimedia");
            }
            if (d.IsDefaultCommunications) roles.Add("Comms");
            string roleSuffix = roles.Count > 0 ? $" [{string.Join(", ", roles)}]" : "";

            sb.AppendLine();
            sb.AppendLine($"### {d.FriendlyName} ({d.Direction}, {d.State}){roleSuffix}");
            sb.AppendLine();
            sb.AppendLine($"- **ID:** `{d.Id}`");
            if (d.VolumePercent is { } vol)
                sb.AppendLine($"- **Volume:** {vol}%{(d.IsMuted == true ? " (Muted)" : "")}");
            if (d.SharedModeFormat is not null)
                sb.AppendLine($"- **Shared format:** {d.SharedModeFormat}");
            if (d.ExclusiveModeFormat is not null)
                sb.AppendLine($"- **Exclusive format:** {d.ExclusiveModeFormat}");
            if (d.RawProcessingSupported is { } raw)
                sb.AppendLine($"- **Raw capture supported:** {(raw ? "Yes" : "No")}");
            if (d.ExclusiveAllowed is { } ex)
                sb.AppendLine($"- **Settings:** Format {d.EndpointFormat ?? "unknown"} · Exclusive {(ex ? "allowed" : "off")} (priority {(d.ExclusivePriority == true ? "on" : "off")}) · Enhancements {(d.EnhancementsEnabled == true ? "on" : "off")}");
            if (d.SpatialAudioStatus is not null)
                sb.AppendLine($"- **Spatial sound:** {d.SpatialAudioStatus}");
            if (d.BandwidthSummary is not null)
                sb.AppendLine($"- **Last bandwidth test:** {d.BandwidthSummary}");

            if (d.Sessions.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("**Active / recent sessions:**");
                sb.AppendLine();
                sb.AppendLine("| App | PID | State | Volume |");
                sb.AppendLine("|---|---|---|---|");
                foreach (var s in d.Sessions)
                {
                    sb.AppendLine($"| {Esc(s.AppName)} | {s.ProcessId} | {Esc(s.State)} | {s.VolumePercent}%{(s.Muted ? " (muted)" : "")} |");
                }
            }

            foreach (var sec in d.Inventory)
            {
                if (sec.Rows.Count == 0) continue;
                sb.AppendLine();
                sb.AppendLine($"**{sec.Title}:**");
                sb.AppendLine();
                sb.AppendLine("| Field | Value |");
                sb.AppendLine("|---|---|");
                foreach (var r in sec.Rows)
                {
                    sb.AppendLine($"| {Esc(r.Label)} | {Esc(r.Value)} |");
                }
            }

            if (d.Properties is { Count: > 0 })
            {
                sb.AppendLine();
                sb.AppendLine($"<details><summary>Property store ({d.Properties.Count} keys)</summary>");
                sb.AppendLine();
                sb.AppendLine("| Property | Value | Key |");
                sb.AppendLine("|---|---|---|");
                foreach (var p in d.Properties)
                {
                    sb.AppendLine($"| {Esc(p.Name)} | {Esc(p.Value)} | `{p.RawKey}` |");
                }
                sb.AppendLine();
                sb.AppendLine("</details>");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"## Recent Events ({report.Events.Count})");
        if (report.Events.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("| Time | Kind | Source | Device | Detail |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var ev in report.Events)
            {
                sb.AppendLine($"| {ev.Timestamp:HH:mm:ss.fff} | {Esc(ev.Kind)} | {Esc(ev.Source)} | {Esc(ev.DeviceName)} | {Esc(ev.Detail)} |");
            }
        }

        return sb.ToString();
    }

    private static string Esc(string? s) =>
        string.IsNullOrEmpty(s) ? "—" : s.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
}

/// <summary>Gathers a full <see cref="DiagnosticReport"/> on a background MTA thread using fast keyed property reads.</summary>
public static class DiagnosticReportService
{
    public static Task<DiagnosticReport> CollectAsync(
        IReadOnlyList<DeviceInfo> allDevices,
        IReadOnlyDictionary<string, IReadOnlyList<AudioSessionInfo>> sessionsByDevice,
        IReadOnlyDictionary<string, BandwidthResult> bandwidthByDevice,
        IReadOnlyList<AudioEvent> recentEvents,
        IDeviceDetailsService detailsService,
        IDeviceInventoryService inventoryService,
        IEndpointSettingsService settingsService,
        IEndpointVolumeService volumeService,
        IWindowsAudioServiceControl audioServiceControl,
        bool includeAllProperties,
        bool redactIdentifiers,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<DiagnosticReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var report = CollectOnMta(allDevices, sessionsByDevice, bandwidthByDevice, recentEvents,
                    detailsService, inventoryService, settingsService, volumeService, audioServiceControl,
                    includeAllProperties, redactIdentifiers, progress, ct);
                tcs.TrySetResult(report);
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled(ct);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "DiagnosticReportCollector",
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return tcs.Task;
    }

    private static DiagnosticReport CollectOnMta(
        IReadOnlyList<DeviceInfo> allDevices,
        IReadOnlyDictionary<string, IReadOnlyList<AudioSessionInfo>> sessionsByDevice,
        IReadOnlyDictionary<string, BandwidthResult> bandwidthByDevice,
        IReadOnlyList<AudioEvent> recentEvents,
        IDeviceDetailsService detailsService,
        IDeviceInventoryService inventoryService,
        IEndpointSettingsService settingsService,
        IEndpointVolumeService volumeService,
        IWindowsAudioServiceControl audioServiceControl,
        bool includeAllProperties,
        bool redactIdentifiers,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        progress?.Report("Reading Windows version and audio service status…");
        var (edition, displayVersion, build) = ReadWindowsVersion();
        var services = audioServiceControl.QueryStatusAsync().GetAwaiter().GetResult()
            .Select(s => new DiagnosticServiceStatus(s.ServiceName, s.DisplayName, s.StateText))
            .ToList();

        string appVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        var header = new DiagnosticReportHeader(
            AppVersion: appVersion,
            GeneratedAt: DateTimeOffset.Now,
            WindowsEdition: edition,
            WindowsDisplayVersion: displayVersion,
            WindowsBuild: build,
            DotNetVersion: RuntimeInformation.FrameworkDescription,
            Redacted: redactIdentifiers,
            PropertiesIncluded: includeAllProperties,
            AudioServices: services);

        var defaults = new DiagnosticDefaults(
            RenderConsole: allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Output && d.IsDefaultConsoleDevice)?.FriendlyName,
            RenderMultimedia: allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Output && d.IsDefaultMultimediaDevice)?.FriendlyName,
            RenderCommunications: allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Output && d.IsDefaultCommunicationsDevice)?.FriendlyName,
            CaptureConsole: allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Input && d.IsDefaultConsoleDevice)?.FriendlyName,
            CaptureMultimedia: allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Input && d.IsDefaultMultimediaDevice)?.FriendlyName,
            CaptureCommunications: allDevices.FirstOrDefault(d => d.Direction == AudioDirection.Input && d.IsDefaultCommunicationsDevice)?.FriendlyName);

        var deviceEntries = new List<DiagnosticDeviceEntry>(allDevices.Count);
        using var volumeEnumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        for (int i = 0; i < allDevices.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var d = allDevices[i];
            progress?.Report($"Collecting device {i + 1}/{allDevices.Count}: {d.FriendlyName}…");

            bool active = d.State == DeviceConnectionState.Active;
            int? volPct = null;
            bool? muted = null;
            if (active)
            {
                // Read volume directly on this MTA thread rather than touching the UI-STA EndpointVolumeService
                // (avoids cross-apartment COM errors, dictionary races, and leaked volume subscriptions).
                try
                {
                    using var mmDev = volumeEnumerator.GetDevice(d.Id);
                    var epVol = mmDev.AudioEndpointVolume;
                    volPct = (int)Math.Round(epVol.MasterVolumeLevelScalar * 100f);
                    muted = epVol.Mute;
                }
                catch { }
            }

            DeviceDetails? details = null;
            try { details = detailsService.GetDetails(d.Id); } catch { }

            EndpointSettings? epSettings = null;
            if (active)
            {
                try { epSettings = settingsService.ReadAsync(d.Id).GetAwaiter().GetResult(); } catch { }
            }

            var invSections = new List<DiagnosticInventorySection>();
            try
            {
                var inv = inventoryService.GetInventory(d.Id, d.FriendlyName);
                foreach (var sec in inv.Sections)
                {
                    invSections.Add(new DiagnosticInventorySection(sec.Title,
                        sec.Rows.Select(r => new DiagnosticKeyValue(r.Label, r.Value)).ToList()));
                }
            }
            catch { }

            IReadOnlyList<DiagnosticPropertyEntry>? props = null;
            if (includeAllProperties)
            {
                try
                {
                    props = detailsService.GetProperties(d.Id)
                        .Select(p => new DiagnosticPropertyEntry(p.Name, p.Value, p.RawKey))
                        .ToList();
                }
                catch { }
            }

            var sessions = sessionsByDevice.TryGetValue(d.Id, out var sessList)
                ? sessList.Where(s => !s.IsThisApp).Select(s => new DiagnosticSessionEntry(
                    s.AppName, s.ProcessName, s.ProcessId, s.State.ToString(),
                    (int)Math.Round(s.Volume * 100f), s.Muted)).ToList()
                : new List<DiagnosticSessionEntry>();

            string? bwSummary = bandwidthByDevice.TryGetValue(d.Id, out var bw) ? bw.SummaryText : null;

            deviceEntries.Add(new DiagnosticDeviceEntry(
                Id: d.Id,
                FriendlyName: d.FriendlyName,
                Direction: d.Direction,
                State: d.State,
                IsDefaultConsole: d.IsDefaultConsoleDevice,
                IsDefaultMultimedia: d.IsDefaultMultimediaDevice,
                IsDefaultCommunications: d.IsDefaultCommunicationsDevice,
                VolumePercent: volPct,
                IsMuted: muted,
                SharedModeFormat: details?.SharedModeFormat?.ToString(),
                ExclusiveModeFormat: details?.ExclusiveModeFormat?.ToString(),
                RawProcessingSupported: details?.RawProcessingSupported,
                EndpointFormat: epSettings?.Format?.Label,
                ExclusiveAllowed: epSettings?.ExclusiveAllowed,
                ExclusivePriority: epSettings?.ExclusivePriority,
                EnhancementsEnabled: epSettings?.EnhancementsEnabled,
                SpatialAudioStatus: epSettings?.SpatialAudio?.ActiveFormatName,
                BandwidthSummary: bwSummary,
                Sessions: sessions,
                Inventory: invSections,
                Properties: props));
        }

        var eventEntries = recentEvents
            .TakeLast(500)
            .Select(e => new DiagnosticEventEntry(e.Timestamp, e.Kind.ToString(), e.Source.ToString(), e.DeviceName, e.Detail))
            .ToList();

        var report = new DiagnosticReport(header, defaults, deviceEntries, eventEntries);
        if (redactIdentifiers)
        {
            var redactor = new DiagnosticRedactor(Environment.MachineName, Environment.UserName);
            report = redactor.RedactReport(report);
        }
        return report;
    }

    private static (string Edition, string DisplayVersion, string Build) ReadWindowsVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string edition = key?.GetValue("ProductName") as string ?? "Windows";
            string display = key?.GetValue("DisplayVersion") as string ?? "";
            string currentBuild = key?.GetValue("CurrentBuild") as string ?? Environment.OSVersion.Version.Build.ToString();
            string ubr = key?.GetValue("UBR")?.ToString() ?? "";
            if (int.TryParse(currentBuild, out int b) && b >= 22000 && edition.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
            {
                edition = edition.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
            }
            string fullBuild = string.IsNullOrEmpty(ubr) ? currentBuild : $"{currentBuild}.{ubr}";
            return (edition, display, fullBuild);
        }
        catch
        {
            return ("Windows", "", Environment.OSVersion.Version.ToString());
        }
    }
}
