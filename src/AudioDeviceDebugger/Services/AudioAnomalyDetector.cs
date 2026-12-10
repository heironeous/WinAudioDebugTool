using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>An audio reliability anomaly worth surfacing as a tray notification.</summary>
public sealed record AudioAnomalyAlert(string Title, string Message, bool IsWarning = true);

/// <summary>
/// Detects unexpected audio anomalies from live events for optional tray notifications:
/// <list type="bullet">
///   <item>Unexpected default-device hijack (Windows switched default without a recent user request from this app, e.g. an HDMI monitor waking from sleep).</item>
///   <item>Mid-stream microphone disconnect (a mic left the Active state while an app was actively recording from it).</item>
/// </list>
/// </summary>
public sealed class AudioAnomalyDetector
{
    internal static readonly TimeSpan SelfRequestWindow = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan CooldownWindow = TimeSpan.FromSeconds(5);

    private readonly Dictionary<AudioDirection, DateTimeOffset> _lastSelfDefaultRequest = new();
    private readonly Dictionary<string, DateTimeOffset> _lastAlertByKey = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records that this app intentionally requested a default-device change for <paramref name="direction"/>.</summary>
    public void RecordSelfDefaultRequest(AudioDirection direction, DateTimeOffset now) =>
        _lastSelfDefaultRequest[direction] = now;

    /// <summary>Evaluates an external default-device change; returns an alert if it looks like an unexpected hijack.</summary>
    public AudioAnomalyAlert? EvaluateDefaultChange(
        AudioDirection direction,
        string newDeviceId,
        string newDeviceName,
        string? previousDeviceName,
        int? newFormFactor,
        DateTimeOffset now)
    {
        if (_lastSelfDefaultRequest.TryGetValue(direction, out var requestedAt)
            && now - requestedAt <= SelfRequestWindow)
        {
            return null;
        }

        string cooldownKey = $"default|{direction}|{newDeviceId}";
        if (IsInCooldown(cooldownKey, now)) return null;

        string dirLabel = direction == AudioDirection.Output ? "output" : "microphone";
        bool isDisplay = newFormFactor == 9; // DigitalAudioDisplayDevice (HDMI / DisplayPort)
        string title = isDisplay
            ? $"Display hijacked default {dirLabel}"
            : $"Default {dirLabel} changed unexpectedly";
        string was = string.IsNullOrWhiteSpace(previousDeviceName) ? "" : $" (was {previousDeviceName})";
        string message = $"Windows switched default {dirLabel} to {newDeviceName}{was}.";
        return new AudioAnomalyAlert(title, message, IsWarning: true);
    }

    /// <summary>Evaluates an endpoint leaving the Active state while apps had active streams on it.</summary>
    public AudioAnomalyAlert? EvaluateDeviceDrop(
        string deviceId,
        string deviceName,
        AudioDirection direction,
        DeviceConnectionState newState,
        IReadOnlyList<string> activeStreamingAppNames,
        DateTimeOffset now)
    {
        if (newState == DeviceConnectionState.Active || activeStreamingAppNames.Count == 0) return null;

        string cooldownKey = $"drop|{deviceId}";
        if (IsInCooldown(cooldownKey, now)) return null;

        string apps = string.Join(", ", activeStreamingAppNames.Distinct(StringComparer.OrdinalIgnoreCase).Take(3));
        string kind = direction == AudioDirection.Input ? "Microphone" : "Output";
        string stateWord = newState switch
        {
            DeviceConnectionState.Unplugged => "disconnected",
            DeviceConnectionState.Disabled => "was disabled",
            DeviceConnectionState.NotPresent => "disappeared",
            _ => "became unavailable",
        };
        return new AudioAnomalyAlert(
            $"{kind} dropped mid-stream",
            $"{deviceName} {stateWord} while in use by {apps}.",
            IsWarning: true);
    }

    /// <summary>Evaluates another application starting a live capture stream on a microphone.</summary>
    public AudioAnomalyAlert? EvaluateMicAccessStart(
        string deviceId,
        string deviceName,
        string appName,
        int processId,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(appName)) return null;

        string cooldownKey = $"mic|{deviceId}|{appName}|{processId}";
        if (IsInCooldown(cooldownKey, now)) return null;

        string pidPart = processId > 0 ? $" (PID {processId})" : "";
        return new AudioAnomalyAlert(
            $"Microphone opened by {appName}",
            $"{appName}{pidPart} started recording on {deviceName}.",
            IsWarning: false);
    }

    private bool IsInCooldown(string key, DateTimeOffset now)
    {
        if (_lastAlertByKey.TryGetValue(key, out var last) && now - last < CooldownWindow)
            return true;
        _lastAlertByKey[key] = now;
        return false;
    }
}
