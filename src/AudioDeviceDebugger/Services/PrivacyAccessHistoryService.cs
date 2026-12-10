using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace AudioDeviceDebugger.Services;

public enum PrivacyResource
{
    Microphone,
    Camera,
}

/// <summary>One recorded microphone or camera access entry from Windows CapabilityAccessManager\ConsentStore.</summary>
public sealed record PrivacyAccessEntry(
    PrivacyResource Resource,
    string AppName,
    string RawKeyName,
    string? ExecutablePath,
    bool IsPackaged,
    DateTimeOffset LastUsedStart,
    DateTimeOffset? LastUsedStop,
    bool IsCurrentlyActive,
    TimeSpan? Duration)
{
    public string ResourceText => Resource == PrivacyResource.Microphone ? "Microphone" : "Camera";

    public string ResourceGlyph => Resource == PrivacyResource.Microphone ? "\uE720" : "\uE714";

    public string AppTypeText => IsPackaged ? "Store app" : "Desktop";

    public string StartedText => LastUsedStart.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string StoppedText => IsCurrentlyActive
        ? "In use"
        : LastUsedStop is { } stop
            ? stop.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : "—";

    public string StatusText => IsCurrentlyActive
        ? "Active now"
        : FormatDuration(Duration);

    public string DetailLocation => ExecutablePath ?? RawKeyName;

    public string ToolTipText
    {
        get
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{AppName} ({ResourceText} · {AppTypeText})");
            sb.AppendLine($"Started: {StartedText}");
            sb.AppendLine(IsCurrentlyActive ? "Status: Currently active (no stop timestamp yet)" : $"Stopped: {StoppedText} ({StatusText})");
            if (!string.IsNullOrWhiteSpace(ExecutablePath))
                sb.Append($"Path: {ExecutablePath}");
            else
                sb.Append($"Package key: {RawKeyName}");
            return sb.ToString();
        }
    }

    public static string FormatDuration(TimeSpan? duration)
    {
        if (duration is not { } d) return "—";
        if (d < TimeSpan.Zero) return "—";
        if (d.TotalSeconds < 1) return "< 1 s";
        if (d.TotalMinutes < 1) return $"{(int)Math.Round(d.TotalSeconds)} s";
        if (d.TotalHours < 1)
        {
            int m = (int)d.TotalMinutes;
            int s = d.Seconds;
            return s > 0 ? $"{m} m {s} s" : $"{m} m";
        }
        int h = (int)d.TotalHours;
        int remM = d.Minutes;
        return remM > 0 ? $"{h} h {remM} m" : $"{h} h";
    }
}

/// <summary>
/// Reads per-app microphone and camera access history from Windows'
/// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore</c>
/// (both packaged Store/MSIX apps and <c>NonPackaged</c> desktop apps).
/// </summary>
public static class PrivacyAccessHistoryService
{
    public const string MicrophoneConsentPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    public const string CameraConsentPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";

    private const string NonPackagedSubKeyName = "NonPackaged";

    /// <summary>Reads all recorded microphone and camera usage entries from <paramref name="root"/> (defaults to HKCU).</summary>
    public static IReadOnlyList<PrivacyAccessEntry> ReadAll(
        RegistryKey? root = null,
        string microphonePath = MicrophoneConsentPath,
        string cameraPath = CameraConsentPath,
        Func<string, string?>? fileDescriptionResolver = null)
    {
        var hive = root ?? Registry.CurrentUser;
        var resolver = fileDescriptionResolver ?? TryReadFileDescription;
        var entries = new List<PrivacyAccessEntry>();

        ReadStore(hive, microphonePath, PrivacyResource.Microphone, resolver, entries);
        ReadStore(hive, cameraPath, PrivacyResource.Camera, resolver, entries);

        return SortTimeline(entries);
    }

