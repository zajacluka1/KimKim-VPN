using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using VpnClient.App.Localization;
using VpnClient.App.Theming;

namespace VpnClient.App.Tests;

/// <summary>Целостность ресурсов интерфейса: локализация, парность словарей тем, живая палитра.</summary>
public sealed class LocalizationAndThemeTests
{
    private static readonly Regex MarkupKey = new(@"\{loc:Str\s+(\w+)\}", RegexOptions.Compiled);

    private static readonly Regex IndexedColor = new(@"\[(\w+)\]", RegexOptions.Compiled);

    private static string AppDirectory => TestRepositoryPaths.AppDirectory;

    private static Dictionary<string, string> Table(string name)
        => (Dictionary<string, string>)typeof(Strings).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    [Fact]
    public void Every_key_is_translated_in_both_languages_and_named_like_its_constant()
    {
        var english = Table("English");
        var spanish = Table("Spanish");
        var keys = typeof(Strings.Keys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (Name: field.Name, Key: (string)field.GetRawConstantValue()!))
            .ToList();

        Assert.NotEmpty(keys);
        foreach (var (name, key) in keys)
        {
            Assert.Equal(name, key); // значение константы = имя: так ключ пишется в разметке {loc:Str Name}
            Assert.False(string.IsNullOrWhiteSpace(english.GetValueOrDefault(key)), $"en: '{key}' is not translated");
            Assert.False(string.IsNullOrWhiteSpace(spanish.GetValueOrDefault(key)), $"es: '{key}' is not translated");
        }

        // Обратно: в словарях нет «сирот» без константы.
        var known = keys.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        Assert.All(english.Keys.Concat(spanish.Keys), key => Assert.Contains(key, known));
    }

    [Fact]
    public void Markup_uses_only_known_localization_keys()
    {
        var english = Table("English");
        var spanish = Table("Spanish");
        var separator = $"{Path.DirectorySeparatorChar}";
        var used = Directory.EnumerateFiles(AppDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => MarkupKey.Matches(File.ReadAllText(path)).Select(match => match.Groups[1].Value))
            .ToList();

        Assert.NotEmpty(used);
        Assert.All(used, key =>
        {
            Assert.True(english.ContainsKey(key), $"en: markup key '{key}' has no translation");
            Assert.True(spanish.ContainsKey(key), $"es: markup key '{key}' has no translation");
        });
    }

    [Fact]
    public void Dark_and_light_dictionaries_define_the_same_color_keys()
    {
        var dark = ColorKeys("Dark.xaml");
        var light = ColorKeys("Light.xaml");

        Assert.NotEmpty(dark);
        Assert.Equal(dark.OrderBy(key => key, StringComparer.Ordinal), light.OrderBy(key => key, StringComparer.Ordinal));
    }

    [Fact]
    public void Palette_binds_only_colors_defined_by_the_themes()
    {
        var dark = ColorKeys("Dark.xaml");
        var palette = XDocument.Load(Path.Combine(AppDirectory, "Themes", "Palette.xaml"));
        var bound = palette.Descendants()
            .Attributes("Color")
            .Select(attribute => IndexedColor.Match(attribute.Value))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .ToList();

        Assert.NotEmpty(bound);
        Assert.All(bound, key => Assert.Contains(key, dark));
    }

    [Fact]
    public void Applying_a_theme_recolors_the_live_palette_and_falls_back_to_dark()
    {
        RunOnSta(() =>
        {
            var changes = 0;
            var palette = new ThemePalette();
            palette.PropertyChanged += (_, _) => changes++;
            var midnight = Color.FromRgb(0x0B, 0x10, 0x20);
            var porcelain = Color.FromRgb(0xF5, 0xF7, 0xFC);
            Assert.Equal(midnight, palette["WindowBackground"]);

            ThemeManager.Apply("light", palette);
            Assert.Equal(porcelain, palette["WindowBackground"]);
            Assert.Equal(1, changes); // одна загрузка — одно уведомление привязок

            ThemeManager.Apply("dark", palette);
            Assert.Equal(midnight, palette["WindowBackground"]);
            Assert.Equal(2, changes);

            // Неизвестное или отсутствующее значение настройки → тёмная тема, а не пустая палитра.
            ThemeManager.Apply(null, palette);
            Assert.Equal(midnight, palette["WindowBackground"]);

            // «system» следует фактической системной теме приложений.
            ThemeManager.Apply(ThemeManager.System, palette);
            Assert.Equal(ThemeManager.IsSystemLight() ? porcelain : midnight, palette["WindowBackground"]);
            Assert.Equal(Colors.Transparent, palette["NoSuchColor"]); // неизвестный ключ прозрачен
        });
    }

