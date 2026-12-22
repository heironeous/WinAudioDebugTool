using System.Runtime.InteropServices;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Interop;

/// <summary>
/// Walks the device topology behind an endpoint (<c>IDeviceTopology</c>): from the endpoint's connector to the jack
/// it is wired to, then through the driver's filter(s) towards the audio engine, across connected filters, collecting
/// every part and its control interfaces (the same walk as the Windows Sound control panel's Levels tab). It can also
/// set a volume node's level and switch an AGC, mute or loudness node. Uses its own COM objects: call it on one MTA
/// thread, never with objects from the UI thread (lesson 3).
/// </summary>
internal static class DeviceTopologyReader
{
    private const int PartTypeConnector = 0;
    private const int ConnectorSoftwareIo = 3;
    private const int MaxParts = 200; // a cycle guard; real topologies have a few dozen parts

    internal static readonly Guid IidAudioVolumeLevel = new("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC");
    internal static readonly Guid IidAudioMute = new("DF45AEEA-B74A-4B6B-AFAD-2366B6AA012E");
    internal static readonly Guid IidAudioAutoGainControl = new("85401FD4-6DE4-4B9D-9869-2D6753A82F3C");
    internal static readonly Guid IidAudioLoudness = new("7D8B1437-DD53-4350-9C1B-1EE2890BD938");
    internal static readonly Guid IidAudioPeakMeter = new("DD79923C-0599-45E0-B8B6-C8DF7DB6E796");
    internal static readonly Guid IidAudioInputSelector = new("4F03DC02-5E6E-4653-8F72-A030C123D598");
    internal static readonly Guid IidAudioOutputSelector = new("BB515F69-94A7-429E-8B9C-271B3F11A3AB");

    /// <summary>The parts behind the endpoint, in walk order: the jack first, then towards the audio engine.</summary>
    public static IReadOnlyList<TopologyPart> Read(string endpointId, bool isOutput)
    {
        var parts = new List<TopologyPart>();
        Walk(endpointId, isOutput, part => parts.Add(Describe(part)));
        return parts;
    }

    /// <summary>Sets every channel of the volume node <paramref name="globalId"/> to <paramref name="levelDb"/>.</summary>
    public static void SetLevel(string endpointId, bool isOutput, string globalId, float levelDb) =>
        WithControl(endpointId, isOutput, globalId, IidAudioVolumeLevel, control =>
        {
            var volume = (IAudioVolumeLevel)control;
            var guid = Guid.Empty;
            int hr = volume.SetLevelUniform(levelDb, ref guid);
            if (hr < 0 && volume.GetChannelCount(out uint channels) >= 0 && channels > 0)
            {
                // Some Realtek mic-boost and USB headset drivers fail SetLevelUniform; fall back to per-channel SetLevel.
                for (uint c = 0; c < channels; c++)
                {
                    hr = volume.SetLevel(c, levelDb, ref guid);
                    if (hr < 0) break;
                }
            }
            Check(hr);
        });

