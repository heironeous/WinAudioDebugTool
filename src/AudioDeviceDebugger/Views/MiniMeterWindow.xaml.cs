using System.Windows;
using System.Windows.Media;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views;

public partial class MiniMeterWindow : Window
{
    private readonly MiniMeterViewModel _viewModel;
    private readonly Action _restoreMainWindow;

    public MiniMeterWindow(MiniMeterViewModel viewModel, Action restoreMainWindow)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _restoreMainWindow = restoreMainWindow;
        DataContext = _viewModel;
        Closed += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            _viewModel.Dispose();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTitleBar();
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyTitleBar();

    private void ApplyTitleBar()
    {
        if (TryFindResource("SurfaceBase") is SolidColorBrush background)
        {
            WindowTheme.ApplyTitleBar(this, background.Color, dark: ThemeManager.Current == AppTheme.Dark,
                systemColors: ThemeManager.Current == AppTheme.HighContrast);
        }
    }

    private void OpenMainButton_Click(object sender, RoutedEventArgs e) => _restoreMainWindow();
}
