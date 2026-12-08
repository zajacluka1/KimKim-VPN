using VpnClient.Core.Models;

namespace VpnClient.Core.Services;

/// <summary>
/// Единый справочник поддерживаемых стран (ТЗ §5.1). Централизованный источник:
/// остальные компоненты берут коды только отсюда.
/// </summary>
public static class CountryCatalog
{
    public static readonly IReadOnlyList<CountryInfo> All = new[]
    {
        new CountryInfo { Code = "am", Name = "Armenia", FlagCode = "am" },
        new CountryInfo { Code = "au", Name = "Australia", FlagCode = "au" },
        new CountryInfo { Code = "at", Name = "Austria", FlagCode = "at" },
        new CountryInfo { Code = "by", Name = "Belarus", FlagCode = "by" },
        new CountryInfo { Code = "br", Name = "Brazil", FlagCode = "br" },
        new CountryInfo { Code = "bg", Name = "Bulgaria", FlagCode = "bg" },
        new CountryInfo { Code = "ca", Name = "Canada", FlagCode = "ca" },
        new CountryInfo { Code = "cl", Name = "Chile", FlagCode = "cl" },
        new CountryInfo { Code = "cn", Name = "China", FlagCode = "cn" },
        new CountryInfo { Code = "cy", Name = "Cyprus", FlagCode = "cy" },
        new CountryInfo { Code = "cz", Name = "Czechia", FlagCode = "cz" },
        new CountryInfo { Code = "dk", Name = "Denmark", FlagCode = "dk" },
        new CountryInfo { Code = "eg", Name = "Egypt", FlagCode = "eg" },
        new CountryInfo { Code = "ee", Name = "Estonia", FlagCode = "ee" },
        new CountryInfo { Code = "fi", Name = "Finland", FlagCode = "fi" },
        new CountryInfo { Code = "fr", Name = "France", FlagCode = "fr" },
        new CountryInfo { Code = "de", Name = "Germany", FlagCode = "de" },
        new CountryInfo { Code = "gr", Name = "Greece", FlagCode = "gr" },
        new CountryInfo { Code = "hk", Name = "Hong Kong", FlagCode = "hk" },
        new CountryInfo { Code = "hu", Name = "Hungary", FlagCode = "hu" },
        new CountryInfo { Code = "in", Name = "India", FlagCode = "in" },
        new CountryInfo { Code = "ie", Name = "Ireland", FlagCode = "ie" },
        new CountryInfo { Code = "il", Name = "Israel", FlagCode = "il" },
        new CountryInfo { Code = "it", Name = "Italy", FlagCode = "it" },
        new CountryInfo { Code = "jp", Name = "Japan", FlagCode = "jp" },
        new CountryInfo { Code = "kz", Name = "Kazakhstan", FlagCode = "kz" },
        new CountryInfo { Code = "lv", Name = "Latvia", FlagCode = "lv" },
        new CountryInfo { Code = "mx", Name = "Mexico", FlagCode = "mx" },
        new CountryInfo { Code = "md", Name = "Moldova", FlagCode = "md" },
        new CountryInfo { Code = "nl", Name = "Netherlands", FlagCode = "nl" },
        new CountryInfo { Code = "no", Name = "Norway", FlagCode = "no" },
        new CountryInfo { Code = "pe", Name = "Peru", FlagCode = "pe" },
        new CountryInfo { Code = "ph", Name = "Philippines", FlagCode = "ph" },
        new CountryInfo { Code = "pl", Name = "Poland", FlagCode = "pl" },
        new CountryInfo { Code = "ro", Name = "Romania", FlagCode = "ro" },
        new CountryInfo { Code = "ru", Name = "Russia", FlagCode = "ru" },
        new CountryInfo { Code = "sa", Name = "Saudi Arabia", FlagCode = "sa" },
        new CountryInfo { Code = "sg", Name = "Singapore", FlagCode = "sg" },
        new CountryInfo { Code = "za", Name = "South Africa", FlagCode = "za" },
        new CountryInfo { Code = "kr", Name = "South Korea", FlagCode = "kr" },
        new CountryInfo { Code = "es", Name = "Spain", FlagCode = "es" },
        new CountryInfo { Code = "lk", Name = "Sri Lanka", FlagCode = "lk" },
        new CountryInfo { Code = "se", Name = "Sweden", FlagCode = "se" },
        new CountryInfo { Code = "ch", Name = "Switzerland", FlagCode = "ch" },
        new CountryInfo { Code = "tw", Name = "Taiwan", FlagCode = "tw" },
        new CountryInfo { Code = "tr", Name = "Türkiye", FlagCode = "tr" },
        new CountryInfo { Code = "th", Name = "Thailand", FlagCode = "th" },
        new CountryInfo { Code = "ua", Name = "Ukraine", FlagCode = "ua" },
        new CountryInfo { Code = "ae", Name = "United Arab Emirates", FlagCode = "ae" },
        new CountryInfo { Code = "gb", Name = "United Kingdom", FlagCode = "gb" },
        new CountryInfo { Code = "us", Name = "United States", FlagCode = "us" },
        new CountryInfo { Code = "vn", Name = "Vietnam", FlagCode = "vn" },
        new CountryInfo { Code = "my", Name = "Malaysia", FlagCode = "my" },
    };

    /// <summary>Отображение в UI не зависит от порядка ответа внешнего сервиса (ТЗ §5.1).</summary>
    public static IReadOnlyList<CountryInfo> SortedByName() =>
        All.OrderBy(c => c.Name, StringComparer.InvariantCulture).ToList();

    public static CountryInfo? Find(string code) =>
        All.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase));

    public static bool IsSupported(string code) => Find(code) is not null;
}
