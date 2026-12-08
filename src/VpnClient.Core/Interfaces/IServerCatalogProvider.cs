using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

/// <summary>Источник каталога серверов. Скрывает поставщика, форматы и ключи (ТЗ §5.3).</summary>
public interface IServerCatalogProvider
{
    Task<IReadOnlyList<CountryInfo>> GetCountriesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VpnServer>> GetServersAsync(string countryCode, CancellationToken cancellationToken = default);

    /// <summary>Принудительное обновление кэша страны; не запускает фоновый цикл опроса (ТЗ §15).</summary>
    Task RefreshAsync(string countryCode, CancellationToken cancellationToken = default);
}
