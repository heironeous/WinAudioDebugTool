using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioDeviceDebugger.Interop;

/// <summary>
/// Undocumented COM interface Windows itself uses internally (via audiosrv) to change the default
/// playback/recording/communications endpoint. There is no public Win32 API for this — the Core Audio
/// API only lets you *read* the default endpoint, not set it. This interface (and the
/// "870af99c-171d-4f9e-af0d-e63df40c2bc9" CLSID below) has been stable since Windows Vista and is the
/// same mechanism used by Microsoft's own EarTrumpet and by SoundSwitch/NirCmd.
/// </summary>
[ComImport]
[Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig]
    int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr ppFormat);

    [PreserveSig]
    int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool bDefault, IntPtr ppFormat);

    [PreserveSig]
    int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

    [PreserveSig]
    int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr pEndpointFormat, IntPtr pMixFormat);

    [PreserveSig]
    int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);

    [PreserveSig]
    int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr pmftPeriod);

    [PreserveSig]
    int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr pMode);

    [PreserveSig]
    int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);

    [PreserveSig]
    int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool bFxStore, ref PropertyKey key, IntPtr pv);

    [PreserveSig]
    int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool bFxStore, ref PropertyKey key, IntPtr pv);

    [PreserveSig]
    int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, NAudio.CoreAudioApi.Role role);

    [PreserveSig]
    int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool bVisible);
}

/// <summary>Activates the undocumented CPolicyConfigClient COM object and exposes the calls we need.</summary>
internal static class PolicyConfigClient
{
    private static readonly Guid ClsidPolicyConfigClient = new("870af99c-171d-4f9e-af0d-e63df40c2bc9");

    public static void SetDefaultEndpoint(string deviceId, NAudio.CoreAudioApi.Role role) =>
        Invoke(policyConfig => policyConfig.SetDefaultEndpoint(deviceId, role));

    /// <summary>Enables or disables an endpoint, like Disable / Enable in the Windows Sound control panel ("Don't
    /// allow" / "Allow" in the Windows 11 Sound settings): a disabled endpoint reports DEVICE_STATE_DISABLED and apps
    /// can't open it, while the driver and the device's other endpoints keep working. Windows' audio service keeps it
    /// per endpoint ID (a flag in the endpoint's MMDevices registry DeviceState), so it survives reboots and
    /// reconnects.</summary>
    public static void SetEndpointVisibility(string deviceId, bool visible) =>
        Invoke(policyConfig => policyConfig.SetEndpointVisibility(deviceId, visible));

    /// <summary>The endpoint's shared-mode format (the "Default Format" in the Windows Sound control panel's Advanced
    /// tab), as raw WAVEFORMATEX(TENSIBLE) bytes; with <paramref name="defaultFormat"/> the driver's default instead
    /// of the user's choice. Null if Windows has none (e.g. an endpoint that was never active).</summary>
    public static byte[]? GetDeviceFormat(string deviceId, bool defaultFormat)
    {
        byte[]? result = null;
        Invoke(policyConfig =>
        {
            IntPtr slot = Marshal.AllocCoTaskMem(IntPtr.Size);
            try
            {
                Marshal.WriteIntPtr(slot, IntPtr.Zero);
                int hr = policyConfig.GetDeviceFormat(deviceId, defaultFormat, slot);
                IntPtr format = Marshal.ReadIntPtr(slot);
                if (format != IntPtr.Zero)
                {
                    result = CopyWaveFormat(format);
                    Marshal.FreeCoTaskMem(format);
                }
                // E_NOTFOUND / ERROR_NOT_FOUND: no format stored for this endpoint.
                return hr == unchecked((int)0x80070490) ? 0 : hr;
            }
            finally
            {
                Marshal.FreeCoTaskMem(slot);
            }
        });
        return result;
    }

    /// <summary>Sets the endpoint's shared-mode format like the Advanced tab does: the format the audio engine runs the
    /// device in, and the engine's mix format (32-bit float at the same rate and channels). Windows restarts the
    /// endpoint's streams, so apps playing on it may stop or glitch.</summary>
    public static void SetDeviceFormat(string deviceId, byte[] endpointFormat, byte[] mixFormat)
    {
        GCHandle endpoint = default;
        GCHandle mix = default;
        try
        {
            endpoint = GCHandle.Alloc(endpointFormat, GCHandleType.Pinned);
            mix = GCHandle.Alloc(mixFormat, GCHandleType.Pinned);
            Invoke(policyConfig => policyConfig.SetDeviceFormat(deviceId, endpoint.AddrOfPinnedObject(), mix.AddrOfPinnedObject()));
        }
        finally
        {
            if (mix.IsAllocated) mix.Free();
            if (endpoint.IsAllocated) endpoint.Free();
        }
    }

