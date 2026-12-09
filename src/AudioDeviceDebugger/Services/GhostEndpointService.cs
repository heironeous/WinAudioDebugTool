using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AudioDeviceDebugger.Services;

public interface IGhostEndpointService
{
    /// <summary>Uninstalls a disconnected ("Not present") audio endpoint's software device node
    /// (<c>SWD\MMDEVAPI\{endpointId}</c>), like Uninstall Device in Device Manager. Requires administrator rights.</summary>
    Task RemoveEndpointAsync(string endpointId);
}

/// <summary>
/// Removes stale "Not present" ghost audio endpoints using SetupAPI (<c>SetupDiOpenDeviceInfoW</c>) and
/// <c>DiUninstallDevice</c> (<c>newdev.dll</c>). Windows recreates the endpoint automatically if the device is
/// plugged back in later.
/// </summary>
public sealed class GhostEndpointService : IGhostEndpointService
{
    public static string DeviceInstanceIdFor(string endpointId) => @"SWD\MMDEVAPI\" + endpointId;

    public Task RemoveEndpointAsync(string endpointId) => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(endpointId))
        {
            throw new ArgumentException("Endpoint ID is required.", nameof(endpointId));
        }

        string instanceId = DeviceInstanceIdFor(endpointId);
        IntPtr deviceInfoSet = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (deviceInfoSet == InvalidHandleValue)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        try
        {
            var devInfoData = new SpDevinfoData { Size = Marshal.SizeOf<SpDevinfoData>() };
            if (!SetupDiOpenDeviceInfoW(deviceInfoSet, instanceId, IntPtr.Zero, 0, ref devInfoData))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                    "Windows no longer has a Device Manager entry for this endpoint.");
            }
            if (!DiUninstallDevice(IntPtr.Zero, deviceInfoSet, ref devInfoData, 0, out _))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }
    });

    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        public int Size;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiOpenDeviceInfoW(IntPtr deviceInfoSet, string deviceInstanceId, IntPtr hwndParent,
        uint openFlags, ref SpDevinfoData deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("newdev.dll", SetLastError = true)]
    private static extern bool DiUninstallDevice(IntPtr hwndParent, IntPtr deviceInfoSet, ref SpDevinfoData deviceInfoData,
        uint flags, out bool needReboot);
}
