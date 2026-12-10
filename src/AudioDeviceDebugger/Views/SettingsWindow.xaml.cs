using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views;

/// <summary>Global program and system-wide audio settings (background &amp; tray, communications ducking, Windows audio services).</summary>
public partial class SettingsWindow : Window
{
    private readonly MainViewModel _viewModel;

    public SettingsWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
        Closed += OnClosed;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTitleBar();
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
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

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (pref, label) in new[] { ("System", "Follow Windows (System)"), ("Dark", "Dark"), ("Light", "Light") })
        {
            bool current = string.Equals(ThemeManager.UserPreferenceName, pref, StringComparison.OrdinalIgnoreCase);
            var item = new MenuItem { Header = label, IsChecked = current };
            if (!current) item.Click += (_, _) => _viewModel.SetThemePreference(pref);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void DuckingButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var preference in CommunicationsDuckingService.All)
        {
            bool current = preference == _viewModel.DuckingPreference;
            var item = new MenuItem { Header = CommunicationsDuckingService.Label(preference), IsChecked = current };
            if (!current) item.Click += (_, _) => _viewModel.SetDuckingPreference(preference);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private async void RefreshAudioServicesButton_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.RefreshAudioServicesAsync();

    private async void RestartAudioServicesButton_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            "Restart Windows Audio (Audiosrv) and Audio Endpoint Builder?\n\nAll active audio playback and calls will briefly interrupt while Windows restarts its audio engine.",
            "Restart Windows audio services",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        await _viewModel.RestartAudioServicesAsync();
    }

    private void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        var about = new AboutWindow { Owner = this };
        about.ShowDialog();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
