using System.Windows;
using System.Windows.Media;

namespace VpnClient.App.Controls;

/// <summary>Уровень задержки «градусником» из четырёх полос (как индикатор сигнала).</summary>
public sealed class LatencyBars : FrameworkElement
{
    private static readonly double[] Heights = [5, 8, 11, 14];

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(int), typeof(LatencyBars),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(LatencyBars),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MutedBrushProperty = DependencyProperty.Register(
        nameof(MutedBrush), typeof(Brush), typeof(LatencyBars),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 — не измерена, 1..4 — чем больше, тем лучше.</summary>
    public int Level
    {
        get => (int)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public Brush? MutedBrush
    {
        get => (Brush?)GetValue(MutedBrushProperty);
        set => SetValue(MutedBrushProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = 3.5;
        var gap = 2.5;
        var bottom = Math.Max(ActualHeight, Heights[^1]);
        for (var i = 0; i < Heights.Length; i++)
        {
            var brush = i < Level ? Fill : MutedBrush;
            if (brush is null)
            {
                continue;
            }

            var height = Heights[i];
            drawingContext.DrawRoundedRectangle(
                brush, null, new Rect(i * (width + gap), bottom - height, width, height), 1.5, 1.5);
        }
    }
}
