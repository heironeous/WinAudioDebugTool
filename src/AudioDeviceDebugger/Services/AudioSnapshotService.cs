using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>Serializable snapshot of the Windows audio setup for backup, restore, and diffing.</summary>
public sealed record AudioSetupSnapshot(
    DateTimeOffset CapturedAt,
    string? MachineName,
    SnapshotDefaults Defaults,
    DuckingPreference Ducking,
    IReadOnlyList<SnapshotDeviceState> Devices,
    IReadOnlyList<SnapshotAppRoute> AppRoutes);

public sealed record SnapshotDefaults(
    string? DefaultOutputId,
    string? DefaultOutputName,
    string? CommsOutputId,
    string? CommsOutputName,
    string? DefaultInputId,
    string? DefaultInputName,
    string? CommsInputId,
    string? CommsInputName);

public sealed record SnapshotDeviceState(
    string Id,
    string FriendlyName,
    AudioDirection Direction,
    DeviceConnectionState State,
    float? Volume,
    bool? Muted,
    EndpointFormat? Format,
    bool? ExclusiveAllowed,
    bool? ExclusivePriority,
    bool? EnhancementsEnabled);

public sealed record SnapshotAppRoute(
    string ExecutablePath,
    string AppName,
    AudioDirection Direction,
    string? RoutedEndpointId,
    string? RoutedEndpointName);

public sealed record SnapshotDiffEntry(string Category, string Subject, string Before, string After);

public sealed record SnapshotRestoreSummary(int Applied, int Skipped, IReadOnlyList<string> Notes);