    /// <summary>Goes back to the driver's default shared-mode format ("Restore Defaults" in the Advanced tab).</summary>
    public static void ResetDeviceFormat(string deviceId) =>
        Invoke(policyConfig => policyConfig.ResetDeviceFormat(deviceId));

    /// <summary>Reads one value of the endpoint's property store (<paramref name="fxStore"/> false) or of its effects
    /// (FX) store, through the audio service. Returns a bool, uint, int or string for those types, null when the value
    /// isn't set (VT_EMPTY), and throws <see cref="NotSupportedException"/> for any other type.</summary>
    public static object? GetPropertyValue(string deviceId, bool fxStore, PropertyKey key)
    {
        object? result = null;
        Invoke(policyConfig =>
        {
            IntPtr variant = Marshal.AllocCoTaskMem(PropVariantSize);
            try
            {
                ZeroMemory(variant, PropVariantSize);
                int hr = policyConfig.GetPropertyValue(deviceId, fxStore, ref key, variant);
                if (hr >= 0) result = ReadPropVariant(variant);
                return hr;
            }
            finally
            {
                PropVariantClear(variant);
                Marshal.FreeCoTaskMem(variant);
            }
        });
        return result;
    }

    /// <summary>Writes a VT_UI4 value into the endpoint's property store or FX store. The audio service does the write,
    /// so no administrator rights are needed (the MMDevices registry keys themselves are only writable by it).</summary>
    public static void SetPropertyValue(string deviceId, bool fxStore, PropertyKey key, uint value)
    {
        IntPtr variant = Marshal.AllocCoTaskMem(PropVariantSize);
        try
        {
            ZeroMemory(variant, PropVariantSize);
            Marshal.WriteInt16(variant, VtUI4);
            Marshal.WriteInt32(variant, 8, unchecked((int)value));
            Invoke(policyConfig => policyConfig.SetPropertyValue(deviceId, fxStore, ref key, variant));
        }
        finally
        {
            Marshal.FreeCoTaskMem(variant);
        }
    }

    private const int PropVariantSize = 24; // x64: vt + 3 reserved WORDs, then a 16-byte union
    private const short VtEmpty = 0, VtI4 = 3, VtBool = 11, VtUI4 = 19, VtLpwstr = 31;

    private static object? ReadPropVariant(IntPtr variant)
    {
        short vt = Marshal.ReadInt16(variant);
        return vt switch
        {
            VtEmpty => null,
            VtBool => Marshal.ReadInt16(variant, 8) != 0,
            VtUI4 => unchecked((uint)Marshal.ReadInt32(variant, 8)),
            VtI4 => Marshal.ReadInt32(variant, 8),
            VtLpwstr => Marshal.PtrToStringUni(Marshal.ReadIntPtr(variant, 8)),
            _ => throw new NotSupportedException($"Property type VT {vt} isn't supported here"),
        };
    }

    private static byte[] CopyWaveFormat(IntPtr format)
    {
        // WAVEFORMATEX: wFormatTag, nChannels, nSamplesPerSec, nAvgBytesPerSec, nBlockAlign, wBitsPerSample, cbSize.
        int tag = (ushort)Marshal.ReadInt16(format);
        int extra = tag == 1 ? 0 : (ushort)Marshal.ReadInt16(format, 16); // WAVE_FORMAT_PCM may leave cbSize out
        var bytes = new byte[(tag == 1 ? 16 : 18) + extra];
        Marshal.Copy(format, bytes, 0, bytes.Length);
        return bytes;
    }

    private static void ZeroMemory(IntPtr p, int size)
    {
        for (int i = 0; i < size; i += 8) Marshal.WriteInt64(p, i, 0);
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(IntPtr variant);

    private static void Invoke(Func<IPolicyConfig, int> call)
    {
        var comType = Type.GetTypeFromCLSID(ClsidPolicyConfigClient)
            ?? throw new InvalidOperationException("CPolicyConfigClient COM class is not registered on this system.");

        object comObject = Activator.CreateInstance(comType)
            ?? throw new InvalidOperationException("Failed to activate CPolicyConfigClient.");

        try
        {
            Marshal.ThrowExceptionForHR(call((IPolicyConfig)comObject));
        }
        finally
        {
            Marshal.ReleaseComObject(comObject);
        }
    }
}
