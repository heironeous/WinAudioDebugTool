using System.IO;
using System.Text.Json;

namespace AudioDeviceDebugger.Services;

/// <summary>Persisted window geometry, splitter proportions, filters, and UI preferences across restarts.</summary>
public sealed record UserPreferences
{
    public double? WindowWidth { get; init; }
    public double? WindowHeight { get; init; }
    public double? WindowLeft { get; init; }
    public double? WindowTop { get; init; }
    public bool IsMaximized { get; init; }

    public double? DeviceListHeightStar { get; init; }
    public double? DetailsHeightStar { get; init; }
    public double? SidePanelWidthStar { get; init; }

    public string? LastOpenSidePanel { get; init; }
    public bool ShowUnpluggedDevices { get; init; }
    public bool ShowDisabledDevices { get; init; }
    public bool ShowNotPresentDevices { get; init; }
    public bool GroupByDevice { get; init; }
    public bool AutoMonitorSelectedMic { get; init; } = true;

    public bool EventShowDevices { get; init; } = true;
    public bool EventShowDefaults { get; init; } = true;
    public bool EventShowVolume { get; init; } = true;
    public bool EventShowTests { get; init; } = true;
    public bool EventShowApps { get; init; } = true;
    public bool EventSelectedDeviceOnly { get; init; } = true;

    /// <summary>"System", "Dark", or "Light".</summary>
    public string ThemePreference { get; init; } = "System";
}

/// <summary>Loads and saves <see cref="UserPreferences"/> as JSON in <c>%LOCALAPPDATA%\AudioDeviceDebugger\preferences.json</c>.</summary>
public static class UserPreferencesService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AudioDeviceDebugger",
        "preferences.json");

    public static string Serialize(UserPreferences prefs) => JsonSerializer.Serialize(prefs, JsonOptions);

    public static UserPreferences Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new UserPreferences();
        try
        {
            return JsonSerializer.Deserialize<UserPreferences>(json, JsonOptions) ?? new UserPreferences();
        }
        catch
        {
            return new UserPreferences();
        }
    }

    public static UserPreferences Load(string? path = null)
    {
        string target = path ?? DefaultPath;
        try
        {
            return File.Exists(target) ? Deserialize(File.ReadAllText(target)) : new UserPreferences();
        }
        catch
        {
            return new UserPreferences();
        }
    }

    public static void Save(UserPreferences prefs, string? path = null)
    {
        string target = path ?? DefaultPath;
        try
        {
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(target, Serialize(prefs));
        }
        catch
        {
            // Never fail app shutdown because preferences couldn't be written.
        }
    }

    /// <summary>Ensures restored window coordinates remain visible on the current virtual desktop (e.g. after unplugging a second monitor).</summary>
    public static (double Left, double Top, double Width, double Height) ClampWindowBounds(
        double left, double top, double width, double height,
        double screenLeft, double screenTop, double screenWidth, double screenHeight,
        double minWidth = 900, double minHeight = 500)
    {
        double w = Math.Clamp(width, minWidth, Math.Max(minWidth, screenWidth));
        double h = Math.Clamp(height, minHeight, Math.Max(minHeight, screenHeight));
        double l = Math.Clamp(left, screenLeft, Math.Max(screenLeft, screenLeft + screenWidth - w));
        double t = Math.Clamp(top, screenTop, Math.Max(screenTop, screenTop + screenHeight - h));
        return (l, t, w, h);
    }
}
