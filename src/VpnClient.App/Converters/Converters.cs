using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VpnClient.App.ViewModels;
using VpnClient.Core.Models;

namespace VpnClient.App.Converters;

/// <summary>Код страны, CountryViewModel или CountryInfo → круговой флаг (Assets/Flags, кэш по коду).</summary>
public sealed class CountryFlagConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var code = value switch
        {
            CountryViewModel country => country.Code,
            CountryInfo info => info.FlagCode,
            string text => text,
            _ => null,
        };

        return string.IsNullOrEmpty(code) ? null : Cache.GetOrAdd(code, Load);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;

    private static ImageSource? Load(string code)
    {
        var assembly = typeof(CountryFlagConverter).Assembly.GetName().Name;
        var uri = new Uri($"pack://application:,,,/{assembly};component/Assets/Flags/{code.ToLowerInvariant()}.png");
        try
        {
            var image = new BitmapImage(uri);
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            return null; // нет ассета — рисуется пустой кружок
        }
    }
}

/// <summary>Видимость по совпадению значения с именем в параметре: ConverterParameter=Home.</summary>
public sealed class EnumMatchToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not null && parameter is string name && string.Equals(value.ToString(), name, StringComparison.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

/// <summary>Видимость по равенстве двух значений (MultiBinding: [строка, строка] или [объект, объект]).</summary>
public sealed class EqualityToVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 2)
        {
            return Visibility.Collapsed;
        }

        var left = values[0];
        var right = values[1];
        var equal = left switch
        {
            null => right is null || ReferenceEquals(right, DependencyProperty.UnsetValue),
            string text => right is string other && string.Equals(text, other, StringComparison.Ordinal),
            _ => ReferenceEquals(left, right) || left.Equals(right),
        };

        return equal ? Visibility.Visible : Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture)
        => [];
}

/// <summary>
/// Кнопка Connect в строке сервера: Visible, когда строка [IsSelected, Id, ActiveServerId] выбрана
/// и не является активным подключением.
/// </summary>
public sealed class ConnectButtonVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 3 || values[0] is not bool selected || values[1] is not string id)
        {
            return Visibility.Collapsed;
        }

        var isActive = values[2] is string activeId && string.Equals(id, activeId, StringComparison.Ordinal);
        return selected && !isActive ? Visibility.Visible : Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture)
        => [];
}

/// <summary>Непустое значение → Visible (/null или DependencyProperty.UnsetValue → Collapsed).</summary>
public sealed class NotNullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is null || ReferenceEquals(value, DependencyProperty.UnsetValue)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}