/// <summary>Pure JSON serialization and structured diffing of <see cref="AudioSetupSnapshot"/> instances.</summary>
public static class AudioSnapshotService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ToJson(AudioSetupSnapshot snapshot) => JsonSerializer.Serialize(snapshot, JsonOptions);

    public static AudioSetupSnapshot? FromJson(string json) => JsonSerializer.Deserialize<AudioSetupSnapshot>(json, JsonOptions);

    public static IReadOnlyList<SnapshotDiffEntry> Diff(AudioSetupSnapshot before, AudioSetupSnapshot after)
    {
        var diffs = new List<SnapshotDiffEntry>();

        void CheckDefault(string role, string? aId, string? aName, string? bId, string? bName)
        {
            if (!string.Equals(aId, bId, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add(new SnapshotDiffEntry("Defaults", role, aName ?? aId ?? "(none)", bName ?? bId ?? "(none)"));
            }
        }

        CheckDefault("Default output", before.Defaults.DefaultOutputId, before.Defaults.DefaultOutputName, after.Defaults.DefaultOutputId, after.Defaults.DefaultOutputName);
        CheckDefault("Comms output", before.Defaults.CommsOutputId, before.Defaults.CommsOutputName, after.Defaults.CommsOutputId, after.Defaults.CommsOutputName);
        CheckDefault("Default mic", before.Defaults.DefaultInputId, before.Defaults.DefaultInputName, after.Defaults.DefaultInputId, after.Defaults.DefaultInputName);
        CheckDefault("Comms mic", before.Defaults.CommsInputId, before.Defaults.CommsInputName, after.Defaults.CommsInputId, after.Defaults.CommsInputName);

        if (before.Ducking != after.Ducking)
        {
            diffs.Add(new SnapshotDiffEntry("System", "Communications ducking",
                CommunicationsDuckingService.Label(before.Ducking),
                CommunicationsDuckingService.Label(after.Ducking)));
        }

        var beforeDevs = new Dictionary<string, SnapshotDeviceState>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in before.Devices)
        {
            if (!string.IsNullOrEmpty(d.Id)) beforeDevs[d.Id] = d;
        }
        var afterDevs = new Dictionary<string, SnapshotDeviceState>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in after.Devices)
        {
            if (!string.IsNullOrEmpty(d.Id)) afterDevs[d.Id] = d;
        }

        foreach (var b in beforeDevs.Values)
        {
            if (!afterDevs.TryGetValue(b.Id, out var a))
            {
                diffs.Add(new SnapshotDiffEntry("Devices", b.FriendlyName, $"{b.State}", "(removed)"));
                continue;
            }
            if (b.State != a.State)
                diffs.Add(new SnapshotDiffEntry("Devices", a.FriendlyName, $"State: {b.State}", $"State: {a.State}"));
            if (b.Volume is { } bv && a.Volume is { } av && Math.Abs(Math.Round(bv * 100) - Math.Round(av * 100)) >= 1)
                diffs.Add(new SnapshotDiffEntry("Volume", a.FriendlyName, $"{Math.Round(bv * 100):0}%", $"{Math.Round(av * 100):0}%"));
            if (b.Muted != a.Muted && b.Muted is not null && a.Muted is not null)
                diffs.Add(new SnapshotDiffEntry("Mute", a.FriendlyName, b.Muted.Value ? "Muted" : "Unmuted", a.Muted.Value ? "Muted" : "Unmuted"));
            if (b.Format is not null && a.Format is not null && !b.Format.SameChoiceAs(a.Format))
                diffs.Add(new SnapshotDiffEntry("Format", a.FriendlyName, b.Format.Label, a.Format.Label));
            if (b.ExclusiveAllowed != a.ExclusiveAllowed && b.ExclusiveAllowed is not null && a.ExclusiveAllowed is not null)
                diffs.Add(new SnapshotDiffEntry("Exclusive", a.FriendlyName, b.ExclusiveAllowed.Value ? "Allowed" : "Off", a.ExclusiveAllowed.Value ? "Allowed" : "Off"));
            if (b.ExclusivePriority != a.ExclusivePriority && b.ExclusivePriority is not null && a.ExclusivePriority is not null)
                diffs.Add(new SnapshotDiffEntry("Exclusive priority", a.FriendlyName, b.ExclusivePriority.Value ? "On" : "Off", a.ExclusivePriority.Value ? "On" : "Off"));
            if (b.EnhancementsEnabled != a.EnhancementsEnabled && b.EnhancementsEnabled is not null && a.EnhancementsEnabled is not null)
                diffs.Add(new SnapshotDiffEntry("Enhancements", a.FriendlyName, b.EnhancementsEnabled.Value ? "On" : "Off", a.EnhancementsEnabled.Value ? "On" : "Off"));
        }

        foreach (var a in afterDevs.Values)
        {
            if (!beforeDevs.ContainsKey(a.Id))
            {
                diffs.Add(new SnapshotDiffEntry("Devices", a.FriendlyName, "(absent)", $"{a.State}"));
            }
        }

        var beforeRoutes = new Dictionary<(string Path, AudioDirection Dir), SnapshotAppRoute>();
        foreach (var r in before.AppRoutes)
        {
            if (string.IsNullOrEmpty(r.ExecutablePath)) continue;
            beforeRoutes[(r.ExecutablePath.ToLowerInvariant(), r.Direction)] = r;
        }
        var afterRoutes = new Dictionary<(string Path, AudioDirection Dir), SnapshotAppRoute>();
        foreach (var r in after.AppRoutes)
        {
            if (string.IsNullOrEmpty(r.ExecutablePath)) continue;
            afterRoutes[(r.ExecutablePath.ToLowerInvariant(), r.Direction)] = r;
        }
        foreach (var (key, br) in beforeRoutes)
        {
            if (!afterRoutes.TryGetValue(key, out var ar))
            {
                if (br.RoutedEndpointId is not null)
                    diffs.Add(new SnapshotDiffEntry("App routing", $"{br.AppName} ({br.Direction})", br.RoutedEndpointName ?? br.RoutedEndpointId, "Windows default"));
            }
            else if (!string.Equals(br.RoutedEndpointId, ar.RoutedEndpointId, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add(new SnapshotDiffEntry("App routing", $"{ar.AppName} ({ar.Direction})",
                    br.RoutedEndpointName ?? br.RoutedEndpointId ?? "Windows default",
                    ar.RoutedEndpointName ?? ar.RoutedEndpointId ?? "Windows default"));
            }
        }
        foreach (var (key, ar) in afterRoutes)
        {
            if (!beforeRoutes.ContainsKey(key) && ar.RoutedEndpointId is not null)
            {
                diffs.Add(new SnapshotDiffEntry("App routing", $"{ar.AppName} ({ar.Direction})", "Windows default", ar.RoutedEndpointName ?? ar.RoutedEndpointId));
            }
        }

        return diffs;
    }

    public static string FormatDiff(string beforeLabel, AudioSetupSnapshot before, string afterLabel, AudioSetupSnapshot after)
    {
        var diffs = Diff(before, after);
        var sb = new StringBuilder();
        sb.AppendLine($"Audio Setup Snapshot Diff");
        sb.AppendLine($"Before: {beforeLabel} ({before.CapturedAt:yyyy-MM-dd HH:mm:ss})");
        sb.AppendLine($"After:  {afterLabel} ({after.CapturedAt:yyyy-MM-dd HH:mm:ss})");
        sb.AppendLine();

        if (diffs.Count == 0)
        {
            sb.AppendLine("No differences found.");
            return sb.ToString();
        }

        sb.AppendLine($"{diffs.Count} difference(s):");
        sb.AppendLine();
        foreach (var group in diffs.GroupBy(d => d.Category))
        {
            sb.AppendLine($"[{group.Key}]");
            foreach (var d in group)
            {
                sb.AppendLine($"  • {d.Subject}: {d.Before}  →  {d.After}");
            }
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }
}
