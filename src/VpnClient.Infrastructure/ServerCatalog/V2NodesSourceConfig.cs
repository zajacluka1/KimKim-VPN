using System.Globalization;

namespace VpnClient.Infrastructure.ServerCatalog;

/// <summary>Конфигурация источника: URL, seed-ключ, User-Agent. Ключ ротируется — актуальный добывается скрейпингом.</summary>
public sealed class V2NodesSourceConfig
{
    public static V2NodesSourceConfig Default { get; } = new();

    public string HomePageUrl { get; init; } = "https://www.v2nodes.com/";

    public string SubscriptionUrlTemplate { get; init; } = "https://www.v2nodes.com/subscriptions/country/{cc}/?key={key}";

    /// <summary>Seed из ТЗ; используется только пока скрейпинг недоступен и нет кэша.</summary>
    public string? SeedKey { get; init; } = "E94FD2A3A1003D5";

    public string UserAgent { get; init; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Safari/537.36";
}

/// <summary>Единая точка формирования URL подписки (ТЗ §5.2).</summary>
public sealed class SubscriptionUrlBuilder(V2NodesSourceConfig config)
{
    public string Build(string countryCode, string key)
    {
        if (string.IsNullOrWhiteSpace(countryCode) || countryCode.Length != 2)
        {
            throw new ArgumentException("Country code must be a two-letter ISO code.", nameof(countryCode));
        }

        return config.SubscriptionUrlTemplate
            .Replace("{cc}", countryCode.ToLower(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{key}", key, StringComparison.Ordinal);
    }
}
