using System.Runtime.InteropServices;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Interop;

/// <summary>Spatial sound configuration of a render endpoint, read from Windows' WinRT
/// <c>Windows.Media.Audio.SpatialAudioDeviceConfiguration</c> API (Windows 10 1809+).</summary>
public sealed record SpatialAudioState(
    bool IsSupported,
    string ActiveFormatGuid,
    string ActiveFormatName,
    string DefaultFormatGuid,
    string DefaultFormatName,
    IReadOnlyList<string> SupportedFormats)
{
    public bool IsActive => !SpatialAudioConfig.IsOff(ActiveFormatGuid);
    public bool ActiveDiffersFromDefault =>
        !string.Equals(
            SpatialAudioConfig.NormalizeGuid(ActiveFormatGuid),
            SpatialAudioConfig.NormalizeGuid(DefaultFormatGuid),
            StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Reads an output endpoint's spatial sound configuration (Off / Windows Sonic for Headphones / Dolby Atmos / DTS:X)
/// via the documented WinRT <c>Windows.Media.Audio.SpatialAudioDeviceConfiguration</c> API using
/// <c>RoGetActivationFactory</c> (same pattern as <see cref="AudioPolicyConfig"/>).
/// </summary>
/// <remarks>
/// Windows restricts <c>SetDefaultSpatialAudioFormatAsync</c> to the Windows Settings shell and the packaged codec
/// companion app that owns each format (<c>AccessDenied</c> for unpackaged desktop apps), so this helper reads the
/// active, default, and supported formats and the UI offers a one-click shortcut to Windows Sound settings to change it.
/// </remarks>
public static class SpatialAudioConfig
{
    private const string ClassName = "Windows.Media.Audio.SpatialAudioDeviceConfiguration";
    internal const string OffGuid = "{00000000-0000-0000-0000-000000000000}";
    private const int RoInitMultithreaded = 1;
    private const int SOk = 0;
    private const int SFalse = 1;
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    internal static readonly (string Guid, string DisplayName)[] KnownFormats =
    [
        ("{B53D940C-B846-4831-9F76-D102B9B725A0}", "Windows Sonic for Headphones"),
        ("{1459AC38-3875-49BF-BB59-0FE80F4D395D}", "Dolby Atmos for Headphones"),
        ("{A289735D-FA3E-4E35-9D7D-B6F896ACB2E7}", "Dolby Atmos for Home Theater"),
        ("{4C81E564-C8EF-4AD9-9F2C-9EF995533790}", "Dolby Atmos for Speakers"),
        ("{4444ACB0-8DC0-4C2C-A0D8-2C76DB470F86}", "DTS Headphone:X"),
        ("{ADAFD3C6-AC4C-404A-836A-9615E9060564}", "DTS:X Ultra"),
        ("{10201B4A-3322-4967-BF40-2CAA9BAFCA44}", "DTS:X for Home Theater"),
    ];

    /// <summary>True when <paramref name="guid"/> represents Spatial Sound turned off (empty or all-zero GUID).</summary>
    public static bool IsOff(string? guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return true;
        string normalized = NormalizeGuid(guid);
        return normalized.Equals(OffGuid, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Normalizes a GUID string to upper-case braced format <c>{XXXXXXXX-...}</c>.</summary>
    public static string NormalizeGuid(string? guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return OffGuid;
        string trimmed = guid.Trim();
        return Guid.TryParse(trimmed, out var parsed)
            ? parsed.ToString("B").ToUpperInvariant()
            : trimmed.ToUpperInvariant();
    }

    /// <summary>Human-readable name for a <c>SpatialAudioFormatSubtype</c> GUID string.</summary>
    public static string FormatName(string? guid)
    {
        if (IsOff(guid)) return "Off";
        string normalized = NormalizeGuid(guid);
        foreach (var (knownGuid, name) in KnownFormats)
        {
            if (knownGuid.Equals(normalized, StringComparison.OrdinalIgnoreCase)) return name;
        }
        return $"Custom ({normalized})";
    }

    /// <summary>Reads the spatial audio configuration of a render endpoint, or null if unsupported on this OS/device.</summary>
    public static SpatialAudioState? TryRead(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return null;

        int initHr = RoInitialize(RoInitMultithreaded);
        bool shouldUninit = initHr is SOk or SFalse;
        if (!shouldUninit && initHr != RpcEChangedMode)
        {
            return null;
        }

        IntPtr classNameHstr = IntPtr.Zero;
        IntPtr deviceIdHstr = IntPtr.Zero;
        IntPtr factoryPtr = IntPtr.Zero;
        IntPtr configPtr = IntPtr.Zero;
        object? staticsObj = null;
        object? configObj = null;
        try
        {
            if (WindowsCreateString(ClassName, ClassName.Length, out classNameHstr) < 0) return null;

            Guid staticsIid = typeof(ISpatialAudioDeviceConfigurationStatics).GUID;
            if (RoGetActivationFactory(classNameHstr, ref staticsIid, out factoryPtr) < 0 || factoryPtr == IntPtr.Zero)
                return null;

            staticsObj = Marshal.GetObjectForIUnknown(factoryPtr);
            var statics = (ISpatialAudioDeviceConfigurationStatics)staticsObj;
            string interfacePath = AudioPolicyConfig.ToInterfacePath(endpointId, AudioDirection.Output);
            if (WindowsCreateString(interfacePath, interfacePath.Length, out deviceIdHstr) < 0) return null;

            if (statics.GetForDeviceId(deviceIdHstr, out configPtr) < 0 || configPtr == IntPtr.Zero) return null;

            configObj = Marshal.GetObjectForIUnknown(configPtr);
            var config = (ISpatialAudioDeviceConfiguration)configObj;

            bool supported = config.get_IsSpatialAudioSupported(out bool s) >= 0 && s;
            string activeGuid = ReadHStringProperty(config.get_ActiveSpatialAudioFormat);
            string defaultGuid = ReadHStringProperty(config.get_DefaultSpatialAudioFormat);

            var supportedFormats = new List<string>();
            if (supported)
            {
                foreach (var (guid, name) in KnownFormats)
                {
                    if (IsFormatSupported(config, guid)) supportedFormats.Add(name);
                }
            }

            return new SpatialAudioState(
                IsSupported: supported,
                ActiveFormatGuid: NormalizeGuid(activeGuid),
                ActiveFormatName: FormatName(activeGuid),
                DefaultFormatGuid: NormalizeGuid(defaultGuid),
                DefaultFormatName: FormatName(defaultGuid),
                SupportedFormats: supportedFormats);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (configObj is not null && Marshal.IsComObject(configObj)) Marshal.ReleaseComObject(configObj);
            if (staticsObj is not null && Marshal.IsComObject(staticsObj)) Marshal.ReleaseComObject(staticsObj);
            if (configPtr != IntPtr.Zero) Marshal.Release(configPtr);
            if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
            if (deviceIdHstr != IntPtr.Zero) WindowsDeleteString(deviceIdHstr);
            if (classNameHstr != IntPtr.Zero) WindowsDeleteString(classNameHstr);
            if (shouldUninit) RoUninitialize();
        }
    }

    private delegate int HStringGetter(out IntPtr hstring);

    private static string ReadHStringProperty(HStringGetter getter)
    {
        IntPtr hstr = IntPtr.Zero;
        try
        {
            if (getter(out hstr) < 0 || hstr == IntPtr.Zero) return OffGuid;
            IntPtr buf = WindowsGetStringRawBuffer(hstr, out uint length);
            return buf == IntPtr.Zero ? OffGuid : Marshal.PtrToStringUni(buf, (int)length);
        }
        finally
        {
            if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
        }
    }

    private static bool IsFormatSupported(ISpatialAudioDeviceConfiguration config, string formatGuid)
    {
        IntPtr hstr = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(formatGuid, formatGuid.Length, out hstr) < 0) return false;
            return config.IsSpatialAudioFormatSupported(hstr, out bool supported) >= 0 && supported;
        }
        finally
        {
            if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
        }
    }

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll")]
    private static extern void RoUninitialize();

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [ComImport]
    [Guid("3ec37f7b-936d-4e04-9728-2827d9f758c4")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpatialAudioDeviceConfigurationStatics
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();

        [PreserveSig]
        int GetForDeviceId(IntPtr deviceId, out IntPtr config);
    }

    [ComImport]
    [Guid("ee830034-61cf-5749-9da4-10f0fe028199")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpatialAudioDeviceConfiguration
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();

        [PreserveSig]
        int get_DeviceId(out IntPtr value);

        [PreserveSig]
        int get_IsSpatialAudioSupported([MarshalAs(UnmanagedType.U1)] out bool value);

        [PreserveSig]
        int IsSpatialAudioFormatSupported(IntPtr subtype, [MarshalAs(UnmanagedType.U1)] out bool value);

        [PreserveSig]
        int get_ActiveSpatialAudioFormat(out IntPtr value);

        [PreserveSig]
        int get_DefaultSpatialAudioFormat(out IntPtr value);
    }
}
