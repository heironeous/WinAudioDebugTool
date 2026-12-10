namespace AudioDeviceDebugger.Models;

public enum StatusSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>Classifies status-bar text into Info / Success / Warning / Error so the UI can distinguish confirmations from problems without every call site passing an explicit level.</summary>
public static class StatusSeverityClassifier
{
    private static readonly string[] ErrorMarkers =
    {
        "failed", "couldn't", "could not", "error", "cannot", "access denied",
        "denied", "timed out", "not allowed", "unsupported", "invalid", "unhandled",
    };

    private static readonly string[] WarningMarkers =
    {
        "warning", "clipping", "dead mic", "not heard", "no audio", "feedback",
        "cancelled", "canceled", "paused", "stopped", "muted", "exclusive",
    };

    private static readonly string[] SuccessPrefixes =
    {
        "saved ", "copied ", "restored ", "set \"", "switched ", "enabled ",
        "connected ", "cleared ", "restarted ", "removed ", "recorded ",
        "finished ", "completed ", "snapshot ", "theme set ", "started ",
    };

    public static StatusSeverity Classify(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return StatusSeverity.Info;
        string lower = message.Trim().ToLowerInvariant();

        foreach (string marker in ErrorMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
                return StatusSeverity.Error;
        }

        foreach (string marker in WarningMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
                return StatusSeverity.Warning;
        }

        foreach (string prefix in SuccessPrefixes)
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal))
                return StatusSeverity.Success;
        }

        if (lower.Contains("passed", StringComparison.Ordinal) || lower.Contains("succeeded", StringComparison.Ordinal))
            return StatusSeverity.Success;

        return StatusSeverity.Info;
    }
}
