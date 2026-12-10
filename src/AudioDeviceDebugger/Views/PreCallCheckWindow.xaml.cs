using System.Windows;
using System.Windows.Media;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Views;

/// <summary>One-button meeting readiness checklist ("Am I ready for this meeting?").</summary>
public partial class PreCallCheckWindow : Window
{
    private readonly MainViewModel _viewModel;
    private CancellationTokenSource? _cts;
    private PreCallCheckReport? _lastReport;

    public PreCallCheckWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        Loaded += (_, _) => _ = RunCheckAsync();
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
        _cts?.Cancel();
        _cts?.Dispose();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ApplyTitleBar();
        if (_lastReport is not null) ApplyVerdictBorder(_lastReport.Overall);
    }

    private void ApplyTitleBar()
    {
        if (TryFindResource("SurfaceBase") is SolidColorBrush background)
        {
            WindowTheme.ApplyTitleBar(this, background.Color, dark: ThemeManager.Current == AppTheme.Dark,
                systemColors: ThemeManager.Current == AppTheme.HighContrast);
        }
    }

    private async Task RunCheckAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        RunAgainButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
        ChecklistItems.ItemsSource = null;
        SpectrumHost.Visibility = Visibility.Collapsed;
        HeadlineText.Text = "Running pre-call check…";
        VerdictCard.BorderBrush = (Brush)FindResource("BorderSubtle");
        DevicesText.Text = "";

        var progress = new Progress<string>(msg => ProgressText.Text = msg);
        try
        {
            var report = await _viewModel.RunPreCallCheckAsync(progress, token);
            if (token.IsCancellationRequested) return;

            _lastReport = report;
            HeadlineText.Text = report.Headline;
            ProgressText.Text = "Check complete.";
            DevicesText.Text = $"Speaker: {report.SpeakerName}   ·   Mic: {report.MicName}";
            ChecklistItems.ItemsSource = report.Items;
            ApplyVerdictBorder(report.Overall);

            if (report.Bandwidth is { Bands.Count: > 1 } bw)
            {
                CheckSpectrumView.Result = bw;
                SpectrumHost.Visibility = Visibility.Visible;
            }
            CopyButton.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
            // Window closed or restarted.
        }
        catch (Exception ex)
        {
            HeadlineText.Text = "Pre-call check failed";
            ProgressText.Text = ex.Message;
            ApplyVerdictBorder(PreCallSeverity.Fail);
        }
        finally
        {
            RunAgainButton.IsEnabled = true;
        }
    }

    private void ApplyVerdictBorder(PreCallSeverity overall)
    {
        string key = overall switch
        {
            PreCallSeverity.Pass => "Positive",
            PreCallSeverity.Warn => "Caution",
            _ => "Negative",
        };
        if (TryFindResource(key) is Brush b) VerdictCard.BorderBrush = b;
    }

    private void RunAgainButton_Click(object sender, RoutedEventArgs e) => _ = RunCheckAsync();

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastReport is null) return;
        try
        {
            Clipboard.SetText(_lastReport.ToText());
            _viewModel.ShowStatus("Copied pre-call check summary to the clipboard.");
        }
        catch (Exception ex)
        {
            _viewModel.ShowStatus($"Couldn't copy pre-call check summary: {ex.Message}");
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
