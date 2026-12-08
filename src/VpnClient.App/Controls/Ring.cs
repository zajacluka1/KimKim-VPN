using System.Windows;
using System.Windows.Media;

namespace VpnClient.App.Controls;

/// <summary>Кольцо-индикатор: дорожка + дуга прогресса (кнопка питания, шкала задержки).</summary>
public sealed class Ring : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(Ring),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender), IsValidProgress);

    public static readonly DependencyProperty StartAngleProperty = DependencyProperty.Register(
        nameof(StartAngle), typeof(double), typeof(Ring),
        new FrameworkPropertyMetadata(-90.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(Ring),
        new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackThicknessProperty = DependencyProperty.Register(
        nameof(TrackThickness), typeof(double), typeof(Ring),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RoundCapsProperty = DependencyProperty.Register(
        nameof(RoundCaps), typeof(bool), typeof(Ring),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ProgressBrushProperty = DependencyProperty.Register(
        nameof(ProgressBrush), typeof(Brush), typeof(Ring),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(Ring),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Доля окружности, 0..1.</summary>
    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    /// <summary>Начало дуги в градусах (анимируется для «бегущей» дуги при подключении).</summary>
    public double StartAngle
    {
        get => (double)GetValue(StartAngleProperty);
        set => SetValue(StartAngleProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    /// <summary>Толщина дорожки; 0 — без дорожки.</summary>
    public double TrackThickness
    {
        get => (double)GetValue(TrackThicknessProperty);
        set => SetValue(TrackThicknessProperty, value);
    }

    public bool RoundCaps
    {
        get => (bool)GetValue(RoundCapsProperty);
        set => SetValue(RoundCapsProperty, value);
    }

    public Brush? ProgressBrush
    {
        get => (Brush?)GetValue(ProgressBrushProperty);
        set => SetValue(ProgressBrushProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0)
        {
            return;
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        if (TrackThickness > 0 && TrackBrush is { } trackBrush)
        {
            var trackThickness = Math.Min(TrackThickness, size / 2);
            var trackRadius = (size - trackThickness) / 2;
            drawingContext.DrawEllipse(null, new Pen(trackBrush, trackThickness), center, trackRadius, trackRadius);
        }

        var progress = Math.Clamp(Progress, 0, 1);
        if (progress <= 0 || ProgressBrush is not { } brush)
        {
            return;
        }

        var thickness = Math.Min(Thickness, size / 2);
        if (thickness <= 0)
        {
            return;
        }

        var radius = (size - thickness) / 2;
        var pen = new Pen(brush, thickness);
        if (RoundCaps)
        {
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
        }

        if (progress >= 1)
        {
            drawingContext.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        var start = StartAngle * Math.PI / 180;
        var end = start + 2 * Math.PI * progress;
        var figure = new PathFigure
        {
            StartPoint = PointOnCircle(center, radius, start),
            IsClosed = false,
        };
        figure.Segments.Add(new ArcSegment(
            PointOnCircle(center, radius, end), new Size(radius, radius), 0, progress > 0.5, SweepDirection.Clockwise, true));
        drawingContext.DrawGeometry(null, pen, new PathGeometry(new[] { figure }));
    }

    private static Point PointOnCircle(Point center, double radius, double angle)
        => new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));

    private static bool IsValidProgress(object value) => value is double progress && progress is >= 0 and <= 1;
}
