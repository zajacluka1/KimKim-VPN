using System.Collections.Concurrent;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Infrastructure.ConfigurationParsing;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.Infrastructure.ServerCatalog;

/// <summary>
/// Каталог серверов v2nodes: URL → HTTP → декодирование подписки → разбор
/// ссылок → нормализация → дедуп → merge с предыдущим состоянием каталога
/// (здоровье серверов переживает обновление, ТЗ §7.4/§7.6).
/// Конфигурации (секреты) держит в памяти и persists в DPAPI-хранилище;
/// снимок каталога — в JSON-кэш для старта без сети.
/// </summary>
public sealed class V2NodesCatalogProvider : IServerCatalogProvider, IConfigurationResolver
{
    private const int MaxSubscriptionResponseBytes = 8 * 1024 * 1024;

    private readonly TimeSpan _cacheTtl;
    private readonly HttpClient _http;
    private readonly SubscriptionKeyProvider _keyProvider;
    private readonly V2NodesSourceConfig _config;
    private readonly string? _serversCacheFilePath;
    private readonly DpapiConfigStore? _configStore;
    private readonly ConcurrentDictionary<string, CountryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _countryGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, VpnServerConfiguration> _configurations = new(StringComparer.Ordinal);

    public V2NodesCatalogProvider(
        HttpClient http,
        SubscriptionKeyProvider keyProvider,
        V2NodesSourceConfig config,
        TimeSpan? cacheTtl = null,
        string? serversCacheFilePath = null,
        DpapiConfigStore? configStore = null)
    {
        _http = http;
        _keyProvider = keyProvider;
        _config = config;
        _cacheTtl = cacheTtl ?? TimeSpan.FromMinutes(15);
        _serversCacheFilePath = serversCacheFilePath;
        _configStore = configStore;
    }

    /// <summary>Событие обновления каталога страны (для UI — обновление на месте).</summary>
    public event EventHandler<string>? CountryUpdated;

    public Task<IReadOnlyList<CountryInfo>> GetCountriesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(CountryCatalog.SortedByName());

    public async Task<IReadOnlyList<VpnServer>> GetServersAsync(string countryCode, CancellationToken cancellationToken = default)
    {
        ValidateCountry(countryCode);
        if (_entries.TryGetValue(countryCode, out var entry) && !entry.IsExpired(_cacheTtl))
        {
            return entry.Servers;
        }

        try
        {
            return await RefreshInternalAsync(countryCode, cancellationToken);
        }
        catch (VpnException) when (_entries.TryGetValue(countryCode, out var stale))
        {
            // Источник недоступен, но устаревший кэш есть — отдаём его (ТЗ §7.6).
            return stale.Servers;
        }
    }

    public async Task RefreshAsync(string countryCode, CancellationToken cancellationToken = default)
    {
        ValidateCountry(countryCode);
        await RefreshInternalAsync(countryCode, cancellationToken);
    }

