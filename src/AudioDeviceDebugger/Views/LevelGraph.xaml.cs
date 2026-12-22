using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Views;

/// <summary>
/// A rolling time-series level meter on a selectable dB scale (−60…0 or −90…0 dBFS, see <see cref="LevelScale"/>):
/// call <see cref="AddSample"/> on the UI thread with each linear IAudioMeterInformation peak. Draws labelled dB
/// gridlines, the trace coloured by level (green, yellow from −12 dB, red from −3 dB), a peak-hold line, persistent
/// CLIP badge (≥ −0.5 dBFS), Pause/Freeze toggle, hover crosshair readout, and subtle event tick markers synced with
/// the timeline.
/// </summary>
public partial class LevelGraph : UserControl
{
    private const int MaxSamples = 150;
    private const double CautionDb = -12;
    private const double DangerDb = -3;
    private static readonly double[] Gridlines60Db = { -12, -24, -36, -48 };
    private static readonly double[] Gridlines90Db = { -12, -24, -36, -48, -60, -72, -84 };

    // Samples arrive every 100 ms (the level meter's polling interval).
    private const double SampleIntervalSeconds = 0.1;
    private static readonly Duration SampleInterval = TimeSpan.FromMilliseconds(100);
    private const int PeakHoldSamples = 15;         // 1.5 s
    private const double PeakFallDbPerSample = 2.0; // 2 dB per sample = 20 dB/s

    private readonly record struct SamplePoint(double Peak, DateTimeOffset Timestamp);
    private readonly record struct EventMarker(DateTimeOffset Timestamp, string Label, AudioEventKind Kind);

    // Circular buffer of raw linear peaks so toggling −60/−90 dB rescales existing history without loss.
    private readonly List<SamplePoint> _samples = new(MaxSamples + 1);
    private readonly List<EventMarker> _markers = new();
    private double _peakHoldDb = double.NegativeInfinity;
    private int _samplesSincePeak;
    private double _floorDb = LevelScale.FloorDb;
    private bool _hasClipped;
    private bool _isPaused;
    private double? _hoverX;

