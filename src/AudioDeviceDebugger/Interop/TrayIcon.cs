using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AudioDeviceDebugger.Interop;

/// <summary>
/// Lightweight Win32 <c>Shell_NotifyIconW</c> wrapper for system tray mode and Windows Action Center balloon/toast
/// notifications — zero WinForms or external NuGet dependencies.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WmUser = 0x0400;
    private const int WmTrayCallback = WmUser + 0x101;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetVersion = 0x00000004;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;

    private const uint NiifInfo = 0x00000001;
    private const uint NiifWarning = 0x00000002;
    private const uint NiifError = 0x00000003;

    private const uint NotifyIconVersion4 = 4;

    private readonly uint _taskbarCreatedMsg;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _added;
    private bool _visible;
    private bool _version4Active;
    private string _toolTip = "Audio Device Debugger";
    private bool _disposed;

    public TrayIcon()
    {
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
    }

    public event EventHandler? LeftClicked;
    public event EventHandler? RightClicked;

    public bool IsVisible
    {
        get => _visible;
        set
        {
            if (_visible == value && (_visible == _added || _hwnd == IntPtr.Zero)) return;
            _visible = value;
            if (_hwnd == IntPtr.Zero) return;
            if (_visible) EnsureAdded();
            else RemoveIcon();
        }
    }

    public string ToolTip
    {
        get => _toolTip;
        set
        {
            _toolTip = Truncate(value ?? "", 127);
            if (_added) UpdateTooltip();
        }
    }

    /// <summary>Attaches to the main window's HWND after <c>SourceInitialized</c>.</summary>
    public void Attach(Window window)
    {
        if (_disposed) return;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Clean up any prior attachment so repeated calls don't leak icon handles or duplicate WndProc hooks.
        if (_hwndSource is not null)
        {
            RemoveIcon();
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }

        _hwnd = hwnd;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        _hIcon = LoadAppIcon();

        if (_visible) EnsureAdded();
    }

    /// <summary>Shows a Windows notification balloon/toast from the tray icon (requires icon to be visible).</summary>
    public void ShowNotification(string title, string message, bool isWarning = false, bool isError = false)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        if (!_added) EnsureAdded();
        if (!_added) return;

        var data = CreateBaseData();
        data.uFlags = NifInfo;
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = isError ? NiifError : isWarning ? NiifWarning : NiifInfo;
        Shell_NotifyIconW(NimModify, ref data);
    }

    private void EnsureAdded()
    {
        if (_added || _hwnd == IntPtr.Zero) return;
        var data = CreateBaseData();
        data.uFlags = NifMessage | NifIcon | NifTip;
        data.uCallbackMessage = WmTrayCallback;
        data.hIcon = _hIcon;
        data.szTip = _toolTip;
        if (Shell_NotifyIconW(NimAdd, ref data))
        {
            _added = true;
            data.uTimeoutOrVersion = NotifyIconVersion4;
            _version4Active = Shell_NotifyIconW(NimSetVersion, ref data);
        }
    }

    private void UpdateTooltip()
    {
        if (!_added || _hwnd == IntPtr.Zero) return;
        var data = CreateBaseData();
        data.uFlags = NifTip;
        data.szTip = _toolTip;
        Shell_NotifyIconW(NimModify, ref data);
    }

    private void RemoveIcon()
    {
        if (!_added || _hwnd == IntPtr.Zero) return;
        var data = CreateBaseData();
        Shell_NotifyIconW(NimDelete, ref data);
        _added = false;
    }

    private NotifyIconData CreateBaseData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg && _visible)
        {
            _added = false;
            EnsureAdded();
            return IntPtr.Zero;
        }

        if (msg == WmTrayCallback)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg is WmLButtonUp or WmLButtonDblClk)
            {
                LeftClicked?.Invoke(this, EventArgs.Empty);
                handled = true;
            }
            else if ((_version4Active && mouseMsg == WmContextMenu)
                     || (!_version4Active && mouseMsg == WmRButtonUp))
            {
                SetForegroundWindow(_hwnd);
                RightClicked?.Invoke(this, EventArgs.Empty);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private static IntPtr LoadAppIcon()
    {
        string? exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
        {
            IntPtr[] small = new IntPtr[1];
            uint extracted = ExtractIconExW(exe, 0, null, small, 1);
            if (extracted > 0 && small[0] != IntPtr.Zero) return small[0];
        }
        return IntPtr.Zero;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveIcon();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);
}
