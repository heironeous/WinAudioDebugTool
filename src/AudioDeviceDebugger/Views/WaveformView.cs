using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Views;

/// <summary>
/// Compact waveform display for a recorded take: shows min/max peak envelope, RMS envelope, shaded silence gaps,
/// red clipping spike markers, amber WASAPI discontinuity lines, and a compact noise-floor/clip/glitch caption.
/// </summary>
public sealed class WaveformView : FrameworkElement
{
    public static readonly DependencyProperty SummaryProperty = DependencyProperty.Register(
        nameof(Summary), typeof(WaveformSummary), typeof(WaveformView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public WaveformSummary? Summary
    {
        get => (WaveformSummary?)GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public WaveformView()
    {
        Loaded += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            ThemeManager.ThemeChanged += OnThemeChanged;
        };
        Unloaded += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
        SnapsToDevicePixels = true;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        var bg = BrushOr("SurfaceRaised", Brushes.Black);
        var border = BrushOr("BorderSubtle", Brushes.Gray);
        var accent = BrushOr("Accent", Brushes.DodgerBlue);
        var negative = BrushOr("Negative", Brushes.Red);
        var caution = BrushOr("Caution", Brushes.Orange);
        var textTertiary = BrushOr("TextTertiary", Brushes.Gray);

        dc.DrawRoundedRectangle(bg, new Pen(border, 1), new Rect(0.5, 0.5, w - 1, h - 1), 3, 3);

        var summary = Summary;
        if (summary is null || summary.Buckets.Count == 0) return;

        double midY = h * 0.5;
        double halfH = (h - 6) * 0.5;

        // Subtle silence gap shading.
        var silenceBrush = new SolidColorBrush(Color.FromArgb(28, 128, 128, 128));
        silenceBrush.Freeze();
        foreach (var gap in summary.SilenceGaps)
        {
            double x0 = 2 + gap.StartFraction * (w - 4);
            double x1 = 2 + gap.EndFraction * (w - 4);
            dc.DrawRectangle(silenceBrush, null, new Rect(x0, 2, Math.Max(1, x1 - x0), h - 4));
        }

        // Center zero line.
        var centerPen = new Pen(border, 1);
        centerPen.Freeze();
        dc.DrawLine(centerPen, new Point(2, midY), new Point(w - 2, midY));

        // Waveform min/max peak bars + RMS core.
        int n = summary.Buckets.Count;
        double stepX = (w - 4) / n;
        var peakPen = new Pen(accent, Math.Max(1.0, stepX * 0.85));
        peakPen.Freeze();
        var clipPen = new Pen(negative, Math.Max(1.2, stepX));
        clipPen.Freeze();

        for (int i = 0; i < n; i++)
        {
            var b = summary.Buckets[i];
            double x = 2 + (i + 0.5) * stepX;
            double yTop = midY - Math.Clamp(b.Max, 0f, 1f) * halfH;
            double yBot = midY - Math.Clamp(b.Min, -1f, 0f) * halfH;
            if (yBot - yTop < 1.0)
            {
                yTop = midY - 0.5;
                yBot = midY + 0.5;
            }
            dc.DrawLine(b.HasClip ? clipPen : peakPen, new Point(x, yTop), new Point(x, yBot));
        }

        // WASAPI discontinuity markers (dashed amber vertical lines).
        if (summary.DiscontinuityFractions.Count > 0)
        {
            var glitchPen = new Pen(caution, 1.5) { DashStyle = DashStyles.Dash };
            glitchPen.Freeze();
            foreach (double frac in summary.DiscontinuityFractions)
            {
                double x = 2 + frac * (w - 4);
                dc.DrawLine(glitchPen, new Point(x, 2), new Point(x, h - 2));
            }
        }

        // Compact caption at top-left.
        var ft = new FormattedText(
            summary.Caption,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            10,
            textTertiary,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point(5, 2));
    }

    private Brush BrushOr(string key, Brush fallback) =>
        TryFindResource(key) as Brush ?? fallback;
}
