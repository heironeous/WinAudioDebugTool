namespace AudioDeviceDebugger.Models;

/// <summary>Snapshot of an endpoint's master volume (0.0–1.0 scalar, as shown in Windows' volume UI), mute flag,
/// and per-channel volume scalars (0.0–1.0) when available.</summary>
public readonly record struct EndpointVolumeState(float Volume, bool Muted, IReadOnlyList<float>? ChannelVolumes = null);
