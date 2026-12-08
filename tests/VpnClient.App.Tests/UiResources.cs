using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using VpnClient.App.ViewModels;

namespace VpnClient.App.Tests;

/// <summary>
/// Ресурсы интерфейса для тестов — те же словари, что подключает App.xaml (список читается
/// из самого App.xaml), и те же шаблоны страниц. Загружаются на UI-потоке до старта цикла
/// диспетчера, как в приложении.
/// </summary>
internal static class UiResources
{
    private static bool _loaded;

    public static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        // Объект один на процесс; режим — явное закрытие, иначе первое же закрытое окно теста
        // начнёт завершение приложения и следующие сценарии не построятся.
        var application = System.Windows.Application.Current ?? new System.Windows.Application();
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var appXaml = XDocument.Load(Path.Combine(AppDirectory, "App.xaml"));
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var resources = appXaml.Root!.Element(ns + "Application.Resources")!.Element(ns + "ResourceDictionary")!;
        var sources = resources.Element(ns + "ResourceDictionary.MergedDictionaries")!;
        foreach (var dictionary in sources.Elements(ns + "ResourceDictionary"))
        {
            var source = new Uri($"/VpnClient.App;component/{dictionary.Attribute("Source")!.Value}", UriKind.Relative);
            application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = source });
        }

        // Страницы подбираются по типу ViewModel (в App.xaml — DataTemplate): здесь то же самое в коде.
        AddPageTemplate<MainViewModel, VpnClient.App.Views.HomeView>(application.Resources);
        AddPageTemplate<ServersViewModel, VpnClient.App.Views.ServersView>(application.Resources);
        AddPageTemplate<SettingsViewModel, VpnClient.App.Views.SettingsView>(application.Resources);
        _loaded = true;
    }

    private static void AddPageTemplate<TViewModel, TView>(ResourceDictionary resources)
        where TView : FrameworkElement, new()
        // Ключ — DataTemplateKey: по нему элементы ищут неявный шаблон для своего содержимого.
        => resources[new DataTemplateKey(typeof(TViewModel))] = new DataTemplate(typeof(TViewModel))
        {
            VisualTree = new FrameworkElementFactory(typeof(TView)),
        };

    private static string AppDirectory => Path.GetFullPath(Path.Combine(TestDirectory(), "..", "..", "src", "VpnClient.App"));

    private static string TestDirectory([CallerFilePath] string sourceFile = "") => Path.GetDirectoryName(sourceFile)!;
}
