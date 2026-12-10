using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

public sealed class DeviceLevelChangedEventArgs : EventArgs
{
    public DeviceLevelChangedEventArgs(string deviceId, LevelSample sample)
    {
        DeviceId = deviceId;
        Sample = sample;
    }

    public string DeviceId { get; }
    public LevelSample Sample { get; }
}

/// <summary>One batched poll tick's worth of meter readings across every monitored active device.</summary>
public sealed record LevelSnapshot(IReadOnlyDictionary<string, LevelSample> Samples);

public sealed class LevelsUpdatedEventArgs : EventArgs
{
    public LevelsUpdatedEventArgs(LevelSnapshot snapshot)
    {
        Snapshot = snapshot;
    }

    public LevelSnapshot Snapshot { get; }
}

/// <summary>Reported when the selected microphone's silent meter capture stream fails to open (or recovers / closes).
/// <see cref="Error"/> is null once the stream is healthy or no longer open.</summary>
public sealed class CaptureStreamStatusEventArgs : EventArgs
{
    public CaptureStreamStatusEventArgs(string deviceId, string? error)
    {
        DeviceId = deviceId;
        Error = error;
    }

    public string DeviceId { get; }
    public string? Error { get; }
}
