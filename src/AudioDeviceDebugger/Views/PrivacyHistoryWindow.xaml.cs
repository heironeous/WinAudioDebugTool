using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Views;

public partial class PrivacyHistoryWindow : Window
{
    private readonly Action<string>? _statusCallback;
    private IReadOnlyList<PrivacyAccessEntry> _allEntries = Array.Empty<PrivacyAccessEntry>();
    private IReadOnlyList<PrivacyAccessEntry> _shownEntries = Array.Empty<PrivacyAccessEntry>();

    public PrivacyHistoryWindow(Action<string>? statusCallback = null)
    {
        InitializeComponent();
        _statusCallback = statusCallback;
        Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
        Loaded += (_, _) => LoadEntries();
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

    private void LoadEntries()
    {
        _allEntries = PrivacyAccessHistoryService.ReadAll();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (HistoryGrid is null) return;

        bool showMic = ShowMicrophoneBox.IsChecked == true;
        bool showCam = ShowCameraBox.IsChecked == true;
        bool activeOnly = ActiveOnlyBox.IsChecked == true;
        _shownEntries = PrivacyAccessHistoryService.Filter(_allEntries, showMic, showCam, activeOnly, SearchBox.Text);
        HistoryGrid.ItemsSource = _shownEntries;
        EmptyStateText.Visibility = _shownEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        int activeCount = _allEntries.Count(e => e.IsCurrentlyActive);
        int micCount = _allEntries.Count(e => e.Resource == PrivacyResource.Microphone);
        int camCount = _allEntries.Count(e => e.Resource == PrivacyResource.Camera);
        SummaryText.Text = _shownEntries.Count == _allEntries.Count
            ? $"{_allEntries.Count} app record(s) ({micCount} mic, {camCount} camera) · {activeCount} active now"
            : $"Showing {_shownEntries.Count} of {_allEntries.Count} record(s) · {activeCount} active now";
    }

    private void FilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => LoadEntries();

    private void MicPrivacySettingsButton_Click(object sender, RoutedEventArgs e) =>
        TryOpenSettings(WindowsSettingTarget.MicrophonePrivacy);

    private void CameraPrivacySettingsButton_Click(object sender, RoutedEventArgs e) =>
        TryOpenSettings(WindowsSettingTarget.CameraPrivacy);

    private void TryOpenSettings(WindowsSettingTarget target)
    {
        try
        {
            WindowsSettingsLauncher.Open(target);
        }
        catch (Exception ex)
        {
            _statusCallback?.Invoke($"Couldn't open Windows privacy settings: {ex.Message}");
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_shownEntries.Count == 0) return;
        try
        {
            Clipboard.SetText(PrivacyAccessHistoryService.FormatAsText(_shownEntries));
            _statusCallback?.Invoke($"Copied {_shownEntries.Count} privacy history record(s) to clipboard.");
        }
        catch (Exception ex)
        {
            _statusCallback?.Invoke($"Couldn't copy privacy history: {ex.Message}");
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
