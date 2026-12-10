using System.Runtime.InteropServices;

namespace AudioDeviceDebugger.Interop;

/// <summary>
/// Connects or disconnects a Bluetooth audio device the way the Windows Sound settings' Connect / Disconnect button
/// does: the Bluetooth audio driver's one-shot KS properties <c>KSPROPERTY_ONESHOT_RECONNECT</c> /
/// <c>KSPROPERTY_ONESHOT_DISCONNECT</c> (property set <c>KSPROPSETID_BtAudio</c>, ksmedia.h), sent with
/// <c>IKsControl</c> to the audio device (KS filter) behind the endpoint.
/// </summary>
/// <remarks>
/// The filter is reached through the endpoint's device topology: endpoint connector → the filter's connector →
/// <c>IPart.GetTopologyObject</c> → <c>IDeviceTopology.GetDeviceId</c> (e.g. <c>{2}.\\?\bthhfenum#…\wave</c>), which
/// the enumerator opens as a device that can be activated as <c>IKsControl</c>. A Classic headset has two filters
/// (A2DP for "Headphones", Hands-Free for the "Headset" output and mic), and each needs its own call.
/// Uses its own COM objects: call it on one (MTA) thread, never with objects from the UI thread (lesson 3).
/// </remarks>
internal static class BluetoothAudioControl
{
    // From the Win32 metadata (Windows.Win32.winmd): KSPROPSETID_BtAudio and the KSPROPERTY_BTAUDIO values.
    private static readonly Guid KsPropSetIdBtAudio = new("7fa06c40-b8f6-4c7e-8556-e8c33a12e54d");
    private const uint KsPropertyOneShotReconnect = 0;
    private const uint KsPropertyOneShotDisconnect = 1;
    private const uint KsPropertyTypeGet = 0x1;

    /// <summary>The device ID of the audio device (KS filter) behind the endpoint; endpoints with the same filter
    /// share one Bluetooth profile connection.</summary>
    public static string GetAudioDeviceId(string endpointId)
    {
        var enumerator = CoreAudioNative.CreateEnumerator();
        object? device = null, topology = null, connector = null, connectedTo = null, filterTopology = null;
        try
        {
            Check(enumerator.GetDevice(endpointId, out var endpoint));
            device = endpoint;
            var topo = CoreAudioNative.Activate<IDeviceTopology>(endpoint, typeof(IDeviceTopology).GUID);
            topology = topo;
            Check(topo.GetConnector(0, out var endpointConnector));
            connector = endpointConnector;
            Check(endpointConnector.GetConnectedTo(out var filterConnector));
            connectedTo = filterConnector;
            Check(((IPart)filterConnector).GetTopologyObject(out var filter));
            filterTopology = filter;
            Check(filter!.GetDeviceId(out var filterId));
            return filterId;
        }
        finally
        {
            Release(filterTopology, connectedTo, connector, topology, device);
        }
    }

    /// <summary>Asks the Bluetooth audio driver of the given audio device (from <see cref="GetAudioDeviceId"/>) to
    /// connect or disconnect. It returns at once; the endpoints change state when the link is up or down.</summary>
    public static void Send(string audioDeviceId, bool connect)
    {
        var enumerator = CoreAudioNative.CreateEnumerator();
        object? device = null, control = null;
        try
        {
            Check(enumerator.GetDevice(audioDeviceId, out var filterDevice));
            device = filterDevice;
            var ksControl = CoreAudioNative.Activate<IKsControl>(filterDevice, typeof(IKsControl).GUID);
            control = ksControl;
            var property = new KsProperty
            {
                Set = KsPropSetIdBtAudio,
                Id = connect ? KsPropertyOneShotReconnect : KsPropertyOneShotDisconnect,
                Flags = KsPropertyTypeGet,
            };
            Check(ksControl.KsProperty(ref property, (uint)Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _));
        }
        finally
        {
            Release(control, device);
        }
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    private static void Release(params object?[] objects)
    {
        foreach (var o in objects)
        {
            if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }
    }

    /// <summary>KSPROPERTY (KSIDENTIFIER): property set, property ID, flags.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct KsProperty
    {
        public Guid Set;
        public uint Id;
        public uint Flags;
    }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KsProperty property, uint propertyLength, IntPtr data, uint dataLength, out uint bytesReturned);
    }
}