    private static void ReadStore(
        RegistryKey root,
        string storePath,
        PrivacyResource resource,
        Func<string, string?> fileDescriptionResolver,
        List<PrivacyAccessEntry> target)
    {
        try
        {
            using var storeKey = root.OpenSubKey(storePath);
            if (storeKey is null) return;

            foreach (string subName in storeKey.GetSubKeyNames())
            {
                if (string.Equals(subName, NonPackagedSubKeyName, StringComparison.OrdinalIgnoreCase))
                {
                    ReadNonPackaged(storeKey, resource, fileDescriptionResolver, target);
                    continue;
                }

                try
                {
                    using var appKey = storeKey.OpenSubKey(subName);
                    if (appKey is null) continue;
                    var entry = ParseEntry(
                        resource,
                        subName,
                        isPackaged: true,
                        ReadInt64(appKey, "LastUsedTimeStart"),
                        ReadInt64(appKey, "LastUsedTimeStop"),
                        fileDescriptionResolver);
                    if (entry is not null) target.Add(entry);
                }
                catch
                {
                    // Skip unreadable subkeys.
                }
            }
        }
        catch
        {
            // Store missing or inaccessible.
        }
    }

    private static void ReadNonPackaged(
        RegistryKey storeKey,
        PrivacyResource resource,
        Func<string, string?> fileDescriptionResolver,
        List<PrivacyAccessEntry> target)
    {
        try
        {
            using var nonPackagedKey = storeKey.OpenSubKey(NonPackagedSubKeyName);
            if (nonPackagedKey is null) return;

            foreach (string subName in nonPackagedKey.GetSubKeyNames())
            {
                try
                {
                    using var appKey = nonPackagedKey.OpenSubKey(subName);
                    if (appKey is null) continue;
                    var entry = ParseEntry(
                        resource,
                        subName,
                        isPackaged: false,
                        ReadInt64(appKey, "LastUsedTimeStart"),
                        ReadInt64(appKey, "LastUsedTimeStop"),
                        fileDescriptionResolver);
                    if (entry is not null) target.Add(entry);
                }
                catch
                {
                    // Skip unreadable subkeys.
                }
            }
        }
        catch
        {
            // NonPackaged subkey missing or inaccessible.
        }
    }

    /// <summary>Parses a single ConsentStore app subkey's timestamps and identifier into a <see cref="PrivacyAccessEntry"/>.</summary>
    public static PrivacyAccessEntry? ParseEntry(
        PrivacyResource resource,
        string subkeyName,
        bool isPackaged,
        long startFileTime,
        long stopFileTime,
        Func<string, string?>? fileDescriptionResolver = null)
    {
        if (string.IsNullOrWhiteSpace(subkeyName) || startFileTime <= 0) return null;

        DateTimeOffset start;
        try
        {
            start = DateTimeOffset.FromFileTime(startFileTime);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        bool isActive = stopFileTime == 0;
        DateTimeOffset? stop = null;
        TimeSpan? duration = null;

        if (!isActive && stopFileTime > 0)
        {
            try
            {
                var parsedStop = DateTimeOffset.FromFileTime(stopFileTime);
                if (parsedStop >= start)
                {
                    stop = parsedStop;
                    duration = parsedStop - start;
                }
                else
                {
                    // Start was updated for a new active session while stop still holds an older session's end time.
                    isActive = true;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                // Keep stop null if corrupt.
            }
        }

        string? exePath = isPackaged ? null : DecodeNonPackagedPath(subkeyName);
        string appName = isPackaged
            ? FriendlyNameFromPackagedKey(subkeyName)
            : FriendlyNameFromNonPackagedPath(exePath!, fileDescriptionResolver);

        return new PrivacyAccessEntry(
            resource,
            appName,
            subkeyName,
            exePath,
            isPackaged,
            start,
            stop,
            isActive,
            duration);
    }

    /// <summary>Converts a <c>NonPackaged</c> subkey name (<c>C:#Program Files#...#app.exe</c>) back to a Windows path.</summary>
    public static string DecodeNonPackagedPath(string subkeyName)
    {
        if (string.IsNullOrWhiteSpace(subkeyName)) return string.Empty;
        return subkeyName.Replace('#', '\\');
    }

    /// <summary>Extracts a clean app display name from a decoded executable path, preferring FileDescription if available.</summary>
    public static string FriendlyNameFromNonPackagedPath(string decodedPath, Func<string, string?>? fileDescriptionResolver = null)
    {
        if (fileDescriptionResolver is not null)
        {
            string? desc = fileDescriptionResolver(decodedPath);
            if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
        }

        string fileName = Path.GetFileNameWithoutExtension(decodedPath);
        return string.IsNullOrWhiteSpace(fileName) ? decodedPath : fileName;
    }

    /// <summary>Extracts a readable app name from a packaged Package Family Name (e.g. <c>Microsoft.WindowsCamera_8wekyb3d8bbwe</c>).</summary>
    public static string FriendlyNameFromPackagedKey(string packageFamilyName)
    {
        if (string.IsNullOrWhiteSpace(packageFamilyName)) return string.Empty;
        string name = packageFamilyName;
        int underscore = name.LastIndexOf('_');
        if (underscore > 0)
        {
            name = name[..underscore];
        }

        if (name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) && name.Length > "Microsoft.".Length)
        {
            name = name["Microsoft.".Length..];
        }
        else if (name.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase) && name.Length > "Windows.".Length)
        {
            name = name["Windows.".Length..];
        }

        return name;
    }

