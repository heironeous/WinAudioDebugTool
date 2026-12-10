using Microsoft.Win32;

namespace AudioDeviceDebugger.Services;

/// <summary>User preferences for system tray and background operation.</summary>
public interface IBackgroundPreferences
{
    bool MinimizeToTray { get; set; }
    bool CloseToTray { get; set; }
    bool StartWithWindows { get; set; }
    bool NotifyOnAnomalies { get; set; }
    bool NotifyOnMicAccess { get; set; }
}

/// <summary>
/// Persists background &amp; system-tray settings in HKCU (<c>Software\AudioDeviceDebugger</c>) and manages the
/// optional Windows logon auto-start entry in <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>.
/// </summary>
public sealed class BackgroundPreferences : IBackgroundPreferences
{
    public const string DefaultAppKeyPath = @"Software\AudioDeviceDebugger";
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunValueName = "AudioDeviceDebugger";

    private const string MinimizeToTrayValue = "MinimizeToTray";
    private const string CloseToTrayValue = "CloseToTray";
    private const string NotifyOnAnomaliesValue = "NotifyOnAnomalies";
    private const string NotifyOnMicAccessValue = "NotifyOnMicAccess";

    private readonly string _appKeyPath;
    private readonly string _runKeyPath;
    private readonly Func<string?> _executablePathProvider;

    public BackgroundPreferences(
        string appKeyPath = DefaultAppKeyPath,
        string runKeyPath = DefaultRunKeyPath,
        Func<string?>? executablePathProvider = null)
    {
        _appKeyPath = appKeyPath;
        _runKeyPath = runKeyPath;
        _executablePathProvider = executablePathProvider ?? (() => Environment.ProcessPath);
    }

    public bool MinimizeToTray
    {
        get => ReadBool(MinimizeToTrayValue, defaultValue: false);
        set => WriteBool(MinimizeToTrayValue, value);
    }

    public bool CloseToTray
    {
        get => ReadBool(CloseToTrayValue, defaultValue: false);
        set => WriteBool(CloseToTrayValue, value);
    }

    public bool NotifyOnAnomalies
    {
        get => ReadBool(NotifyOnAnomaliesValue, defaultValue: false);
        set => WriteBool(NotifyOnAnomaliesValue, value);
    }

    public bool NotifyOnMicAccess
    {
        get => ReadBool(NotifyOnMicAccessValue, defaultValue: false);
        set => WriteBool(NotifyOnMicAccessValue, value);
    }

    public bool StartWithWindows
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath);
                return key?.GetValue(RunValueName) is string s && !string.IsNullOrWhiteSpace(s);
            }
            catch
            {
                return false;
            }
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true);
            if (value)
            {
                string? exe = _executablePathProvider();
                if (string.IsNullOrWhiteSpace(exe)) return;
                key.SetValue(RunValueName, BuildAutoStartCommand(exe), RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
    }

    /// <summary>Builds the HKCU Run command line, launching minimized to tray at Windows sign-in.</summary>
    public static string BuildAutoStartCommand(string executablePath) => $"\"{executablePath}\" --minimized";

    /// <summary>True when CLI args request starting minimized to the system tray.</summary>
    public static bool HasMinimizedArg(string[] args) =>
        args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

    private bool ReadBool(string name, bool defaultValue)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_appKeyPath);
            return key?.GetValue(name) switch
            {
                int i => i != 0,
                string s when bool.TryParse(s, out bool b) => b,
                _ => defaultValue,
            };
        }
        catch
        {
            return defaultValue;
        }
    }

    private void WriteBool(string name, bool value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_appKeyPath, writable: true);
            key.SetValue(name, value ? 1 : 0, RegistryValueKind.DWord);
        }
        catch
        {
            // Ignore registry write failure when restricted.
        }
    }
}
