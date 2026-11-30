namespace AudioDeviceDebugger.Models;

/// <summary>One part of an endpoint's device topology: a connector (jack, stream pin, link between two filters) or a
/// subunit (volume, mute, AGC, DAC, … node of the driver's KS topology).</summary>
/// <param name="GlobalId">Windows' ID of the part, unique across filters; used to find it again.</param>
/// <param name="ConnectorType">For a connector, Windows' ConnectorType (1 internal jack, 2 external jack, 3 stream pin,
/// 4 link to another filter); −1 for a subunit.</param>
/// <param name="DeviceId">The filter (KS device) the part belongs to.</param>
public sealed record TopologyPart(
    string GlobalId,
    uint LocalId,
    bool IsConnector,
    string Name,
    Guid SubType,
    int ConnectorType,
    string? DeviceId,
    IReadOnlyList<TopologyControl> Controls);

/// <summary>A control interface of a topology part, with its current value where it is one we read.</summary>
public sealed record TopologyControl(TopologyControlKind Kind, string Name, Guid Iid)
{
    /// <summary>Volume: per-channel level in dB, and the range (min, max, step) of the first channel.</summary>
    public float[]? Levels { get; init; }
    public (float Min, float Max, float Step)? Range { get; init; }

    /// <summary>Mute, AGC, loudness: on or off.</summary>
    public bool? Enabled { get; init; }
}

public enum TopologyControlKind
{
    Other,
    Volume,
    Mute,
    AutoGainControl,
    Loudness,
    PeakMeter,
    InputSelector,
    OutputSelector,
}

/// <summary>A control the Settings tab can change: a volume (or boost) node's level, or an AGC / mute / loudness
/// switch.</summary>
public sealed record HardwareControl(
    string GlobalId,
    TopologyControlKind Kind,
    string Name,
    float LevelDb,
    float MinDb,
    float MaxDb,
    float StepDb,
    bool Enabled);