    /// <summary>Orders currently active sessions first, then most recently started sessions descending.</summary>
    public static IReadOnlyList<PrivacyAccessEntry> SortTimeline(IEnumerable<PrivacyAccessEntry> entries) =>
        entries
            .OrderByDescending(e => e.IsCurrentlyActive)
            .ThenByDescending(e => e.LastUsedStart)
            .ThenBy(e => e.AppName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Filters timeline entries by resource checkboxes, active-only flag, and free-text query.</summary>
    public static IReadOnlyList<PrivacyAccessEntry> Filter(
        IEnumerable<PrivacyAccessEntry> entries,
        bool showMicrophone,
        bool showCamera,
        bool activeOnly,
        string? searchText)
    {
        string query = (searchText ?? string.Empty).Trim();
        var result = new List<PrivacyAccessEntry>();
        foreach (var entry in entries)
        {
            if (entry.Resource == PrivacyResource.Microphone && !showMicrophone) continue;
            if (entry.Resource == PrivacyResource.Camera && !showCamera) continue;
            if (activeOnly && !entry.IsCurrentlyActive) continue;
            if (query.Length > 0
                && !entry.AppName.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !entry.DetailLocation.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !entry.ResourceText.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            result.Add(entry);
        }
        return result;
    }

    /// <summary>Formats privacy access history entries as plain tab-separated text for clipboard copy.</summary>
    public static string FormatAsText(IEnumerable<PrivacyAccessEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Resource\tApp\tType\tStarted\tStatus\tLocation");
        foreach (var e in entries)
        {
            sb.Append(e.ResourceText).Append('\t')
              .Append(e.AppName).Append('\t')
              .Append(e.AppTypeText).Append('\t')
              .Append(e.StartedText).Append('\t')
              .Append(e.StatusText).Append('\t')
              .AppendLine(e.DetailLocation);
        }
        return sb.ToString();
    }

    private static long ReadInt64(RegistryKey key, string valueName)
    {
        object? raw = key.GetValue(valueName);
        return raw switch
        {
            long l => l,
            ulong ul when ul <= long.MaxValue => (long)ul,
            int i => i,
            byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
            _ => 0,
        };
    }

    private static string? TryReadFileDescription(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            return string.IsNullOrWhiteSpace(info.FileDescription) ? null : info.FileDescription;
        }
        catch
        {
            return null;
        }
    }
}
