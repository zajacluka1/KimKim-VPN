namespace VpnClient.Infrastructure.ServerCatalog;

/// <summary>
/// Итог прохода по стране: известен и список серверов, и результаты проверок. По нему
/// интерфейс отличает «ещё проверяем» от «в стране нет серверов» и «источник недоступен».
/// </summary>
public sealed record CountryCheckResult(string CountryCode, int TotalServers, int AvailableServers, bool RefreshFailed);
