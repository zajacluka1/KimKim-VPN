using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace VpnClient.App.Theming;

/// <summary>
/// Живой набор цветов темы. Кисти палитры (Themes/Palette.xaml) привязаны к индексатору,
/// поэтому не замораживаются при запечатывании шаблонов и перекрашиваются на месте
/// при смене темы — без пересоздания визуального дерева.
/// </summary>
public sealed class ThemePalette : INotifyPropertyChanged
{
    private readonly object _gate = new();
    private Dictionary<string, Color> _colors = new(StringComparer.Ordinal);

    public ThemePalette() => Load(ThemeManager.LoadColors(ThemeManager.DarkSource));

    public event PropertyChangedEventHandler? PropertyChanged;

    public Color this[string key]
    {
        get
        {
            lock (_gate)
            {
                return _colors.TryGetValue(key, out var color) ? color : Colors.Transparent;
            }
        }
    }

    /// <summary>Заменяет весь набор и уведомляет привязки один раз.</summary>
    public void Load(IReadOnlyDictionary<string, Color> colors)
    {
        lock (_gate)
        {
            _colors = new Dictionary<string, Color>(colors, StringComparer.Ordinal);
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(System.Windows.Data.Binding.IndexerName));
    }
}

/// <summary>
/// Применение темы: "dark" | "light" | "system" (ТЗ §17.1 — без сторонних пакетов).
/// Цветы лежат в словарях Dark.xaml / Light.xaml с одинаковым набором ключей.
/// </summary>
public static class ThemeManager
{
    public const string Dark = "dark";

    public const string Light = "light";

    public const string System = "system";

    internal static readonly Uri DarkSource = new("/VpnClient.App;component/Themes/Dark.xaml", UriKind.Relative);

    internal static readonly Uri LightSource = new("/VpnClient.App;component/Themes/Light.xaml", UriKind.Relative);

    public static bool IsLight(string? theme) => theme == Light || (theme == System && IsSystemLight());

    public static void Apply(string? theme, ThemePalette palette)
        => palette.Load(LoadColors(IsLight(theme) ? LightSource : DarkSource));

    /// <summary>Системная тема приложений: HKCU\...\Personalize\AppsUseLightTheme (0 — тёмная).</summary>
    public static bool IsSystemLight()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
    }

    public static IReadOnlyDictionary<string, Color> LoadColors(Uri source)
    {
        if (Application.LoadComponent(source) is not ResourceDictionary dictionary)
        {
            throw new InvalidOperationException($"Theme dictionary '{source}' was not loaded.");
        }

        var colors = new Dictionary<string, Color>(dictionary.Count, StringComparer.Ordinal);
        foreach (var entry in dictionary.Keys)
        {
            if (entry is not string key || dictionary[key] is not Color color)
            {
                throw new InvalidOperationException($"Theme '{source}' must contain only Color resources with string keys.");
            }

            colors[key] = color;
        }

        return colors;
    }
}
