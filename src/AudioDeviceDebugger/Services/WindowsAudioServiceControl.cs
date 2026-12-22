using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AudioDeviceDebugger.Services;

public enum WindowsServiceState
{
    Unknown,
    Stopped,
    StartPending,
    StopPending,
    Running,
    ContinuePending,
    PausePending,
    Paused,
}

public sealed record AudioServiceStatus(
    string ServiceName,
    string DisplayName,
    WindowsServiceState State,
    int ProcessId = 0,
    string? Error = null)
{
    public bool IsRunning => State == WindowsServiceState.Running;

    public string StateText => Error is not null ? $"Error ({Error})" : FormatState(State);

    public string ToolTip => Error is not null
        ? $"{DisplayName} ({ServiceName})\nCouldn't query status: {Error}"
        : $"{DisplayName} ({ServiceName})\nStatus: {FormatState(State)}" + (ProcessId > 0 ? $"\nPID: {ProcessId}" : "");

    public static string FormatState(WindowsServiceState state) => state switch
    {
        WindowsServiceState.Running => "Running",
        WindowsServiceState.Stopped => "Stopped",
        WindowsServiceState.StartPending => "Starting…",
        WindowsServiceState.StopPending => "Stopping…",
        WindowsServiceState.ContinuePending => "Resuming…",
        WindowsServiceState.PausePending => "Pausing…",
        WindowsServiceState.Paused => "Paused",
        _ => "Unknown",
    };
}

public interface IWindowsAudioServiceControl
{
    /// <summary>Queries the status of <c>Audiosrv</c> and <c>AudioEndpointBuilder</c>. Works without admin rights.</summary>
    Task<IReadOnlyList<AudioServiceStatus>> QueryStatusAsync();

    /// <summary>Restarts <c>Audiosrv</c> and <c>AudioEndpointBuilder</c>. Requires administrator rights.</summary>
    Task RestartServicesAsync();
}

/// <summary>
/// Queries and restarts Windows' core audio services (<c>Audiosrv</c> and <c>AudioEndpointBuilder</c>) via Win32's
/// Service Control Manager (<c>advapi32.dll</c>). Querying status works unelevated; restarting requires admin rights.
/// </summary>
public sealed class WindowsAudioServiceControl : IWindowsAudioServiceControl
{
    public const string AudioSrvName = "Audiosrv";
    public const string EndpointBuilderName = "AudioEndpointBuilder";

    private static readonly (string Name, string Display)[] TrackedServices =
    [
        (AudioSrvName, "Windows Audio"),
        (EndpointBuilderName, "Audio Endpoint Builder"),
    ];

    private static readonly TimeSpan StateWaitTimeout = TimeSpan.FromSeconds(15);

    public Task<IReadOnlyList<AudioServiceStatus>> QueryStatusAsync() =>
        Task.Run<IReadOnlyList<AudioServiceStatus>>(() =>
        {
            var results = new List<AudioServiceStatus>(TrackedServices.Length);
            IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero)
            {
                string error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                foreach (var (name, display) in TrackedServices)
                {
                    results.Add(new AudioServiceStatus(name, display, WindowsServiceState.Unknown, Error: error));
                }
                return results;
            }

            try
            {
                foreach (var (name, display) in TrackedServices)
                {
                    results.Add(QueryOne(scm, name, display));
                }
                return results;
            }
            finally
            {
                CloseServiceHandle(scm);
            }
        });

    public Task RestartServicesAsync() => Task.Run(() =>
    {
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        try
        {
            // Audiosrv depends on AudioEndpointBuilder: stop Audiosrv first, then EndpointBuilder, then start both back up.
            StopService(scm, AudioSrvName);
            StopService(scm, EndpointBuilderName);
            StartServiceByName(scm, EndpointBuilderName);
            StartServiceByName(scm, AudioSrvName);
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    });

    private static AudioServiceStatus QueryOne(IntPtr scm, string name, string display)
    {
        IntPtr service = OpenServiceW(scm, name, ServiceQueryStatus);
        if (service == IntPtr.Zero)
        {
            return new AudioServiceStatus(name, display, WindowsServiceState.Unknown,
                Error: new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
        try
        {
            if (!TryQueryProcessStatus(service, out var status, out int error))
            {
                return new AudioServiceStatus(name, display, WindowsServiceState.Unknown,
                    Error: new Win32Exception(error).Message);
            }
            return new AudioServiceStatus(name, display, MapState(status.CurrentState), (int)status.ProcessId);
        }
        finally
        {
            CloseServiceHandle(service);
        }
    }

    private static void StopService(IntPtr scm, string name)
    {
        IntPtr service = OpenServiceW(scm, name, ServiceQueryStatus | ServiceStop);
        if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (TryQueryProcessStatus(service, out var current) && current.CurrentState == ServiceStopped) return;
            if (!ControlService(service, ServiceControlStop, out _))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ErrorServiceNotActive) throw new Win32Exception(err);
                return;
            }
            WaitForState(service, name, ServiceStopped);
        }
        finally
        {
            CloseServiceHandle(service);
        }
    }

    private static void StartServiceByName(IntPtr scm, string name)
    {
        IntPtr service = OpenServiceW(scm, name, ServiceQueryStatus | ServiceStart);
        if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (TryQueryProcessStatus(service, out var current) && current.CurrentState == ServiceRunning) return;
            if (!StartServiceW(service, 0, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ErrorServiceAlreadyRunning) throw new Win32Exception(err);
                return;
            }
            WaitForState(service, name, ServiceRunning);
        }
        finally
        {
            CloseServiceHandle(service);
        }
    }

    private static void WaitForState(IntPtr service, string name, uint desiredState)
    {
        var deadline = DateTime.UtcNow + StateWaitTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (TryQueryProcessStatus(service, out var status) && status.CurrentState == desiredState) return;
            Thread.Sleep(150);
        }
        throw new TimeoutException($"Timed out waiting for {name} to reach state {MapState(desiredState)}.");
    }

    internal static WindowsServiceState MapState(uint state) => state switch
    {
        1 => WindowsServiceState.Stopped,
        2 => WindowsServiceState.StartPending,
        3 => WindowsServiceState.StopPending,
        4 => WindowsServiceState.Running,
        5 => WindowsServiceState.ContinuePending,
        6 => WindowsServiceState.PausePending,
        7 => WindowsServiceState.Paused,
        _ => WindowsServiceState.Unknown,
    };

    private static bool TryQueryProcessStatus(IntPtr service, out ServiceStatusProcess status) =>
        TryQueryProcessStatus(service, out status, out _);

    private static bool TryQueryProcessStatus(IntPtr service, out ServiceStatusProcess status, out int lastError)
    {
        int size = Marshal.SizeOf<ServiceStatusProcess>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryServiceStatusEx(service, ScStatusProcessInfo, buffer, size, out _))
            {
                lastError = Marshal.GetLastWin32Error();
                status = default;
                return false;
            }
            lastError = 0;
            status = Marshal.PtrToStructure<ServiceStatusProcess>(buffer);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceStopped = 1;
    private const uint ServiceRunning = 4;
    private const int ScStatusProcessInfo = 0;
    private const int ErrorServiceNotActive = 1062;
    private const int ErrorServiceAlreadyRunning = 1056;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr scm, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, IntPtr buffer, int bufSize, out int bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceW(IntPtr service, int numServiceArgs, IntPtr serviceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
