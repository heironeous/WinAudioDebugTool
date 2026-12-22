using System.Runtime.InteropServices;

namespace AudioDeviceDebugger.Interop;

/// <summary>
/// Mirrors <c>Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus</c>.
/// </summary>
public enum AppCapabilityAccessStatus
{
    DeniedBySystem = 0,
    NotDeclaredByApp = 1,
    DeniedByUser = 2,
    UserPromptRequired = 3,
    Allowed = 4,
}

/// <summary>
/// Queries Windows' Capability Access Manager (<c>Windows.Security.Authorization.AppCapabilityAccess.AppCapability</c>)
/// directly via WinRT activation so we get the exact access verdict Windows enforces for desktop apps (Windows 10
/// 1903+ and Windows 11), instead of guessing from undocumented ConsentStore registry keys.
/// </summary>
internal static class AppCapabilityAccess
{
    private const string ClassName = "Windows.Security.Authorization.AppCapabilityAccess.AppCapability";
    private const int RoInitMultithreaded = 1;
    private const int SOk = 0;
    private const int SFalse = 1;
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    /// <summary>
    /// Returns the OS capability access status for <paramref name="capabilityName"/> (e.g. <c>"microphone"</c>),
    /// or <see langword="null"/> if the WinRT API is unavailable on this version of Windows.
    /// </summary>
    public static AppCapabilityAccessStatus? TryCheckAccess(string capabilityName)
    {
        if (string.IsNullOrWhiteSpace(capabilityName)) return null;

        int initHr = RoInitialize(RoInitMultithreaded);
        bool shouldUninit = initHr is SOk or SFalse;
        if (!shouldUninit && initHr != RpcEChangedMode)
        {
            return null;
        }

        IntPtr classNameHString = IntPtr.Zero;
        IntPtr capabilityHString = IntPtr.Zero;
        IntPtr factoryPtr = IntPtr.Zero;
        IntPtr capabilityPtr = IntPtr.Zero;
        object? staticsObj = null;
        object? capabilityObj = null;

        try
        {
            if (WindowsCreateString(ClassName, ClassName.Length, out classNameHString) < 0) return null;

            Guid staticsIid = typeof(IAppCapabilityStatics).GUID;
            if (RoGetActivationFactory(classNameHString, ref staticsIid, out factoryPtr) < 0 || factoryPtr == IntPtr.Zero)
            {
                return null;
            }

            staticsObj = Marshal.GetObjectForIUnknown(factoryPtr);
            var statics = (IAppCapabilityStatics)staticsObj;

            if (WindowsCreateString(capabilityName, capabilityName.Length, out capabilityHString) < 0) return null;
            if (statics.Create(capabilityHString, out capabilityPtr) < 0 || capabilityPtr == IntPtr.Zero) return null;

            capabilityObj = Marshal.GetObjectForIUnknown(capabilityPtr);
            var capability = (IAppCapability)capabilityObj;

            return capability.CheckAccess(out AppCapabilityAccessStatus status) >= 0 ? status : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (capabilityObj is not null && Marshal.IsComObject(capabilityObj))
            {
                Marshal.ReleaseComObject(capabilityObj);
            }
            if (staticsObj is not null && Marshal.IsComObject(staticsObj))
            {
                Marshal.ReleaseComObject(staticsObj);
            }
            if (capabilityPtr != IntPtr.Zero) Marshal.Release(capabilityPtr);
            if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
            if (capabilityHString != IntPtr.Zero) WindowsDeleteString(capabilityHString);
            if (classNameHString != IntPtr.Zero) WindowsDeleteString(classNameHString);
            if (shouldUninit) RoUninitialize();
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
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
}

// WinRT IInspectable interfaces expressed as IUnknown with 3 leading placeholder slots, matching AudioPolicyConfig.cs.
// Vtable order verified against Windows.Security.winmd metadata tokens.

[ComImport]
[Guid("7c353e2a-46ee-44e5-af3d-6ad3fc49bd22")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAppCapabilityStatics
{
    // IInspectable
    void GetIids();
    void GetRuntimeClassName();
    void GetTrustLevel();

    // IAppCapabilityStatics
    void RequestAccessForCapabilitiesAsync();
    void RequestAccessForCapabilitiesForUserAsync();

    [PreserveSig]
    int Create(IntPtr capabilityName, out IntPtr capability);

    void CreateWithProcessIdForUser();
}

[ComImport]
[Guid("4c49d915-8a2a-4295-9437-2df7c396aff4")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAppCapability
{
    // IInspectable
    void GetIids();
    void GetRuntimeClassName();
    void GetTrustLevel();

    // IAppCapability
    void GetCapabilityName();
    void GetUser();
    void RequestAccessAsync();

    [PreserveSig]
    int CheckAccess(out AppCapabilityAccessStatus status);

    void AddAccessChanged();
    void RemoveAccessChanged();
}
