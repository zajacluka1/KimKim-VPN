using System.Windows;
using System.Windows.Media;
using VpnClient.App.ViewModels;

namespace VpnClient.App.Controls;

/// <summary>Живой мини-график скорости: сглаженная линия с заливкой и маркером последнего значения.</summary>
public sealed class TrafficChart : FrameworkElement
{
    public enum Series
    {
        Download = 0,
        Upload = 1,
    }

    private const double TopPadding = 5;
    private const double MarkerRadius = 3.5;

    public static readonly DependencyProperty HistoryProperty = DependencyProperty.Register(
        nameof(History), typeof(TrafficHistory), typeof(TrafficChart),
        new FrameworkPropertyMetadata(null, OnHistoryChanged));

    public static readonly DependencyProperty ChartSeriesProperty = DependencyProperty.Register(
        nameof(ChartSeries), typeof(Series), typeof(TrafficChart),
        new FrameworkPropertyMetadata(Series.Download, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(TrafficChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(TrafficChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaselineBrushProperty = DependencyProperty.Register(
        nameof(BaselineBrush), typeof(Brush), typeof(TrafficChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly double?[] _download = new double?[TrafficHistory.Capacity];
    private readonly double?[] _upload = new double?[TrafficHistory.Capacity];
    private readonly List<Point> _points = [];
    private TrafficHistory? _subscribed;

    public TrafficHistory? History
    {
        get => (TrafficHistory?)GetValue(HistoryProperty);
        set => SetValue(HistoryProperty, value);
    }

    public Series ChartSeries
    {
        get => (Series)GetValue(ChartSeriesProperty);
        set => SetValue(ChartSeriesProperty, value);
    }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public Brush? BaselineBrush
    {
        get => (Brush?)GetValue(BaselineBrushProperty);
        set => SetValue(BaselineBrushProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var baseline = height - MarkerRadius;
        var samples = ChartSeries == Series.Download ? _download : _upload;
        var count = History?.Count ?? 0;
        if (count < 2)
        {
            if (BaselineBrush is { } idleBrush)
            {
                drawingContext.DrawLine(
                    new Pen(idleBrush, 1) { DashStyle = DashStyles.Dash },
                    new Point(0, baseline), new Point(width, baseline));
            }

            return;
        }

        // Y — доля от максимума окна; NaN — разрыв линии (значение не измерено).
        var plotHeight = height - TopPadding - MarkerRadius;
        var max = 1.0;
        for (var i = 0; i < count; i++)
        {
            if (samples[i] is { } value && value > max)
            {
                max = value;
            }
        }

        var step = width / (TrafficHistory.Capacity - 1);
        _points.Clear();
        for (var i = 0; i < count; i++)
        {
            _points.Add(samples[i] is { } value
                ? new Point(i * step, baseline - value / max * plotHeight)
                : new Point(i * step, double.NaN));
        }

        var lastRunStart = _points.FindLastIndex(p => double.IsNaN(p.Y)) + 1;
        if (Stroke is { } stroke)
        {
            var line = new StreamGeometry();
            using (var context = line.Open())
            {
                AppendRuns(context, 0, count);
            }

            line.Freeze();
            drawingContext.DrawGeometry(null, new Pen(stroke, 1.6) { LineJoin = PenLineJoin.Round }, line);
        }

        // Заливка — только под последним непрерывным отрезком, чтобы разрывы не заштриховывались.
        if (Fill is { } fill && count - lastRunStart >= 2)
        {
            var area = new StreamGeometry();
            using (var context = area.Open())
            {
                context.BeginFigure(_points[lastRunStart], true, true);
                context.PolyBezierTo(BuildCurves(lastRunStart, count - 1), false, true);
                context.LineTo(new Point(_points[count - 1].X, baseline), false, true);
            }

            area.Freeze();
            drawingContext.DrawGeometry(fill, null, area);
        }

        var last = _points[count - 1];
        if (Stroke is { } markerBrush && !double.IsNaN(last.Y))
        {
            drawingContext.DrawEllipse(markerBrush, null, last, MarkerRadius, MarkerRadius);
            drawingContext.DrawEllipse(Brushes.White, null, last, 1.4, 1.4);
        }
    }

    /// <summary>Линия по непрерывным отрезкам [start..end); NaN разбивает отрезки.</summary>
    private void AppendRuns(StreamGeometryContext context, int start, int end)
    {
        var runStart = -1;
        for (var i = start; i <= end; i++)
        {
            var gap = i == end || double.IsNaN(_points[i].Y);
            if (runStart >= 0 && gap)
            {
                context.BeginFigure(_points[runStart], false, false);
                var curves = BuildCurves(runStart, i - 1);
                if (curves.Count > 0)
                {
                    context.PolyBezierTo(curves, true, true);
                }

                runStart = -1;
            }
            else if (runStart < 0 && !gap)
            {
                runStart = i;
            }
        }
    }

    /// <summary>Сглаживание Catmull-Rom → кубические Безье для точек [start..end] без разрывов.</summary>
    private List<Point> BuildCurves(int start, int end)
    {
        var curves = new List<Point>(Math.Max(0, end - start) * 3);
        for (var i = start; i < end; i++)
        {
            var p0 = _points[Math.Max(i - 1, start)];
            var p1 = _points[i];
            var p2 = _points[i + 1];
            var p3 = _points[Math.Min(i + 2, end)];
            curves.Add(new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6));
            curves.Add(new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6));
            curves.Add(p2);
        }

        return curves;
    }

    private static void OnHistoryChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        => ((TrafficChart)sender).SwapSubscription(e.NewValue as TrafficHistory);

    private void SwapSubscription(TrafficHistory? history)
    {
        if (_subscribed is not null)
        {
            _subscribed.Changed -= OnHistoryChanged;
        }

        _subscribed = history;
        if (history is not null)
        {
            history.Changed += OnHistoryChanged;
        }

        Synchronize();
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            Synchronize();
        }
        else
        {
            Dispatcher.BeginInvoke(Synchronize);
        }
    }

    private void Synchronize()
    {
        History?.CopyTo(_download, _upload);
        InvalidateVisual();
    }
}
