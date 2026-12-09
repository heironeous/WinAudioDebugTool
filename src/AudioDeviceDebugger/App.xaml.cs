using System.Windows;
using System.Windows.Threading;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger;

public partial class App : Application
{
    private SingleInstance? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        _singleInstance = SingleInstance.TryAcquire(e.Args, onActivate: () => Dispatcher.BeginInvoke(BringMainWindowToFront));
        if (!_singleInstance.IsPrimary)
        {
            Shutdown(0);
            return;
        }

        Views.ThemeManager.Initialize(this, e.Args);
        base.OnStartup(e);

        var window = new Views.MainWindow();
        MainWindow = window;
        if (BackgroundPreferences.HasMinimizedArg(e.Args))
        {
            window.StartMinimizedToTray();
        }
        else
        {
            window.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        _singleInstance?.Dispose();
        _singleInstance = null;
        base.OnExit(e);
    }

    private void BringMainWindowToFront()
    {
        if (MainWindow is not { } window) return;
        if (!window.IsVisible)
        {
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Activate();
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string? logPath = CrashLog.Write("DispatcherUnhandledException", e.Exception);
        string saved = logPath is not null ? $"\n\nDetails were saved to:\n{logPath}" : "";
        MessageBox.Show(
            $"Unhandled error: {e.Exception.Message}{saved}\n\n{e.Exception}",
            "Audio Device Debugger",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        CrashLog.Write("AppDomain.UnhandledException", e.ExceptionObject as Exception,
            extra: $"IsTerminating={e.IsTerminating}" + (e.ExceptionObject is Exception ? "" : $", Object={e.ExceptionObject}"));

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
        CrashLog.Write("TaskScheduler.UnobservedTaskException", e.Exception);
}
