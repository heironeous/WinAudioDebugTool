using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Views;

/// <summary>
/// Renders a log-frequency (50 Hz to Nyquist) dB spectrum curve with 4 / 8 / 16 kHz codec markers and detected
/// cutoff line, styled identically to <see cref="LevelGraph"/> and following <see cref="ThemeManager"/> theme changes.
/// Used both for recorded take bandwidth analysis and the live spectrum view.
/// </summary>
public sealed class SpectrumView : FrameworkElement
{
    public static readonly DependencyProperty ResultProperty = DependencyProperty.Register(
        nameof(Result), typeof(BandwidthResult), typeof(SpectrumView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public BandwidthResult? Result
    {
        get => (BandwidthResult?)GetValue(ResultProperty);
        set => SetValue(ResultProperty, value);
    }

    private const double MinHz = 50.0;
    private const double MinDb = -90.0;
    private const double MaxDb = 0.0;
    private static readonly double[] MarkerFrequencies = [100, 1000, 4000, 8000, 16000];

    public SpectrumView()
    {
        ClipToBounds = true;
        Loaded += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            ThemeManager.ThemeChanged += OnThemeChanged;
        };
        Unloaded += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        var plate = BrushOf("GraphPlate", Brushes.Black);
        var gridBrush = BrushOf("Separator", Brushes.DimGray);
        var textBrush = BrushOf("TextTertiary", Brushes.Gray);
        var accent = BrushOf("Accent", Brushes.DeepSkyBlue);
        var accentSoft = BrushOf("AccentSoft", Brushes.SteelBlue);
        var caution = BrushOf("Caution", Brushes.Goldenrod);

        dc.DrawRectangle(plate, null, new Rect(0, 0, w, h));

        var res = Result;
        double maxHz = res is { NyquistHz: > MinHz } ? res.NyquistHz : 24000.0;
        double logMin = Math.Log10(MinHz);
        double logMax = Math.Log10(maxHz);
        double padLeft = 6;
        double padRight = 6;
        double padTop = 6;
        double padBottom = 16;
        double plotW = Math.Max(1, w - padLeft - padRight);
        double plotH = Math.Max(1, h - padTop - padBottom);

        double XForHz(double hz)
        {
            double clamped = Math.Clamp(hz, MinHz, maxHz);
            double norm = (Math.Log10(clamped) - logMin) / Math.Max(1e-6, logMax - logMin);
            return padLeft + norm * plotW;
        }

        double YForDb(double db)
        {
            double clamped = Math.Clamp(db, MinDb, MaxDb);
            double norm = (clamped - MinDb) / (MaxDb - MinDb);
            return padTop + (1.0 - norm) * plotH;
        }

        // Frequency grid lines and labels (100 Hz, 1 k, 4 k, 8 k, 16 k).
        var gridPen = new Pen(gridBrush, 1);
        gridPen.Freeze();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface("Segoe UI");

        foreach (double hz in MarkerFrequencies)
        {
            if (hz > maxHz * 0.98) continue;
            double x = Math.Round(XForHz(hz)) + 0.5;
            dc.DrawLine(gridPen, new Point(x, padTop), new Point(x, padTop + plotH));
            string lbl = hz >= 1000 ? $"{hz / 1000:0}k" : $"{hz:0}";
            var ft = new FormattedText(lbl, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, 9.5, textBrush, dpi);
            dc.DrawText(ft, new Point(Math.Clamp(x - ft.Width / 2, 2, w - ft.Width - 2), padTop + plotH + 2));
        }

        // Horizontal dB lines (-30, -60).
        foreach (double db in new[] { -30.0, -60.0 })
        {
            double y = Math.Round(YForDb(db)) + 0.5;
            dc.DrawLine(gridPen, new Point(padLeft, y), new Point(padLeft + plotW, y));
        }

        if (res is null || res.Bands.Count < 2)
        {
            var hint = new FormattedText(res?.BadgeText ?? "No spectrum yet", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 10.5, textBrush, dpi);
            dc.DrawText(hint, new Point((w - hint.Width) / 2, (plotH - hint.Height) / 2 + padTop));
            return;
        }

        // Build filled area + stroke curve.
        var fillGeo = new StreamGeometry();
        var lineGeo = new StreamGeometry();
        using (var fg = fillGeo.Open())
        using (var lg = lineGeo.Open())
        {
            double firstX = XForHz(res.Bands[0].CenterHz);
            double firstY = YForDb(res.Bands[0].LevelDb);
            double baseY = padTop + plotH;

            fg.BeginFigure(new Point(firstX, baseY), isFilled: true, isClosed: true);
            fg.LineTo(new Point(firstX, firstY), isStroked: false, isSmoothJoin: false);
            lg.BeginFigure(new Point(firstX, firstY), isFilled: false, isClosed: false);

            for (int i = 1; i < res.Bands.Count; i++)
            {
                var pt = new Point(XForHz(res.Bands[i].CenterHz), YForDb(res.Bands[i].LevelDb));
                fg.LineTo(pt, isStroked: false, isSmoothJoin: true);
                lg.LineTo(pt, isStroked: true, isSmoothJoin: true);
            }

            double lastX = XForHz(res.Bands[^1].CenterHz);
            fg.LineTo(new Point(lastX, baseY), isStroked: false, isSmoothJoin: false);
        }
        fillGeo.Freeze();
        lineGeo.Freeze();

        dc.DrawGeometry(accentSoft, null, fillGeo);
        var curvePen = new Pen(accent, 1.5);
        curvePen.Freeze();
        dc.DrawGeometry(null, curvePen, lineGeo);

        // Cutoff vertical dashed marker.
        if (res.CutoffHz > MinHz && res.Classification != BandwidthClass.InsufficientSignal)
        {
            double cx = Math.Round(XForHz(res.CutoffHz)) + 0.5;
            var cutoffPen = new Pen(caution, 1.25) { DashStyle = DashStyles.Dash };
            cutoffPen.Freeze();
            dc.DrawLine(cutoffPen, new Point(cx, padTop), new Point(cx, padTop + plotH));
        }

        // Top-right badge readout.
        var badgeFt = new FormattedText(res.BadgeText, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, typeface, 10, accent, dpi);
        dc.DrawText(badgeFt, new Point(Math.Max(padLeft, w - padRight - badgeFt.Width - 2), padTop));
    }

    private Brush BrushOf(string key, Brush fallback) =>
        TryFindResource(key) as Brush ?? fallback;
}