    public LevelGraph()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Repaint();
        // The gridlines and the trace's brushes are built from palette colours: rebuild them when the theme changes.
        Loaded += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            ThemeManager.ThemeChanged += OnThemeChanged;
        };
        Unloaded += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
    }

    /// <summary>Current floor in dBFS (−60 or −90).</summary>
    public double FloorDb
    {
        get => _floorDb;
        set
        {
            double normalized = value <= -75 ? LevelScale.QuietFloorDb : LevelScale.FloorDb;
            if (Math.Abs(_floorDb - normalized) < 0.1) return;
            _floorDb = normalized;
            FloorButton.Content = $"{_floorDb:0} dB";
            Repaint();
            UpdateHover();
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused == value) return;
            _isPaused = value;
            PauseButton.Content = _isPaused ? "Frozen" : "Pause";
            PauseButton.Foreground = (Brush)FindResource(_isPaused ? "Accent" : "TextSecondary");
            PauseButton.BorderBrush = (Brush)FindResource(_isPaused ? "Accent" : "BorderSubtle");
            if (_isPaused)
            {
                Scroll.BeginAnimation(TranslateTransform.XProperty, null);
                Scroll.X = 0;
            }
        }
    }

    private static readonly DoubleCollection MarkerDashArray = CreateFrozenDashArray();

    private readonly List<(Line Line, Rectangle Tick)> _markerPool = new();
    private readonly Dictionary<string, (Brush LineBrush, Brush TickBrush)> _markerBrushCache = new();

    private static DoubleCollection CreateFrozenDashArray()
    {
        var dashes = new DoubleCollection { 2, 3 };
        dashes.Freeze();
        return dashes;
    }

    private (Brush LineBrush, Brush TickBrush) GetMarkerBrushes(string colorKey)
    {
        if (_markerBrushCache.TryGetValue(colorKey, out var cached)) return cached;
        var c = ThemeColor(colorKey);
        var lineBrush = new SolidColorBrush(Color.FromArgb(0x70, c.R, c.G, c.B));
        lineBrush.Freeze();
        var tickBrush = new SolidColorBrush(Color.FromArgb(0xC8, c.R, c.G, c.B));
        tickBrush.Freeze();
        var pair = ((Brush)lineBrush, (Brush)tickBrush);
        _markerBrushCache[colorKey] = pair;
        return pair;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _markerBrushCache.Clear();
        PauseButton.Foreground = (Brush)FindResource(_isPaused ? "Accent" : "TextSecondary");
        PauseButton.BorderBrush = (Brush)FindResource(_isPaused ? "Accent" : "BorderSubtle");
        if (_samples.Count > 0)
        {
            LevelReadout.Foreground = ZoneBrush(LevelScale.ToMeter(_samples[^1].Peak, _floorDb));
        }
        else
        {
            LevelReadout.Foreground = (Brush)FindResource("Positive");
        }
        Repaint();
    }

    private void Repaint()
    {
        DrawBackground();
        GraphLine.Stroke = LevelBrush(top: 0xFF, bottom: 0xFF);
        GraphFill.Fill = LevelBrush(top: 0x60, bottom: 0x14);
        Redraw();
    }

    /// <param name="peak">Linear peak amplitude, 0–1, as reported by Windows.</param>
    public void AddSample(double peak)
    {
        if (_isPaused) return;

        var now = DateTimeOffset.Now;
        _samples.Add(new SamplePoint(peak, now));
        if (_samples.Count > MaxSamples)
        {
            _samples.RemoveAt(0);
        }

        double db = LevelScale.ToDb(peak);
        if (db >= _peakHoldDb)
        {
            _peakHoldDb = db;
            _samplesSincePeak = 0;
        }
        else if (++_samplesSincePeak > PeakHoldSamples)
        {
            _peakHoldDb = Math.Max(db, _peakHoldDb - PeakFallDbPerSample);
            if (_peakHoldDb < LevelScale.QuietFloorDb - 10) _peakHoldDb = double.NegativeInfinity;
        }

        if (!_hasClipped && LevelScale.IsClipping(peak))
        {
            _hasClipped = true;
            ClipBadge.Visibility = Visibility.Visible;
        }

        double level = LevelScale.ToMeter(peak, _floorDb);
        LevelReadout.Text = LevelScale.Format(peak, _floorDb);
        LevelReadout.Foreground = ZoneBrush(level);

        PruneOldMarkers(now);
        Redraw();
        ScrollIn();
        if (_hoverX is not null) UpdateHover();
    }

    /// <summary>Records a subtle vertical tick marker synced with the EventLog timeline.</summary>
    public void AddEventMarker(DateTimeOffset timestamp, string label, AudioEventKind kind)
    {
        if (_isPaused) return;
        _markers.Add(new EventMarker(timestamp, label, kind));
        if (_markers.Count > 64) _markers.RemoveAt(0);
        DrawEventMarkers();
    }

    public void Clear()
    {
        _samples.Clear();
        _markers.Clear();
        _peakHoldDb = double.NegativeInfinity;
        _samplesSincePeak = 0;
        _hasClipped = false;
        IsPaused = false;
        ClipBadge.Visibility = Visibility.Collapsed;
        GraphLine.Data = null;
        GraphFill.Data = null;
        HideAllMarkerVisuals();
        LevelReadout.Text = "";
        Scroll.BeginAnimation(TranslateTransform.XProperty, null);
        Scroll.X = 0;
        HideHover();
        UpdatePeak();
    }

    private void ClipBadge_Click(object sender, RoutedEventArgs e)
    {
        _hasClipped = false;
        ClipBadge.Visibility = Visibility.Collapsed;
    }

    private void FloorButton_Click(object sender, RoutedEventArgs e)
    {
        FloorDb = Math.Abs(_floorDb - LevelScale.FloorDb) < 0.1 ? LevelScale.QuietFloorDb : LevelScale.FloorDb;
        if (_samples.Count > 0)
        {
            double lastPeak = _samples[^1].Peak;
            LevelReadout.Text = LevelScale.Format(lastPeak, _floorDb);
            LevelReadout.Foreground = ZoneBrush(LevelScale.ToMeter(lastPeak, _floorDb));
        }
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e) => IsPaused = !IsPaused;

    private void PlotGrid_MouseMove(object sender, MouseEventArgs e)
    {
        _hoverX = e.GetPosition(PlotGrid).X;
        UpdateHover();
    }

    private void PlotGrid_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverX = null;
        HideHover();
    }

    private void HideHover()
    {
        CrosshairLine.Visibility = Visibility.Collapsed;
        CrosshairDot.Visibility = Visibility.Collapsed;
        HoverPlate.Visibility = Visibility.Collapsed;
    }

    private void UpdateHover()
    {
        if (_hoverX is not { } mx || ActualWidth <= 0 || ActualHeight <= 0 || _samples.Count == 0)
        {
            HideHover();
            return;
        }

        int index = LevelGraphMath.SampleIndexAtX(mx, ActualWidth, MaxSamples, _samples.Count);
        if (index < 0 || index >= _samples.Count)
        {
            HideHover();
            return;
        }

        var sample = _samples[index];
        var newest = _samples[^1].Timestamp;
        double stepX = StepX;
        int startIndex = MaxSamples - _samples.Count;
        double x = (startIndex + index) * stepX;
        double level = LevelScale.ToMeter(sample.Peak, _floorDb);
        double y = ActualHeight - level * ActualHeight;

        CrosshairLine.X1 = CrosshairLine.X2 = x;
        CrosshairLine.Y1 = 0;
        CrosshairLine.Y2 = ActualHeight;
        CrosshairLine.Visibility = Visibility.Visible;

        Canvas.SetLeft(CrosshairDot, x - CrosshairDot.Width / 2);
        Canvas.SetTop(CrosshairDot, y - CrosshairDot.Height / 2);
        CrosshairDot.Fill = ZoneBrush(level);
        CrosshairDot.Visibility = Visibility.Visible;

        string? nearbyEvent = FindNearbyEventLabel(x, newest);
        HoverReadout.Text = LevelGraphMath.FormatHoverReadout(sample.Peak, _floorDb, newest - sample.Timestamp, nearbyEvent);
        HoverPlate.Visibility = Visibility.Visible;
    }

    private string? FindNearbyEventLabel(double x, DateTimeOffset newest)
    {
        string? bestLabel = null;
        double bestDist = 10.0; // within 10 px
        foreach (var m in _markers)
        {
            double? mx = LevelGraphMath.EventMarkerX(m.Timestamp, newest, ActualWidth, MaxSamples, SampleIntervalSeconds);
            if (mx is null) continue;
            double dist = Math.Abs(mx.Value - x);
            if (dist <= bestDist)
            {
                bestDist = dist;
                bestLabel = m.Label;
            }
        }
        return bestLabel;
    }

    private void PruneOldMarkers(DateTimeOffset newest)
    {
        if (_markers.Count == 0) return;
        double windowSeconds = (MaxSamples - 1) * SampleIntervalSeconds + 1.0;
        var cutoff = newest - TimeSpan.FromSeconds(windowSeconds);
        _markers.RemoveAll(m => m.Timestamp < cutoff);
    }

    private Color ThemeColor(string key) => ((SolidColorBrush)FindResource(key)).Color;

    private Brush ZoneBrush(double level) => (Brush)FindResource(
        level >= LevelScale.DbToMeter(DangerDb, _floorDb) ? "Negative"
        : level >= LevelScale.DbToMeter(CautionDb, _floorDb) ? "Caution"
        : "Positive");

    /// <summary>A vertical brush fixed to the dB scale, so each part of the trace has its level's colour whatever the
    /// trace's own height; opacity goes from <paramref name="bottom"/> at the floor to <paramref name="top"/> at 0 dB.</summary>
    private LinearGradientBrush LevelBrush(byte top, byte bottom)
    {
        double caution = LevelScale.DbToMeter(CautionDb, _floorDb);
        double danger = LevelScale.DbToMeter(DangerDb, _floorDb);
        Color At(string key, double level)
        {
            var color = ThemeColor(key);
            color.A = (byte)(bottom + (top - bottom) * level);
            return color;
        }

        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, ActualHeight),
            EndPoint = new Point(0, 0),
            GradientStops =
            {
                new GradientStop(At("Positive", 0), 0),
                new GradientStop(At("Positive", caution), caution),
                new GradientStop(At("Caution", caution), caution),
                new GradientStop(At("Caution", danger), danger),
                new GradientStop(At("Negative", danger), danger),
                new GradientStop(At("Negative", 1), 1),
            },
        };
        brush.Freeze();
        return brush;
    }

    private void DrawBackground()
    {
        GridCanvas.Children.Clear();
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        AddZone("Negative", 0, DangerDb);
        AddZone("Caution", DangerDb, CautionDb);

        var gridBrush = (Brush)FindResource("BorderSubtle");
        var labelBrush = (Brush)FindResource("TextTertiary");
        var labelSize = (double)FindResource("FontCaption");
        var gridlines = Math.Abs(_floorDb - LevelScale.QuietFloorDb) < 0.1 ? Gridlines90Db : Gridlines60Db;

        // In a low graph the labels would overlap: then only every other one is shown, or none.
        double spacing = (LevelScale.DbToMeter(gridlines[0], _floorDb) - LevelScale.DbToMeter(gridlines[1], _floorDb)) * ActualHeight;
        int labelEvery = spacing >= 18 ? 1 : spacing >= 9 ? 2 : 0;

        for (int i = 0; i < gridlines.Length; i++)
        {
            double y = ActualHeight - LevelScale.DbToMeter(gridlines[i], _floorDb) * ActualHeight;
            GridCanvas.Children.Add(new Line
            {
                X1 = 0, X2 = ActualWidth, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 4 },
            });
            if (labelEvery == 0 || i % labelEvery != 0) continue;

            var label = new TextBlock { Text = $"{gridlines[i]:0} dB", FontSize = labelSize, Foreground = labelBrush };
            Canvas.SetLeft(label, 6);
            Canvas.SetTop(label, y - 16);
            GridCanvas.Children.Add(label);
        }
    }

    /// <summary>A faint tint behind a level range.</summary>
    private void AddZone(string colorKey, double topDb, double bottomDb)
    {
        var color = ThemeColor(colorKey);
        color.A = 0x10;
        double y = (1 - LevelScale.DbToMeter(topDb, _floorDb)) * ActualHeight;
        var zone = new Rectangle
        {
            Width = ActualWidth,
            Height = Math.Max(0, (1 - LevelScale.DbToMeter(bottomDb, _floorDb)) * ActualHeight - y),
            Fill = new SolidColorBrush(color),
        };
        Canvas.SetTop(zone, y);
        GridCanvas.Children.Add(zone);
    }

    private double StepX => ActualWidth / Math.Max(1, MaxSamples - 1);

    private void Redraw()
    {
        UpdatePeak();
        if (ActualWidth <= 0 || ActualHeight <= 0 || _samples.Count == 0)
        {
            GraphLine.Data = null;
            GraphFill.Data = null;
            HideAllMarkerVisuals();
            return;
        }

        double stepX = StepX;
        double height = ActualHeight;
        int count = _samples.Count;
        int startIndex = MaxSamples - count;

        // Use frozen StreamGeometry instead of allocating two PointCollections every 100 ms.
        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        using (var lineCtx = lineGeo.Open())
        using (var fillCtx = fillGeo.Open())
        {
            double firstX = startIndex * stepX;
            double firstY = height - LevelScale.ToMeter(_samples[0].Peak, _floorDb) * height;
            lineCtx.BeginFigure(new Point(firstX, firstY), isFilled: false, isClosed: false);
            fillCtx.BeginFigure(new Point(firstX, height), isFilled: true, isClosed: true);
            fillCtx.LineTo(new Point(firstX, firstY), isStroked: false, isSmoothJoin: false);

            double lastX = firstX;
            for (int i = 1; i < count; i++)
            {
                double x = (startIndex + i) * stepX;
                double y = height - LevelScale.ToMeter(_samples[i].Peak, _floorDb) * height;
                var pt = new Point(x, y);
                lineCtx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                fillCtx.LineTo(pt, isStroked: false, isSmoothJoin: false);
                lastX = x;
            }
            fillCtx.LineTo(new Point(lastX, height), isStroked: false, isSmoothJoin: false);
        }
        lineGeo.Freeze();
        fillGeo.Freeze();

        GraphLine.Data = lineGeo;
        GraphFill.Data = fillGeo;

        DrawEventMarkers();
    }

    private void HideAllMarkerVisuals()
    {
        foreach (var (line, tick) in _markerPool)
        {
            line.Visibility = Visibility.Collapsed;
            tick.Visibility = Visibility.Collapsed;
        }
    }

    private void DrawEventMarkers()
    {
        if (_markers.Count == 0 || _samples.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0)
        {
            HideAllMarkerVisuals();
            return;
        }

        var newest = _samples[^1].Timestamp;
        int used = 0;
        foreach (var marker in _markers)
        {
            double? x = LevelGraphMath.EventMarkerX(marker.Timestamp, newest, ActualWidth, MaxSamples, SampleIntervalSeconds);
            if (x is null) continue;

            string colorKey = marker.Kind switch
            {
                AudioEventKind.Error => "Negative",
                AudioEventKind.Glitch or AudioEventKind.DeviceRemoved => "Caution",
                _ => "Accent",
            };
            var (lineBrush, tickBrush) = GetMarkerBrushes(colorKey);

            if (used >= _markerPool.Count)
            {
                var newLine = new Line { StrokeThickness = 1, StrokeDashArray = MarkerDashArray };
                var newTick = new Rectangle { Width = 4, Height = 4 };
                MarkerCanvas.Children.Add(newLine);
                MarkerCanvas.Children.Add(newTick);
                _markerPool.Add((newLine, newTick));
            }

            var (line, tick) = _markerPool[used++];
            line.X1 = line.X2 = x.Value;
            line.Y1 = 0;
            line.Y2 = ActualHeight;
            line.Stroke = lineBrush;
            line.Visibility = Visibility.Visible;

            tick.Fill = tickBrush;
            Canvas.SetLeft(tick, x.Value - 2);
            Canvas.SetTop(tick, 0);
            tick.Visibility = Visibility.Visible;
        }

        for (int i = used; i < _markerPool.Count; i++)
        {
            _markerPool[i].Line.Visibility = Visibility.Collapsed;
            _markerPool[i].Tick.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Slides the trace in by the one step it just moved, so it scrolls instead of jumping at each sample.</summary>
    private void ScrollIn()
    {
        if (!SystemParameters.ClientAreaAnimation || _isPaused) return;
        Scroll.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(StepX, 0, SampleInterval));
    }

    private void UpdatePeak()
    {
        double peakLevel = LevelScale.DbToMeter(_peakHoldDb, _floorDb);
        bool shown = peakLevel > 0 && _samples.Count > 0 && !double.IsNegativeInfinity(_peakHoldDb);
        PeakLine.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        PeakReadout.Text = shown ? $"peak {_peakHoldDb:0.0}" : "";
        if (!shown) return;

        double y = ActualHeight - peakLevel * ActualHeight;
        PeakLine.X1 = 0;
        PeakLine.X2 = ActualWidth;
        PeakLine.Y1 = PeakLine.Y2 = y;
        PeakLine.Stroke = ZoneBrush(peakLevel);
    }
}