    /// <summary>
    /// Основа смены темы: кисти Palette.xaml привязаны к индексатору палитры, поэтому
    /// перекрашиваются на месте — те же объекты, что уже развёрнуты в визуальном дереве.
    /// </summary>
    [Fact]
    public void Palette_brushes_recolor_in_place_when_theme_changes()
    {
        RunOnSta(() =>
        {
            if (Application.Current is null)
            {
                _ = new Application(); // регистрирует pack-схему для Application.LoadComponent
            }

            var resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/VpnClient.App;component/Themes/Palette.xaml", UriKind.Relative));
            var palette = (ThemePalette)resources["Palette"];
            var background = Assert.IsType<SolidColorBrush>(resources["WindowBackground"]);
            var ring = Assert.IsType<LinearGradientBrush>(resources["IdleRingBrush"]);
            Assert.False(background.IsFrozen);
            Assert.Equal(Color.FromRgb(0x0B, 0x10, 0x20), background.Color);
            Assert.Equal(Color.FromRgb(0x38, 0xBD, 0xF8), ring.GradientStops[0].Color);

            ThemeManager.Apply("light", palette);

            Assert.Equal(Color.FromRgb(0xF5, 0xF7, 0xFC), background.Color);
            Assert.Equal(Color.FromRgb(0x42, 0x63, 0xEB), ring.GradientStops[0].Color);
            Assert.Equal(Color.FromRgb(0x8B, 0x6C, 0xFA), ring.GradientStops[1].Color);
        });
    }

    /// <summary>ТЗ §8.1 и критерий приёмки №14: интерфейс не раскрывает поставщика, форматы и движок.</summary>
    [Fact]
    public void User_facing_sources_do_not_expose_internal_names()
    {
        string[] internalNames = ["sing-box", "singbox", "vless", "vmess", "trojan", "shadowsocks", "hysteria", "tuic", "clash", "wireguard", "openvpn", "ikev2", "wintun", "kill switch"];
        var separator = $"{Path.DirectorySeparatorChar}";
        var userFacingFolders = new[] { "Localization", "Views", "ViewModels" }
            .Select(folder => Path.Combine(AppDirectory, folder) + separator);
        var files = Directory.EnumerateFiles(AppDirectory, "*", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase)
                && (path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                    || (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && userFacingFolders.Any(path.StartsWith))))
            .ToList();

        Assert.NotEmpty(files);

        // The catalogue source must be disclosed to users, but its name must not
        // spread into unrelated labels, pages, logs, or diagnostics.
        var providerMentions = files
            .Where(file => File.ReadAllText(file).Contains("v2nodes", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var providerDisclosure = Assert.Single(providerMentions);
        Assert.EndsWith(Path.Combine("Localization", "Strings.cs"), providerDisclosure, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("v2nodes.com", File.ReadAllText(providerDisclosure), StringComparison.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var text = File.ReadAllText(file).ToLowerInvariant();
            foreach (var name in internalNames)
            {
                Assert.False(text.Contains(name, StringComparison.Ordinal), $"{Path.GetRelativePath(AppDirectory, file)} mentions '{name}'");
            }
        }
    }

    private static HashSet<string> ColorKeys(string file)
    {
        var document = XDocument.Load(Path.Combine(AppDirectory, "Themes", file));
        var keyAttribute = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        return document.Root!
            .Elements()
            .Where(element => element.Name.LocalName == "Color")
            .Select(element => element.Attribute(keyAttribute)!.Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static void RunOnSta(Action action) => UiThread.Run(action);
}
