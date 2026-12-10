namespace AudioDeviceDebugger.Models;

/// <summary>
/// Converts the linear peak amplitudes Windows reports (0.0–1.0, from IAudioMeterInformation) into the decibel scale
/// every meter in the UI uses.
/// </summary>
/// <remarks>
/// A linear bar badly understates real-world levels: speech peaking at −30 dBFS (perfectly clear) is only 3% of full
/// scale. On this dB scale the bar spans <see cref="FloorDb"/> (empty) to 0 dBFS (full), like a typical audio meter.
/// </remarks>
public static class LevelScale
{
    /// <summary>Default level shown as an empty bar; anything quieter is treated as silence.</summary>
    public const double FloorDb = -60;

    /// <summary>Extended floor for inspecting quiet microphones.</summary>
    public const double QuietFloorDb = -90;

    /// <summary>Peak dBFS threshold at or above which the persistent CLIP indicator triggers.</summary>
    public const double ClipThresholdDb = -0.5;

    /// <summary>Peak amplitude (0–1) → dBFS, or <see cref="double.NegativeInfinity"/> for digital silence.</summary>
    public static double ToDb(double peak) => peak > 0 ? 20 * Math.Log10(peak) : double.NegativeInfinity;

    /// <summary>True when <paramref name="peak"/> hits or exceeds <see cref="ClipThresholdDb"/> (−0.5 dBFS).</summary>
    public static bool IsClipping(double peak) => ToDb(peak) >= ClipThresholdDb;

    /// <summary>Peak amplitude (0–1) → bar fill (0–1) on the −60…0 dBFS scale.</summary>
    public static double ToMeter(double peak) => ToMeter(peak, FloorDb);

    /// <summary>Peak amplitude (0–1) → bar fill (0–1) on a custom <paramref name="floorDb"/>…0 dBFS scale.</summary>
    public static double ToMeter(double peak, double floorDb) => DbToMeter(ToDb(peak), floorDb);

    /// <summary>dBFS → bar fill (0–1); for drawing scale gridlines on the default −60 dB floor.</summary>
    public static double DbToMeter(double db) => DbToMeter(db, FloorDb);

    /// <summary>dBFS → bar fill (0–1) on a custom <paramref name="floorDb"/>…0 dBFS scale.</summary>
    public static double DbToMeter(double db, double floorDb) =>
        floorDb >= 0 ? 0 : Math.Clamp((db - floorDb) / -floorDb, 0, 1);

    /// <summary>Readout text, e.g. "−24.3 dBFS"; anything below the floor reads "&lt; −60 dBFS".</summary>
    public static string Format(double peak) => Format(peak, FloorDb);

    /// <summary>Readout text using a custom <paramref name="floorDb"/> floor.</summary>
    public static string Format(double peak, double floorDb)
    {
        double db = ToDb(peak);
        return db < floorDb ? $"< {floorDb:0} dBFS" : $"{db:0.0} dBFS";
    }
}

/// <summary>Pure coordinate and hover-readout helpers for <c>Views.LevelGraph</c>.</summary>
public static class LevelGraphMath
{
    /// <summary>Maps an X pixel position to the nearest sample index inside a right-aligned rolling trace, or -1 if outside the populated region.</summary>
    public static int SampleIndexAtX(double x, double width, int maxSamples, int sampleCount)
    {
        if (width <= 0 || maxSamples < 2 || sampleCount <= 0) return -1;
        double stepX = width / (maxSamples - 1);
        int startIndex = maxSamples - sampleCount;
        int slot = (int)Math.Round(x / stepX);
        int localIndex = slot - startIndex;
        if (localIndex < 0 || localIndex >= sampleCount) return -1;
        return localIndex;
    }

    /// <summary>Computes the X pixel position for an event timestamp relative to the newest sample, or null if outside the visible window.</summary>
    public static double? EventMarkerX(DateTimeOffset eventTime, DateTimeOffset newestSampleTime, double width, int maxSamples, double sampleIntervalSeconds)
    {
        if (width <= 0 || maxSamples < 2 || sampleIntervalSeconds <= 0) return null;
        double ageSeconds = (newestSampleTime - eventTime).TotalSeconds;
        double windowSeconds = (maxSamples - 1) * sampleIntervalSeconds;
        if (ageSeconds < -0.5 || ageSeconds > windowSeconds) return null;
        double fractionFromLeft = 1.0 - Math.Clamp(ageSeconds / windowSeconds, 0.0, 1.0);
        return fractionFromLeft * width;
    }

    /// <summary>Formats a hover readout for a point in the rolling graph.</summary>
    public static string FormatHoverReadout(double peak, double floorDb, TimeSpan ageFromLatest, string? nearbyEventLabel = null)
    {
        double secondsAgo = Math.Max(0, ageFromLatest.TotalSeconds);
        string ageText = secondsAgo < 0.05 ? "now" : $"-{secondsAgo:0.0}s";
        string baseText = $"{ageText} · {LevelScale.Format(peak, floorDb)}";
        return string.IsNullOrWhiteSpace(nearbyEventLabel) ? baseText : $"{baseText} · {nearbyEventLabel}";
    }
}
