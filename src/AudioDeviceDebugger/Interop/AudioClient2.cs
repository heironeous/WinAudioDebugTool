using System.Runtime.InteropServices;

namespace AudioDeviceDebugger.Interop;

// Raw WASAPI interop for capture streams that ask for a particular processing mode. NAudio 2.2.1 declares
// AudioClientProperties but its AudioClient has no SetClientProperties, so a stream's category (e.g. Communications)
// or the RAW option can't be set through it. IIDs, method order and enum values were checked against
// Windows.Win32.winmd (Microsoft.Windows.SDK.Win32Metadata).

/// <summary>AUDIO_STREAM_CATEGORY (the values used here).</summary>
internal enum AudioStreamCategory
{
    Other = 0,
    Communications = 3,
}

/// <summary>AUDCLNT_STREAMOPTIONS.</summary>
[Flags]
internal enum AudioClientStreamOptionFlags
{
    None = 0,
    Raw = 1,
}

/// <summary>AudioClientProperties (Windows 8.1+ layout: cbSize, bIsOffload, eCategory, Options).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioClientPropertiesNative
{
    public int Size;
    public int IsOffload;
    public AudioStreamCategory Category;
    public AudioClientStreamOptionFlags Options;
}

[ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient2Native
{
    // IAudioClient
    [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr audioSessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint padding);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr eventHandle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);

    // IAudioClient2
    [PreserveSig] int IsOffloadCapable(AudioStreamCategory category, out int offloadCapable);
    [PreserveSig] int SetClientProperties(ref AudioClientPropertiesNative properties);
    [PreserveSig] int GetBufferSizeLimits(IntPtr format, int eventDriven, out long minDuration, out long maxDuration);
}

[ComImport, Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient3Native
{
    // IAudioClient
    [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr audioSessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint padding);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr eventHandle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);

    // IAudioClient2
    [PreserveSig] int IsOffloadCapable(AudioStreamCategory category, out int offloadCapable);
    [PreserveSig] int SetClientProperties(ref AudioClientPropertiesNative properties);
    [PreserveSig] int GetBufferSizeLimits(IntPtr format, int eventDriven, out long minDuration, out long maxDuration);

    // IAudioClient3
    [PreserveSig] int GetSharedModeEnginePeriod(IntPtr format, out uint defaultPeriodInFrames, out uint fundamentalPeriodInFrames, out uint minPeriodInFrames, out uint maxPeriodInFrames);
    [PreserveSig] int GetCurrentSharedModeEnginePeriod(out IntPtr format, out uint currentPeriodInFrames);
    [PreserveSig] int InitializeSharedAudioStream(int streamFlags, uint periodInFrames, IntPtr format, IntPtr audioSessionGuid);
}

[ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClientNative
{
    [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}

[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioRenderClientNative
{
    [PreserveSig] int GetBuffer(uint numFramesRequested, out IntPtr data);
    [PreserveSig] int ReleaseBuffer(uint numFramesWritten, uint flags);
}

/// <summary>IAudioEffectsManager (Windows 11): lists the effects the audio engine applies to one stream.</summary>
[ComImport, Guid("4460B3AE-4B44-4527-8676-7548A8ACD260"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEffectsManagerNative
{
    [PreserveSig] int RegisterAudioEffectsChangedNotificationCallback(IntPtr client);
    [PreserveSig] int UnregisterAudioEffectsChangedNotificationCallback(IntPtr client);
    [PreserveSig] int GetAudioEffects(out IntPtr effects, out uint count);
    [PreserveSig] int SetAudioEffectState(Guid effectId, int state);
}

/// <summary>AUDIO_EFFECT.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioEffectNative
{
    public Guid Id;
    public int CanSetState;
    public int State; // AUDIO_EFFECT_STATE: 0 off, 1 on
}

/// <summary>Activates an <see cref="IAudioClient2Native"/> on an endpoint by device ID.</summary>
internal static class AudioClient2Activator
{
    private const int ClsctxAll = 23;

    // Created by CLSID, not via a [ComImport] class — see lesson 2 in CLAUDE.md / EndpointPropertyReader.
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioClient2 = typeof(IAudioClient2Native).GUID;
    private static readonly Guid IidAudioClient3 = typeof(IAudioClient3Native).GUID;

    public static IAudioClient2Native Activate(string deviceId) => Activate<IAudioClient2Native>(deviceId, IidAudioClient2);

    public static IAudioClient3Native ActivateClient3(string deviceId) => Activate<IAudioClient3Native>(deviceId, IidAudioClient3);

    private static T Activate<T>(string deviceId, Guid iid)
    {
        var enumerator = (IMMDeviceEnumeratorForActivation)Activator.CreateInstance(
            Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator, throwOnError: true)!)!;
        IMMDeviceForActivation? device = null;
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDevice(deviceId, out device));
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var instance));
            try
            {
                return (T)Marshal.GetObjectForIUnknown(instance);
            }
            finally
            {
                Marshal.Release(instance);
            }
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            // Never release the enumerator: CLSID_MMDeviceEnumerator is a singleton, and creating it by CLSID
            // can hand back the same RCW that NAudio's MMDeviceEnumerator wraps (lesson 15); ReleaseComObject
            // on it would detach NAudio's wrapper.
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumeratorForActivation
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDeviceForActivation device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceForActivation
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, out IntPtr instance);
    }
}

internal static class AudioPropertyKeys
{
    /// <summary>PKEY_Devices_AudioDevice_RawProcessingSupported (VT_BOOL).</summary>
    public static readonly NAudio.CoreAudioApi.PropertyKey RawProcessingSupported =
        new(new Guid("8943b373-388c-4395-b557-bc6dbaffafdb"), 2);
}

/// <summary>Names for the AUDIO_EFFECT_TYPE_* GUIDs a stream reports, e.g. "Acoustic echo cancellation" (from the
/// generated SDK GUID table — <see cref="KnownGuidNames"/>); unknown ones are shown as their GUID.</summary>
internal static class AudioEffectNames
{
    public static string Describe(Guid id) => KnownGuidNames.Describe(id) ?? id.ToString("B");
}
