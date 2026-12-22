using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Views;

public partial class AboutWindow : Window
{
    private readonly CancellationTokenSource _cts = new();
    private string? _releaseUrl;

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version v{UpdateCheckService.CurrentVersion}";
        RuntimeText.Text = UpdateCheckService.RuntimeSummary;
        OsText.Text = UpdateCheckService.OsSummary;
        Closed += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            _cts.Cancel();
            _cts.Dispose();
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

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        CancellationToken token;
        try
        {
            token = _cts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        CheckUpdatesButton.IsEnabled = false;
        OpenReleaseButton.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = "Checking GitHub Releases…";
        UpdateStatusText.SetResourceReference(ForegroundProperty, "TextSecondary");

        try
        {
            var result = await UpdateCheckService.CheckForUpdatesAsync(cancellationToken: token);
            if (token.IsCancellationRequested) return;

            UpdateStatusText.Text = result.Message;
            string brushKey = result.Status switch
            {
                UpdateCheckStatus.UpdateAvailable => "Accent",
                UpdateCheckStatus.UpToDate => "Positive",
                _ => "Caution",
            };
            UpdateStatusText.SetResourceReference(ForegroundProperty, brushKey);

            if (result.Status == UpdateCheckStatus.UpdateAvailable && !string.IsNullOrWhiteSpace(result.ReleaseUrl))
            {
                _releaseUrl = result.ReleaseUrl;
                OpenReleaseButton.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException)
        {
            // Window closed while checking.
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            UpdateStatusText.Text = $"Update check failed: {ex.Message}";
            UpdateStatusText.SetResourceReference(ForegroundProperty, "Caution");
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                CheckUpdatesButton.IsEnabled = true;
            }
        }
    }

    private void OpenReleaseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_releaseUrl)) OpenUrl(_releaseUrl);
    }

    private void OpenRepoButton_Click(object sender, RoutedEventArgs e) =>
        OpenUrl(UpdateCheckService.RepositoryUrl);

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch errors.
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