    /// <summary>Switches the AGC, mute or loudness node <paramref name="globalId"/> on or off.</summary>
    public static void SetEnabled(string endpointId, bool isOutput, string globalId, TopologyControlKind kind, bool enabled)
    {
        var iid = kind switch
        {
            TopologyControlKind.AutoGainControl => IidAudioAutoGainControl,
            TopologyControlKind.Mute => IidAudioMute,
            TopologyControlKind.Loudness => IidAudioLoudness,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        WithControl(endpointId, isOutput, globalId, iid, control =>
        {
            var guid = Guid.Empty;
            Check(kind switch
            {
                TopologyControlKind.AutoGainControl => ((IAudioAutoGainControl)control).SetEnabled(enabled, ref guid),
                TopologyControlKind.Mute => ((IAudioMute)control).SetMute(enabled, ref guid),
                _ => ((IAudioLoudness)control).SetEnabled(enabled, ref guid),
            });
        });
    }

    private static void WithControl(string endpointId, bool isOutput, string globalId, Guid iid, Action<object> use)
    {
        bool found = false;
        Walk(endpointId, isOutput, part =>
        {
            if (found || TryGetGlobalId(part) != globalId) return;
            found = true;
            var control = Activate(part, iid) ?? throw new InvalidOperationException("The control is no longer available");
            try
            {
                use(control);
            }
            finally
            {
                Marshal.ReleaseComObject(control);
            }
        });
        if (!found) throw new InvalidOperationException("The control is no longer in the device's topology");
    }

    /// <summary>Visits every part reachable from the endpoint's connector, each once. The callback must not keep the
    /// part: it is released afterwards.</summary>
    private static void Walk(string endpointId, bool isOutput, Action<IPart> visit)
    {
        var enumerator = CoreAudioNative.CreateEnumerator();
        var toRelease = new List<object>();
        try
        {
            Check(enumerator.GetDevice(endpointId, out var device));
            toRelease.Add(device);
            var topology = CoreAudioNative.Activate<IDeviceTopology>(device, typeof(IDeviceTopology).GUID);
            toRelease.Add(topology);
            Check(topology.GetConnector(0, out var endpointConnector));
            toRelease.Add(endpointConnector);
            Check(endpointConnector.GetConnectedTo(out var filterConnector));
            toRelease.Add(filterConnector);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<IPart>();
            queue.Enqueue((IPart)filterConnector);
            while (queue.Count > 0 && seen.Count < MaxParts)
            {
                var part = queue.Dequeue();
                string? id = TryGetGlobalId(part);
                if (id is null || !seen.Add(id)) continue;

                visit(part);

                // Into the next filter: a connector wired to another device's connector (e.g. an HD Audio wave
                // filter's bridge pin to its topology filter). The endpoint's own connector is where we came from.
                if (part.GetPartType(out int type) >= 0 && type == PartTypeConnector)
                {
                    var connector = (IConnector)part;
                    if (connector.IsConnected(out bool connected) >= 0 && connected
                        && connector.GetConnectedTo(out var other) >= 0)
                    {
                        toRelease.Add(other);
                        if (other is IPart otherPart
                            && !string.Equals(TopologyDeviceId(otherPart), endpointId, StringComparison.OrdinalIgnoreCase))
                        {
                            queue.Enqueue(otherPart);
                        }
                    }
                }

                // The endpoint is wired to the jack (the far end of the signal path): walk against the data flow
                // for an output (jack ← volume ← DAC ← wave pin), with it for an input (mic jack → boost → ADC).
                int hr = isOutput ? part.EnumPartsIncoming(out var list) : part.EnumPartsOutgoing(out list);
                if (hr < 0 || list is null) continue;
                toRelease.Add(list);
                if (list.GetCount(out uint count) < 0) continue;
                for (uint i = 0; i < count; i++)
                {
                    if (list.GetPart(i, out var next) >= 0)
                    {
                        toRelease.Add(next);
                        queue.Enqueue(next);
                    }
                }
            }
        }
        finally
        {
            foreach (var o in toRelease)
            {
                if (Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
            }
        }
    }

    private static TopologyPart Describe(IPart part)
    {
        part.GetName(out string? name);
        part.GetLocalId(out uint localId);
        part.GetPartType(out int type);
        part.GetSubType(out var subType);
        bool isConnector = type == PartTypeConnector;
        int connectorType = -1;
        if (isConnector)
        {
            ((IConnector)part).GetType(out connectorType);
        }
        string? deviceId = TopologyDeviceId(part);

        var controls = new List<TopologyControl>();
        if (part.GetControlInterfaceCount(out uint count) >= 0)
        {
            for (uint i = 0; i < count; i++)
            {
                if (part.GetControlInterface(i, out var control) < 0 || control is null) continue;
                try
                {
                    control.GetName(out string? controlName);
                    control.GetIID(out var iid);
                    controls.Add(ReadControl(part, iid, controlName ?? ""));
                }
                finally
                {
                    Marshal.ReleaseComObject(control);
                }
            }
        }

        return new TopologyPart(TryGetGlobalId(part) ?? "", localId, isConnector, name ?? "", subType,
            connectorType, deviceId, controls);
    }

    private static TopologyControl ReadControl(IPart part, Guid iid, string name)
    {
        var kind = iid == IidAudioVolumeLevel ? TopologyControlKind.Volume
            : iid == IidAudioMute ? TopologyControlKind.Mute
            : iid == IidAudioAutoGainControl ? TopologyControlKind.AutoGainControl
            : iid == IidAudioLoudness ? TopologyControlKind.Loudness
            : iid == IidAudioPeakMeter ? TopologyControlKind.PeakMeter
            : iid == IidAudioInputSelector ? TopologyControlKind.InputSelector
            : iid == IidAudioOutputSelector ? TopologyControlKind.OutputSelector
            : TopologyControlKind.Other;
        var result = new TopologyControl(kind, name, iid);
        if (kind is not (TopologyControlKind.Volume or TopologyControlKind.Mute
            or TopologyControlKind.AutoGainControl or TopologyControlKind.Loudness))
        {
            return result;
        }

        var control = Activate(part, iid);
        if (control is null) return result;
        try
        {
            switch (control)
            {
                case IAudioVolumeLevel volume when volume.GetChannelCount(out uint channels) >= 0 && channels > 0:
                    var levels = new float[channels];
                    for (uint c = 0; c < channels; c++) volume.GetLevel(c, out levels[c]);
                    return volume.GetLevelRange(0, out float min, out float max, out float step) >= 0
                        ? result with { Levels = levels, Range = (min, max, step) }
                        : result with { Levels = levels };
                case IAudioMute mute when mute.GetMute(out bool muted) >= 0:
                    return result with { Enabled = muted };
                case IAudioAutoGainControl agc when agc.GetEnabled(out bool on) >= 0:
                    return result with { Enabled = on };
                case IAudioLoudness loudness when loudness.GetEnabled(out bool on) >= 0:
                    return result with { Enabled = on };
            }
            return result;
        }
        finally
        {
            Marshal.ReleaseComObject(control);
        }
    }

    private static object? Activate(IPart part, Guid iid)
    {
        if (part.Activate(CoreAudioNative.ClsCtxAll, ref iid, out var unknown) < 0 || unknown == IntPtr.Zero) return null;
        try
        {
            return Marshal.GetObjectForIUnknown(unknown);
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    private static string? TopologyDeviceId(IPart part)
    {
        if (part.GetTopologyObject(out var topology) < 0 || topology is null) return null;
        try
        {
            return topology.GetDeviceId(out string id) >= 0 ? id : null;
        }
        finally
        {
            Marshal.ReleaseComObject(topology);
        }
    }

    private static string? TryGetGlobalId(IPart part) => part.GetGlobalId(out string? id) >= 0 ? id : null;

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    // IPerChannelDbLevel's methods; IAudioVolumeLevel adds none.
    [ComImport, Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioVolumeLevel
    {
        [PreserveSig] int GetChannelCount(out uint channels);
        [PreserveSig] int GetLevelRange(uint channel, out float minLevelDb, out float maxLevelDb, out float stepping);
        [PreserveSig] int GetLevel(uint channel, out float levelDb);
        [PreserveSig] int SetLevel(uint channel, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetLevelUniform(float levelDb, ref Guid eventContext);
    }

    [ComImport, Guid("DF45AEEA-B74A-4B6B-AFAD-2366B6AA012E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMute
    {
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("85401FD4-6DE4-4B9D-9869-2D6753A82F3C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioAutoGainControl
    {
        [PreserveSig] int GetEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
        [PreserveSig] int SetEnabled([MarshalAs(UnmanagedType.Bool)] bool enable, ref Guid eventContext);
    }

    [ComImport, Guid("7D8B1437-DD53-4350-9C1B-1EE2890BD938"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioLoudness
    {
        [PreserveSig] int GetEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
        [PreserveSig] int SetEnabled([MarshalAs(UnmanagedType.Bool)] bool enable, ref Guid eventContext);
    }
}
