using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VpnClient.App.Controls;

/// <summary>Кнопка с радиусом скругления и кистями наведения/нажатия (общий шаблон всех кнопок).</summary>
public class AppButton : Button
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(AppButton),
        new FrameworkPropertyMetadata(new CornerRadius(10)));

    public static readonly DependencyProperty HoverBackgroundProperty = DependencyProperty.Register(
        nameof(HoverBackground), typeof(Brush), typeof(AppButton));

    public static readonly DependencyProperty PressedBackgroundProperty = DependencyProperty.Register(
        nameof(PressedBackground), typeof(Brush), typeof(AppButton));

    public static readonly DependencyProperty HoverForegroundProperty = DependencyProperty.Register(
        nameof(HoverForeground), typeof(Brush), typeof(AppButton));

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public Brush? HoverBackground
    {
        get => (Brush?)GetValue(HoverBackgroundProperty);
        set => SetValue(HoverBackgroundProperty, value);
    }

    public Brush? PressedBackground
    {
        get => (Brush?)GetValue(PressedBackgroundProperty);
        set => SetValue(PressedBackgroundProperty, value);
    }

    public Brush? HoverForeground
    {
        get => (Brush?)GetValue(HoverForegroundProperty);
        set => SetValue(HoverForegroundProperty, value);
    }
}

/// <summary>Кнопка с векторной пиктограммой: заголовок окна, рейл навигации.</summary>
public sealed class IconButton : AppButton
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(IconButton));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(IconButton), new FrameworkPropertyMetadata(16.0));

    public static readonly DependencyProperty IconBrushProperty = DependencyProperty.Register(
        nameof(IconBrush), typeof(Brush), typeof(IconButton));

    public static readonly DependencyProperty IconFillProperty = DependencyProperty.Register(
        nameof(IconFill), typeof(Brush), typeof(IconButton));

    public static readonly DependencyProperty IconStrokeProperty = DependencyProperty.Register(
        nameof(IconStroke), typeof(double), typeof(IconButton), new FrameworkPropertyMetadata(1.5));

    public static readonly DependencyProperty HoverIconBrushProperty = DependencyProperty.Register(
        nameof(HoverIconBrush), typeof(Brush), typeof(IconButton));

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public Brush? IconBrush
    {
        get => (Brush?)GetValue(IconBrushProperty);
        set => SetValue(IconBrushProperty, value);
    }

    public Brush? IconFill
    {
        get => (Brush?)GetValue(IconFillProperty);
        set => SetValue(IconFillProperty, value);
    }

    public double IconStroke
    {
        get => (double)GetValue(IconStrokeProperty);
        set => SetValue(IconStrokeProperty, value);
    }

    public Brush? HoverIconBrush
    {
        get => (Brush?)GetValue(HoverIconBrushProperty);
        set => SetValue(HoverIconBrushProperty, value);
    }
}

/// <summary>
/// Выпадающий список в виде карточки (страна, сервер). Свёрнутый элемент рисуется
/// <see cref="SelectionTemplate"/>, строки — ItemTemplate.
/// </summary>
public sealed class CardComboBox : ComboBox
{
    public static readonly DependencyProperty SelectionTemplateProperty = DependencyProperty.Register(
        nameof(SelectionTemplate), typeof(DataTemplate), typeof(CardComboBox));

    /// <summary>Как отрисовать выбранный элемент в свёрнутом состоянии.</summary>
    public DataTemplate? SelectionTemplate
    {
        get => (DataTemplate?)GetValue(SelectionTemplateProperty);
        set => SetValue(SelectionTemplateProperty, value);
    }
}

/// <summary>Плитка метрики: пиктограмма + подпись + значение (+ необязательный DotBrush и Content).</summary>
public sealed class MetricTile : ContentControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(MetricTile));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(MetricTile));

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(MetricTile));

    public static readonly DependencyProperty ValueBrushProperty = DependencyProperty.Register(
        nameof(ValueBrush), typeof(Brush), typeof(MetricTile));

    public static readonly DependencyProperty DotBrushProperty = DependencyProperty.Register(
        nameof(DotBrush), typeof(Brush), typeof(MetricTile));

    public string? Label
    {
        get => (string?)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? Value
    {
        get => (string?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public Brush? ValueBrush
    {
        get => (Brush?)GetValue(ValueBrushProperty);
        set => SetValue(ValueBrushProperty, value);
    }

    /// <summary>Цветная точка перед значением; null — не показывать.</summary>
    public Brush? DotBrush
    {
        get => (Brush?)GetValue(DotBrushProperty);
        set => SetValue(DotBrushProperty, value);
    }
}
