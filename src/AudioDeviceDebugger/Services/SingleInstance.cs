using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AudioDeviceDebugger.Services;

/// <summary>
/// Keeps at most one copy of the app running per user session (unless <c>--new-instance</c> is passed), so two
/// copies don't fight over mic priming or write to the same daily event log. A second launch signals the running
/// copy to come to the front and exits. During "Restart as admin", the new elevated copy receives
/// <c>--replacing-pid=&lt;pid&gt;</c> and waits briefly for the old copy to exit and release the mutex.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string DefaultMutexName = @"Local\AudioDeviceDebugger.SingleInstance";
    public const string DefaultActivateEventName = @"Local\AudioDeviceDebugger.Activate";
    public const string NewInstanceArg = "--new-instance";
    public const string ReplacingPidPrefix = "--replacing-pid=";

    private static readonly TimeSpan ReplaceWaitTimeout = TimeSpan.FromSeconds(5);

    private readonly Mutex? _mutex;
    private readonly EventWaitHandle? _activateEvent;
    private readonly ManualResetEventSlim? _stopListening;
    private readonly Thread? _listener;
    private bool _ownsMutex;
    private bool _disposed;

    private SingleInstance(bool isPrimary, Mutex? mutex = null, EventWaitHandle? activateEvent = null,
        Action? onActivate = null)
    {
        IsPrimary = isPrimary;
        _mutex = mutex;
        _ownsMutex = mutex is not null;
        _activateEvent = activateEvent;

        if (isPrimary && activateEvent is not null && onActivate is not null)
        {
            _stopListening = new ManualResetEventSlim(false);
            _listener = new Thread(() => ListenLoop(activateEvent, _stopListening, onActivate))
            {
                IsBackground = true,
                Name = "Single-instance activation listener",
            };
            _listener.Start();
        }
    }

    /// <summary>True if this process should run normally; false if another copy is already running and has been
    /// signalled to come to the front.</summary>
    public bool IsPrimary { get; }

    /// <summary>True when <c>--new-instance</c> was passed to opt out of single-instance enforcement.</summary>
    public static bool AllowMultiple(IEnumerable<string> args) =>
        args.Any(a => string.Equals(a, NewInstanceArg, StringComparison.OrdinalIgnoreCase));

    /// <summary>The PID passed via <c>--replacing-pid=&lt;pid&gt;</c> during an elevated restart, or null.</summary>
    public static int? ReplacingPid(IEnumerable<string> args)
    {
        foreach (string arg in args)
        {
            if (arg.StartsWith(ReplacingPidPrefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(arg[ReplacingPidPrefix.Length..], out int pid) && pid > 0)
            {
                return pid;
            }
        }
        return null;
    }

    /// <summary>Removes internal handoff arguments (such as <c>--replacing-pid=…</c>) before forwarding args.</summary>
    public static IEnumerable<string> WithoutInternalArgs(IEnumerable<string> args) =>
        args.Where(a => !a.StartsWith(ReplacingPidPrefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>Attempts to become the single running instance. If another instance already owns the mutex, signals it
    /// to activate and returns an instance with <see cref="IsPrimary"/> = false.</summary>
    public static SingleInstance TryAcquire(
        IEnumerable<string> args,
        Action? onActivate = null,
        string mutexName = DefaultMutexName,
        string activateEventName = DefaultActivateEventName,
        TimeSpan? replaceTimeout = null)
    {
        var argList = args as IReadOnlyList<string> ?? args.ToList();
        if (AllowMultiple(argList))
        {
            return new SingleInstance(isPrimary: true);
        }

        Mutex mutex;
        bool acquired;
        try
        {
            mutex = new Mutex(initiallyOwned: true, mutexName, out acquired);
        }
        catch (UnauthorizedAccessException)
        {
            // Another instance running elevated created the mutex with a stricter ACL: signal it and exit.
            SignalExisting(activateEventName);
            return new SingleInstance(isPrimary: false);
        }

        if (!acquired && ReplacingPid(argList) is not null)
        {
            try
            {
                acquired = mutex.WaitOne(replaceTimeout ?? ReplaceWaitTimeout);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
        }

        if (!acquired)
        {
            mutex.Dispose();
            SignalExisting(activateEventName);
            return new SingleInstance(isPrimary: false);
        }

        EventWaitHandle? activateEvent = null;
        try
        {
            activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, activateEventName);
        }
        catch
        {
            // Best-effort: fallback window activation still works without the named event.
        }

        return new SingleInstance(isPrimary: true, mutex, activateEvent, onActivate);
    }

    private static void ListenLoop(EventWaitHandle activateEvent, ManualResetEventSlim stop, Action onActivate)
    {
        var handles = new[] { stop.WaitHandle, activateEvent };
        while (true)
        {
            int signalled;
            try
            {
                signalled = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            if (signalled == 0) return;
            try
            {
                onActivate();
            }
            catch
            {
                // Never crash the background listener.
            }
        }
    }

    private static void SignalExisting(string activateEventName)
    {
        try
        {
            using var existing = EventWaitHandle.OpenExisting(activateEventName);
            existing.Set();
            return;
        }
        catch
        {
            // Named event absent or inaccessible across elevation boundary (UIPI): try focusing by window handle.
        }

        TryFocusExistingWindow();
    }

    private static void TryFocusExistingWindow()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            var processes = Process.GetProcessesByName(current.ProcessName);
            bool focused = false;
            foreach (var process in processes)
            {
                using (process)
                {
                    if (focused || process.Id == current.Id) continue;
                    IntPtr hwnd = process.MainWindowHandle;
                    if (hwnd == IntPtr.Zero) continue;
                    ShowWindow(hwnd, SwRestore);
                    SetForegroundWindow(hwnd);
                    focused = true;
                }
            }
        }
        catch
        {
            // Best-effort.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _stopListening?.Set();
            _listener?.Join(TimeSpan.FromMilliseconds(500));
        }
        catch
        {
            // Best-effort.
        }
        _stopListening?.Dispose();
        _activateEvent?.Dispose();

        if (_mutex is not null)
        {
            if (_ownsMutex)
            {
                try { _mutex.ReleaseMutex(); } catch { /* may be disposed on another thread */ }
                _ownsMutex = false;
            }
            _mutex.Dispose();
        }
    }

    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
