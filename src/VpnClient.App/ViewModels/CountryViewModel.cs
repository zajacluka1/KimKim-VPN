using VpnClient.App.Mvvm;
using VpnClient.Core.Models;
using VpnClient.App.Localization;

namespace VpnClient.App.ViewModels;

public sealed class CountryViewModel(CountryInfo country) : ObservableObject
{
    private int _serversCount;

    // Имя известно сразу из справочника, а не после первого обновления счётчика: страна без
    // серверов иначе остаётся безымянной в списке до первого события каталога.
    private string _displayName = CountryNames.Localized(country.Code);

    public CountryInfo Country { get; } = country;

    public string Code => Country.Code;

    public string DisplayName
    {
        get => _displayName;
        private set => Set(ref _displayName, value);
    }

    public int ServersCount
    {
        get => _serversCount;
        private set => Set(ref _serversCount, value);
    }

    public string DisplayText => $"{CountryFlags.Emoji(Country.Code)} {DisplayName} · {ServersCount}";

    /// <summary>«12 servers» — для карточки страны и строк выпадающего списка.</summary>
    public string ServersText => $"{ServersCount} {Strings.Get(Strings.Keys.ServersSuffix)}";

    public void Refresh(int serversCount)
    {
        ServersCount = serversCount;
        DisplayName = CountryNames.Localized(Country.Code);
        Raise(nameof(DisplayText));
        Raise(nameof(ServersText));
    }
}

/// <summary>Флаги-эмодзи по ISO-коду (региональные индикаторы).</summary>
public static class CountryFlags
{
    public static string Emoji(string code) => code.Length == 2
        ? string.Concat(code.ToLowerInvariant().Select(ch => char.ConvertFromUtf32(0x1F1E6 + ch - 'a')))
        : "🏳";
}

/// <summary>Локализованные имена стран (en/es) — собственный справочник (§5.1).</summary>
public static class CountryNames
{
    public static string Localized(string code) => Strings.Language == "es" ? Spanish(code) : English(code);

    private static string English(string code) => code switch
    {
        "am" => "Armenia", "au" => "Australia", "at" => "Austria", "by" => "Belarus",
        "br" => "Brazil", "bg" => "Bulgaria", "ca" => "Canada", "cl" => "Chile",
        "cn" => "China", "cy" => "Cyprus", "cz" => "Czechia", "dk" => "Denmark",
        "eg" => "Egypt", "ee" => "Estonia", "fi" => "Finland", "fr" => "France",
        "de" => "Germany", "gr" => "Greece", "hk" => "Hong Kong", "hu" => "Hungary",
        "in" => "India", "ie" => "Ireland", "il" => "Israel", "it" => "Italy",
        "jp" => "Japan", "kz" => "Kazakhstan", "lv" => "Latvia", "mx" => "Mexico",
        "md" => "Moldova", "nl" => "Netherlands", "no" => "Norway", "pe" => "Peru",
        "ph" => "Philippines", "pl" => "Poland", "ro" => "Romania", "ru" => "Russia",
        "sa" => "Saudi Arabia", "sg" => "Singapore", "za" => "South Africa", "kr" => "South Korea",
        "es" => "Spain", "lk" => "Sri Lanka", "se" => "Sweden", "ch" => "Switzerland",
        "tw" => "Taiwan", "tr" => "Türkiye", "th" => "Thailand", "ua" => "Ukraine",
        "ae" => "United Arab Emirates", "gb" => "United Kingdom", "us" => "United States",
        "vn" => "Vietnam", "my" => "Malaysia",
        _ => code.ToUpperInvariant(),
    };

    private static string Spanish(string code) => code switch
    {
        "am" => "Armenia", "au" => "Australia", "at" => "Austria", "by" => "Bielorrusia",
        "br" => "Brasil", "bg" => "Bulgaria", "ca" => "Canadá", "cl" => "Chile",
        "cn" => "China", "cy" => "Chipre", "cz" => "Chequia", "dk" => "Dinamarca",
        "eg" => "Egipto", "ee" => "Estonia", "fi" => "Finlandia", "fr" => "Francia",
        "de" => "Alemania", "gr" => "Grecia", "hk" => "Hong Kong", "hu" => "Hungría",
        "in" => "India", "ie" => "Irlanda", "il" => "Israel", "it" => "Italia",
        "jp" => "Japón", "kz" => "Kazajistán", "lv" => "Letonia", "mx" => "México",
        "md" => "Moldavia", "nl" => "Países Bajos", "no" => "Noruega", "pe" => "Perú",
        "ph" => "Filipinas", "pl" => "Polonia", "ro" => "Rumanía", "ru" => "Rusia",
        "sa" => "Arabia Saudí", "sg" => "Singapur", "za" => "Sudáfrica", "kr" => "Corea del Sur",
        "es" => "España", "lk" => "Sri Lanka", "se" => "Suecia", "ch" => "Suiza",
        "tw" => "Taiwán", "tr" => "Turquía", "th" => "Tailandia", "ua" => "Ucrania",
        "ae" => "Emiratos Árabes Unidos", "gb" => "Reino Unido", "us" => "Estados Unidos",
        "vn" => "Vietnam", "my" => "Malasia",
        _ => code.ToUpperInvariant(),
    };
}
