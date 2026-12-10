namespace AudioDeviceDebugger.Models;

/// <summary>Plain, JSON-serializable diagnostic report capturing the complete Windows audio setup and recent history.</summary>
public sealed record DiagnosticReport(
    DiagnosticReportHeader Header,
    DiagnosticDefaults Defaults,
    IReadOnlyList<DiagnosticDeviceEntry> Devices,
    IReadOnlyList<DiagnosticEventEntry> Events);

public sealed record DiagnosticReportHeader(
    string AppVersion,
    DateTimeOffset GeneratedAt,
    string WindowsEdition,
    string WindowsDisplayVersion,
    string WindowsBuild,
    string DotNetVersion,
    bool Redacted,
    bool PropertiesIncluded,
    IReadOnlyList<DiagnosticServiceStatus> AudioServices);

public sealed record DiagnosticServiceStatus(string ServiceName, string DisplayName, string State);

public sealed record DiagnosticDefaults(
    string? RenderConsole,
    string? RenderMultimedia,
    string? RenderCommunications,
    string? CaptureConsole,
    string? CaptureMultimedia,
    string? CaptureCommunications);

public sealed record DiagnosticDeviceEntry(
    string Id,
    string FriendlyName,
    AudioDirection Direction,
    DeviceConnectionState State,
    bool IsDefaultConsole,
    bool IsDefaultMultimedia,
    bool IsDefaultCommunications,
    int? VolumePercent,
    bool? IsMuted,
    string? SharedModeFormat,
    string? ExclusiveModeFormat,
    bool? RawProcessingSupported,
    string? EndpointFormat,
    bool? ExclusiveAllowed,
    bool? ExclusivePriority,
    bool? EnhancementsEnabled,
    string? SpatialAudioStatus,
    string? BandwidthSummary,
    IReadOnlyList<DiagnosticSessionEntry> Sessions,
    IReadOnlyList<DiagnosticInventorySection> Inventory,
    IReadOnlyList<DiagnosticPropertyEntry>? Properties);

public sealed record DiagnosticSessionEntry(
    string AppName,
    string? ProcessName,
    int ProcessId,
    string State,
    int VolumePercent,
    bool Muted);

public sealed record DiagnosticInventorySection(string Title, IReadOnlyList<DiagnosticKeyValue> Rows);

public sealed record DiagnosticKeyValue(string Label, string Value);

public sealed record DiagnosticPropertyEntry(string Name, string Value, string RawKey);

public sealed record DiagnosticEventEntry(
    DateTimeOffset Timestamp,
    string Kind,
    string Source,
    string? DeviceName,
    string Detail);