    private async Task<IReadOnlyList<VpnServer>> RefreshInternalAsync(string countryCode, CancellationToken cancellationToken)
    {
        var gate = _countryGates.GetOrAdd(countryCode, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            // Пока ждали шлюз — кто-то мог обновить эту же страну.
            if (_entries.TryGetValue(countryCode, out var refreshed) && !refreshed.IsExpired(_cacheTtl))
            {
                return refreshed.Servers;
            }

            var key = await _keyProvider.GetKeyAsync(cancellationToken);
            var url = new SubscriptionUrlBuilder(_config).Build(countryCode, key);

            // Наблюдено на реальном источнике: TLS-хендшейк к Cloudflare иногда
            // обрывается транзиентно — одна повторная попытка с паузой спасает.
            var response = await SendWithRetryAsync(url, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                // Не вызываем RefreshInternalAsync рекурсивно: этот метод уже удерживает
                // country gate. Повторный вход в тот же gate привёл бы к deadlock.
                response.Dispose();
                _keyProvider.Invalidate();
                var freshKey = await _keyProvider.GetKeyAsync(cancellationToken);
                var freshUrl = new SubscriptionUrlBuilder(_config).Build(countryCode, freshKey);
                response = await SendWithRetryAsync(freshUrl, cancellationToken);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new VpnException(new VpnError(
                        VpnErrorCode.SourceUnavailable,
                        "Server source is unavailable",
                        $"Subscription request for '{countryCode}' failed: HTTP {(int)response.StatusCode}",
                        isRetryable: true));
                }

                string raw;
                try
                {
                    raw = await BoundedHttpContentReader.ReadUtf8Async(
                        response.Content,
                        MaxSubscriptionResponseBytes,
                        cancellationToken);
                }
                catch (InvalidDataException ex)
                {
                    throw new VpnException(new VpnError(
                        VpnErrorCode.SourceUnavailable,
                        "Server source is unavailable",
                        "Subscription response exceeded the size limit or was not valid UTF-8",
                        isRetryable: false,
                        ex));
                }

                if (!SubscriptionDecoder.TryDecode(raw, out var links))
                {
                    throw new VpnException(new VpnError(
                        VpnErrorCode.SourceUnavailable,
                        "Server source is unavailable",
                        $"Subscription body for '{countryCode}' is not decodable",
                        isRetryable: true));
                }

                var now = DateTimeOffset.UtcNow;
                var previous = _entries.TryGetValue(countryCode, out var old) ? old : null;
                var byReference = new Dictionary<string, VpnServer>(StringComparer.Ordinal);

                foreach (var link in links)
                {
                    if (!ShareLinkParser.TryParse(link, out var configuration, out var displayName))
                    {
                        continue;
                    }

                    var server = ServerNormalizer.Create(countryCode, configuration, displayName, now);
                    if (byReference.ContainsKey(server.ConfigurationReference))
                    {
                        continue; // дедуп по конфигурации, не по host:port
                    }

                    // Здоровье из предыдущего цикла сохраняется (обновление на месте).
                    if (previous?.Servers.FirstOrDefault(s => s.ConfigurationReference == server.ConfigurationReference) is { } existing)
                    {
                        server.LatencyMs = existing.LatencyMs;
                        server.IsAvailable = existing.IsAvailable;
                        server.LastCheckedAt = existing.LastCheckedAt;
                        server.LastSuccessfulCheckAt = existing.LastSuccessfulCheckAt;
                        server.ConsecutiveFailures = existing.ConsecutiveFailures;
                    }

                    byReference[server.ConfigurationReference] = server;
                    _configurations[server.ConfigurationReference] = configuration;
                }

                var merged = new CountryEntry(now, byReference.Values.ToList());
                _entries[countryCode] = merged;
                PersistSnapshot();
                CountryUpdated?.Invoke(this, countryCode);
                return merged.Servers;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Просмотр кэша страны без сетевого запроса (для фоновых проверок и UI).</summary>
    public bool TryGetCachedServers(string countryCode, out IReadOnlyList<VpnServer> servers)
    {
        if (_entries.TryGetValue(countryCode, out var entry))
        {
            servers = entry.Servers;
            return true;
        }

        servers = Array.Empty<VpnServer>();
        return false;
    }

    /// <summary>Конфигурация подключения по ссылке из каталога (секреты — только сюда, не в GUI).</summary>
    public bool TryGetConfiguration(string configurationReference, out VpnServerConfiguration configuration)
        => _configurations.TryGetValue(configurationReference, out configuration!);

    bool IConfigurationResolver.TryResolve(string configurationReference, out VpnServerConfiguration configuration)
        => TryGetConfiguration(configurationReference, out configuration!);

    /// <summary>Загрузка дискового кэша при старте: каталог и DPAPI-конфигурации.</summary>
    public void LoadDiskCache()
    {
        if (_serversCacheFilePath is not null)
        {
            foreach (var (code, snapshot) in JsonServersCache.Load(_serversCacheFilePath))
            {
                _entries.TryAdd(code, new CountryEntry(snapshot.FetchedAt, snapshot.Servers));
            }
        }

        if (_configStore is not null)
        {
            foreach (var (reference, configuration) in _configStore.Load())
            {
                _configurations.TryAdd(reference, configuration);
            }
        }
    }

    private void PersistSnapshot()
    {
        if (_serversCacheFilePath is null)
        {
            return;
        }

        try
        {
            var snapshot = _entries.ToDictionary(
                pair => pair.Key,
                pair => new JsonServersCache.CountrySnapshot(pair.Value.FetchedAt, pair.Value.Servers.ToList()),
                StringComparer.OrdinalIgnoreCase);
            JsonServersCache.Save(_serversCacheFilePath, snapshot);
        }
        catch (IOException)
        {
            // Кэш не критичен.
        }

        if (_configStore is not null)
        {
            try
            {
                _configStore.Save(_configurations);
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(string url, CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd(_config.UserAgent);
                return await _http.SendAsync(request, cancellationToken);
            }
            catch (HttpRequestException) when (attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), cancellationToken);
            }
        }
    }

    private static void ValidateCountry(string countryCode)
    {
        if (!CountryCatalog.IsSupported(countryCode))
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.InvalidConfiguration,
                "Country is not supported",
                $"Country '{countryCode}' is not in the catalog",
                isRetryable: false));
        }
    }

    private sealed record CountryEntry(DateTimeOffset FetchedAt, IReadOnlyList<VpnServer> Servers)
    {
        public bool IsExpired(TimeSpan ttl) => DateTimeOffset.UtcNow - FetchedAt >= ttl;
    }
}
