using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace VpnClient.App.Localization;

/// <summary>
/// Источник для разметки {loc:Str Ключ} (ТЗ §17.1 — без пакетов): индексатор по ключу
/// и уведомление «Item[]» при смене языка — все статические подписи обновляются на месте.
/// </summary>
public sealed class LocalizedStrings : INotifyPropertyChanged
{
    private LocalizedStrings() => Strings.LanguageChanged += OnLanguageChanged;

    public static LocalizedStrings Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => Strings.Get(key);

    private void OnLanguageChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
}

/// <summary>Возвращает привязку к локализованной строке: Text="{loc:Str NavHome}".</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class StrExtension : MarkupExtension
{
    public StrExtension()
    {
    }

    public StrExtension(string key) => Key = key;

    /// <summary>Ключ <see cref="Strings.Keys"/>.</summary>
    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var key = Key;
        return new Binding($"Item[{key}]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay }
            .ProvideValue(serviceProvider);
    }
}
