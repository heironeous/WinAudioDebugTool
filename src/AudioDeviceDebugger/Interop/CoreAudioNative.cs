using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace AudioDeviceDebugger.Interop;

/// <summary>
/// Shared Core Audio &amp; Device Topology raw COM interop declarations and a single safe activator for the
/// <c>CLSID_MMDeviceEnumerator</c> singleton.
/// </summary>
internal static class CoreAudioNative
{
    public const int ClsCtxAll = 0x17;
    public static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    /// <summary>
    /// Returns the <c>CLSID_MMDeviceEnumerator</c> COM singleton via CLSID activation (rather than a duplicate
    /// <c>[ComImport]</c> class, which would collide with NAudio's RCW).
    /// <para><b>Never</b> call <see cref="Marshal.ReleaseComObject"/> on the returned instance: because it is a
    /// singleton, doing so can detach NAudio's shared RCW.</para>
    /// </summary>
    public static IMMDeviceEnumeratorRaw CreateEnumerator() =>
        (IMMDeviceEnumeratorRaw)Activator.CreateInstance(
            Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator, throwOnError: true)!)!;

    /// <summary>Activates COM interface <paramref name="iid"/> on <paramref name="device"/> and releases the raw pointer.</summary>
    public static T Activate<T>(IMMDeviceRaw device, Guid iid)
    {
        Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var unknown));
        try
        {
            return (T)Marshal.GetObjectForIUnknown(unknown);
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    [DllImport("ole32.dll")]
    public static extern int PropVariantClear(ref RawPropVariant pvar);
}

/// <summary>PROPVARIANT layout (24 bytes on x64): the first union member, and the second (a BLOB's pointer).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RawPropVariant
{
    public ushort vt;
    public ushort reserved1;
    public ushort reserved2;
    public ushort reserved3;
    public IntPtr pointerValue;
    public IntPtr padding;
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumeratorRaw
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr endpoint);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDeviceRaw device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceRaw
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, out IntPtr instance);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStoreRaw store);
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStoreRaw
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetAt(int index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, out RawPropVariant value);
}

[ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDeviceTopology
{
    [PreserveSig] int GetConnectorCount(out uint count);
    [PreserveSig] int GetConnector(uint index, out IConnector connector);
    [PreserveSig] int GetSubunitCount(out uint count);
    [PreserveSig] int GetSubunit(uint index, out IntPtr subunit);
    [PreserveSig] int GetPartById(uint id, out IntPtr part);
    [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string deviceId);
}

[ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IConnector
{
    [PreserveSig] int GetType(out int type);
    [PreserveSig] int GetDataFlow(out int flow);
    [PreserveSig] int ConnectTo(IConnector connectTo);
    [PreserveSig] int Disconnect();
    [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
    [PreserveSig] int GetConnectedTo(out IConnector connectedTo);
}

[ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPart
{
    [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
    [PreserveSig] int GetLocalId(out uint id);
    [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string? id);
    [PreserveSig] int GetPartType(out int type);
    [PreserveSig] int GetSubType(out Guid subType);
    [PreserveSig] int GetControlInterfaceCount(out uint count);
    [PreserveSig] int GetControlInterface(uint index, out IControlInterface? controlInterface);
    [PreserveSig] int EnumPartsIncoming(out IPartsList? parts);
    [PreserveSig] int EnumPartsOutgoing(out IPartsList? parts);
    [PreserveSig] int GetTopologyObject(out IDeviceTopology? topology);
    [PreserveSig] int Activate(int clsContext, ref Guid iid, out IntPtr instance);
}

[ComImport, Guid("6DAA848C-5EB0-45CC-AEA5-998A2CDA1FFB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPartsList
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetPart(uint index, out IPart part);
}

[ComImport, Guid("45D37C3F-5140-444A-AE24-400789F3CBF3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IControlInterface
{
    [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
    [PreserveSig] int GetIID(out Guid iid);
}
