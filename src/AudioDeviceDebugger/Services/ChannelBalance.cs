using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>Pure helpers for inspecting per-channel endpoint volume balance and detecting accidental L/R
/// imbalances (such as Left at 100% and Right stuck at 20%).</summary>
public static class ChannelBalance
{
    /// <summary>Minimum spread between loudest and quietest channel (2 percentage points) before flagging an
    /// imbalance, avoiding false positives from rounding or single-step dB quantization.</summary>
    public const float ImbalanceThreshold = 0.02f;

    /// <summary>True when an endpoint has at least 2 channels whose levels differ by at least
    /// <see cref="ImbalanceThreshold"/>.</summary>
    public static bool HasImbalance(IReadOnlyList<float>? channelScalars)
    {
        if (channelScalars is null || channelScalars.Count < 2) return false;
        float min = channelScalars[0], max = channelScalars[0];
        for (int i = 1; i < channelScalars.Count; i++)
        {
            float v = channelScalars[i];
            if (v < min) min = v;
            if (v > max) max = v;
        }
        return max - min >= ImbalanceThreshold;
    }

    /// <summary>Readable short name for a channel index using its speaker layout if known, else L/R for stereo or
    /// Ch N.</summary>
    public static string Label(int index, int totalChannels, IReadOnlyList<SpeakerChannel>? layout = null)
    {
        if (layout is not null && index < layout.Count) return layout[index].ShortName;
        if (totalChannels == 2) return index == 0 ? "L" : "R";
        return $"Ch {index + 1}";
    }

    /// <summary>Formats an imbalance description, e.g. "FL 100%, FR 25%", or null if channels are balanced.</summary>
    public static string? DescribeImbalance(IReadOnlyList<float>? channelScalars, IReadOnlyList<SpeakerChannel>? layout = null)
    {
        if (!HasImbalance(channelScalars)) return null;
        var parts = new string[channelScalars!.Count];
        for (int i = 0; i < channelScalars.Count; i++)
        {
            parts[i] = $"{Label(i, channelScalars.Count, layout)} {Math.Round(channelScalars[i] * 100.0):0}%";
        }
        return string.Join(", ", parts);
    }

    /// <summary>Target scalar when centering/balancing channels: matches the loudest channel so no sound is lost
    /// (unless all channels are 0).</summary>
    public static float BalancedTarget(IReadOnlyList<float> channelScalars) =>
        channelScalars.Count == 0 ? 0f : Math.Clamp(channelScalars.Max(), 0f, 1f);
}
