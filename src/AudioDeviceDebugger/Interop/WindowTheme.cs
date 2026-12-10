using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace AudioDeviceDebugger.Interop;

/// <summary>Gives a window's title bar the app's colours (it is drawn by Windows, not by WPF).</summary>
internal static class WindowTheme
{
    private const int DwmwaColorDefault = unchecked((int)0xFFFFFFFF);

    /// <summary>Call once the window has a handle (OnSourceInitialized), and again when the theme changes. Dark or
    /// light caption text, and the window's background as the caption colour; with <paramref name="systemColors"/>
    /// (high contrast) Windows' own title bar. Older Windows versions don't know these attributes and return an
    /// error, which is ignored: the title bar just stays as it was.</summary>
    public static unsafe void ApplyTitleBar(Window window, Color caption, bool dark, bool systemColors)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        var hwnd = new HWND(handle);
        int darkMode = dark && !systemColors ? 1 : 0;
        _ = PInvoke.DwmSetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_USE_IMMERSIVE_DARK_MODE, &darkMode, sizeof(int));

        int colorRef = systemColors ? DwmwaColorDefault : caption.R | caption.G << 8 | caption.B << 16;
        _ = PInvoke.DwmSetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CAPTION_COLOR, &colorRef, sizeof(int));
    }
}
