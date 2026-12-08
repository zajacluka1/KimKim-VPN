using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;

namespace VpnClient.Infrastructure.ServerCatalog;

/// <summary>
/// Фоновая система обновления каталога (ТЗ §7.1–§7.5):
/// - первичный проход: список страны скачан → её серверы сразу проверяются, не дожидаясь
///   остальных стран и следующего тика таймера (иначе на чистой установке Connect выключен
///   больше минуты);
/// - порядок стран: выбранная → активная (VPN) → недавние → популярные → остальные;
/// - цикл каталога: все страны; цикл здоровья: приоритетные страны каждые
///   LatencyRefreshSeconds, остальные — реже;
/// - правило «2 неудачи подряд → исключить, успех → вернуть немедленно»;
/// - задержка — медиана последних трёх успешных измерений;
/// - параллелизм ограничен; отмена через CancellationToken.
/// </summary>
public sealed class CatalogUpdateService : BackgroundService
{
    private const int RecentCountriesLimit = 5;

    /// <summary>
    /// Страны, где серверы есть практически всегда. Без выбранной страны первый проход
    /// начинается с них, а не с алфавита (первая по алфавиту — Армения, где серверов
    /// обычно нет).
    /// </summary>
    private static readonly string[] PopularCountries = ["de", "nl", "us", "gb", "fr", "ch", "se", "jp", "sg", "ca"];

    private readonly V2NodesCatalogProvider _provider;
    private readonly IServerHealthChecker _healthChecker;
    private readonly ISettingsService _settingsService;
    private readonly ILogger<CatalogUpdateService> _logger;
    private readonly int _catalogParallelism;
    private readonly TimeSpan? _catalogIntervalOverride;
    private readonly TimeSpan? _healthIntervalOverride;
    private readonly object _stateGate = new();
    private readonly LinkedList<string> _recentCountries = new();
    private readonly ConcurrentDictionary<string, Queue<int>> _latencySamples = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _countryCycleGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _cycleGate = new(1, 1);
    private SemaphoreSlim _catalogLimiter = new(4);
    private SemaphoreSlim _healthLimiter = new(20);
    private TimeSpan _catalogInterval = TimeSpan.FromMinutes(15);
    private TimeSpan _healthInterval = TimeSpan.FromSeconds(60);
    private CancellationToken _stoppingToken;
    private bool _started;
    private string? _selectedCountry;
    private string? _activeCountry;

    public CatalogUpdateService(
        V2NodesCatalogProvider provider,
        IServerHealthChecker healthChecker,
        ISettingsService settingsService,
        ILogger<CatalogUpdateService> logger,
        int? catalogParallelism = null,
        TimeSpan? catalogInterval = null,
        TimeSpan? healthInterval = null)
    {
        _provider = provider;
        _healthChecker = healthChecker;
        _settingsService = settingsService;
        _logger = logger;
        _catalogParallelism = catalogParallelism ?? 4;
        _catalogIntervalOverride = catalogInterval;
        _healthIntervalOverride = healthInterval;
    }

    /// <summary>Событие для UI: список серверов страны изменился после проверок.</summary>
    public event EventHandler<string>? CountryHealthChanged;

    /// <summary>Событие для UI: проход по стране завершён — известен и список, и результаты проверок.</summary>
    public event EventHandler<CountryCheckResult>? CountryCheckCompleted;

    public void SetSelectedCountry(string? countryCode)
    {
        if (countryCode is null || !CountryCatalog.IsSupported(countryCode))
        {
            return;
        }

        string? previous;
        lock (_stateGate)
        {
            previous = _selectedCountry;
            _selectedCountry = countryCode;
            TouchRecent(countryCode);
        }

        // Серверы только что выбранной страны проверяются сразу, а не следующим тиком (до 60 с).
        if (!string.Equals(previous, countryCode, StringComparison.OrdinalIgnoreCase))
        {
            _ = RefreshSelectedCountryAsync(countryCode);
        }
    }

    public void SetActiveCountry(string? countryCode)
    {
        lock (_stateGate)
        {
            _activeCountry = CountryCatalog.IsSupported(countryCode ?? string.Empty) ? countryCode : null;
        }
    }

    /// <summary>Внеплановый проход по запросу пользователя («Повторить»); не параллелен фоновым циклам.</summary>
    public async Task RefreshNowAsync(CancellationToken cancellationToken = default)
    {
        await RunCatalogCycleExclusiveAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = await _settingsService.LoadAsync(stoppingToken);
        _catalogInterval = _catalogIntervalOverride ?? TimeSpan.FromMinutes(settings.CatalogRefreshMinutes);
        _healthInterval = _healthIntervalOverride ?? TimeSpan.FromSeconds(settings.LatencyRefreshSeconds);
        var catalogLimiter = new SemaphoreSlim(_catalogParallelism);
        var healthLimiter = new SemaphoreSlim(settings.MaxConcurrentChecks);

        lock (_stateGate)
        {
            // Стартовая страна — последняя выбранная пользователем (ТЗ §13.1).
            if (_selectedCountry is null
                && settings.LastCountryCode is { Length: > 0 } last
                && CountryCatalog.IsSupported(last))
            {
                _selectedCountry = last;
                TouchRecent(last);
            }
        }

        _provider.LoadDiskCache();

        _catalogLimiter = catalogLimiter;
        _healthLimiter = healthLimiter;
        lock (_stateGate)
        {
            _stoppingToken = stoppingToken;
            _started = true;
        }

        // Первичный проход — сразу после старта, выбранная страна впереди (ТЗ §7.1).
        await RunCatalogCycleExclusiveAsync(stoppingToken).ConfigureAwait(false);

        using var catalogTimer = new PeriodicTimer(_catalogInterval);
        using var healthTimer = new PeriodicTimer(_healthInterval);
        var catalogTask = RunTimerLoopAsync(catalogTimer, () => RunCatalogCycleExclusiveAsync(stoppingToken), stoppingToken);
        var healthTask = RunTimerLoopAsync(healthTimer, () => RunHealthCycleAsync(stoppingToken), stoppingToken);
        await Task.WhenAll(catalogTask, healthTask).ConfigureAwait(false);
    }

    private async Task RunTimerLoopAsync(PeriodicTimer timer, Func<Task> action, CancellationToken cancellationToken)
    {
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background cycle failed");
            }
        }
    }

    private async Task RunCatalogCycleExclusiveAsync(CancellationToken cancellationToken)
    {
        await _cycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RunCatalogCycleAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _cycleGate.Release();
        }
    }

    private async Task RunCatalogCycleAsync(CancellationToken cancellationToken)
    {
        var refreshTasks = CountriesByPriority().Select(pair => RefreshCountryAsync(pair.CountryCode, cancellationToken));
        await Task.WhenAll(refreshTasks).ConfigureAwait(false);
    }

    private async Task RefreshCountryAsync(string countryCode, CancellationToken cancellationToken)
    {
        var countryGate = _countryCycleGates.GetOrAdd(countryCode, _ => new SemaphoreSlim(1, 1));
        await countryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var refreshFailed = false;
            await _catalogLimiter.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _provider.RefreshAsync(countryCode, cancellationToken).ConfigureAwait(false);
                _logger.LogDebug("Catalog refreshed for {Country}", countryCode);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Одна недоступная страна (в том числе сетевой сбой мимо VpnException) не должна
                // останавливать проход по остальным.
                refreshFailed = true;
                var reason = ex is VpnException vpnException ? vpnException.Error.Code.ToString() : ex.GetType().Name;
                _logger.LogWarning("Catalog refresh for {Country} failed: {Reason}", countryCode, reason);
            }
            finally
            {
                _catalogLimiter.Release();
            }

            await CheckCountryCoreAsync(countryCode, refreshFailed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            countryGate.Release();
        }
    }

    private async Task RefreshSelectedCountryAsync(string countryCode)
    {
        CancellationToken token;
        lock (_stateGate)
        {
            if (!_started || !string.Equals(_selectedCountry, countryCode, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            token = _stoppingToken;
        }

        try
        {
            await RefreshCountryAsync(countryCode, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Причина уже в журнале (RefreshCountryAsync); повторный проход по таймеру её исправит.
            _logger.LogDebug("Immediate refresh for {Country} did not complete: {Reason}", countryCode, ex.GetType().Name);
        }
    }

    private async Task RunHealthCycleAsync(CancellationToken cancellationToken)
    {
        foreach (var (countryCode, _) in CountriesByPriority())
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (!_provider.TryGetCachedServers(countryCode, out _))
            {
                continue;
            }

            await CheckCountryAsync(countryCode, refreshFailed: false, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Проверяет «созревшие» серверы страны и объявляет итог прохода.</summary>
    private async Task CheckCountryAsync(string countryCode, bool refreshFailed, CancellationToken cancellationToken)
    {
        var countryGate = _countryCycleGates.GetOrAdd(countryCode, _ => new SemaphoreSlim(1, 1));
        await countryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await CheckCountryCoreAsync(countryCode, refreshFailed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            countryGate.Release();
        }
    }

    private async Task CheckCountryCoreAsync(string countryCode, bool refreshFailed, CancellationToken cancellationToken)
    {
        var servers = _provider.TryGetCachedServers(countryCode, out var cached) ? cached : [];
        try
        {
            var due = IsPriorityCountry(countryCode) ? _healthInterval : _catalogInterval;
            var checks = servers
                .Where(server => IsDue(server, due))
                .Select(server => CheckServerAsync(server, countryCode, cancellationToken));
            await Task.WhenAll(checks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Health checks for {Country} did not complete", countryCode);
        }

        var available = servers.Count(server => server.IsAvailable);
        CountryCheckCompleted?.Invoke(this, new CountryCheckResult(countryCode, servers.Count, available, refreshFailed));
    }

    private async Task CheckServerAsync(VpnServer server, string countryCode, CancellationToken cancellationToken)
    {
        await _healthLimiter.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await _healthChecker.CheckAvailabilityAsync(server, cancellationToken).ConfigureAwait(false);
            server.LastCheckedAt = result.CheckedAt;

            if (result.Availability == ServerAvailability.Available)
            {
                server.ConsecutiveFailures = 0;
                server.IsAvailable = true;
                server.LastSuccessfulCheckAt = result.CheckedAt;
                if (result.LatencyMs is int ms)
                {
                    server.LatencyMs = SmoothedLatency(server.Id, ms);
                }
            }
            else if (result.Availability == ServerAvailability.Unavailable)
            {
                server.ConsecutiveFailures++;
                if (server.ConsecutiveFailures >= 2)
                {
                    server.IsAvailable = false;
                    server.LatencyMs = null;
                }
            }

            CountryHealthChanged?.Invoke(this, countryCode);
        }
        finally
        {
            _healthLimiter.Release();
        }
    }

    private static bool IsDue(VpnServer server, TimeSpan due)
        => server.LastCheckedAt is null || DateTimeOffset.UtcNow - server.LastCheckedAt >= due;

    private int SmoothedLatency(string serverId, int sampleMs)
    {
        var samples = _latencySamples.GetOrAdd(serverId, _ => new Queue<int>(3));
        lock (samples)
        {
            samples.Enqueue(sampleMs);
            while (samples.Count > 3)
            {
                samples.Dequeue();
            }

            var sorted = samples.ToArray();
            Array.Sort(sorted);
            return sorted[(sorted.Length - 1) / 2];
        }
    }

    private bool IsPriorityCountry(string countryCode)
    {
        lock (_stateGate)
        {
            return string.Equals(_selectedCountry, countryCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(_activeCountry, countryCode, StringComparison.OrdinalIgnoreCase)
                || _recentCountries.Contains(countryCode);
        }
    }

    private IEnumerable<(string CountryCode, bool IsPriority)> CountriesByPriority()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? selected;
        string? active;
        List<string> recent;
        lock (_stateGate)
        {
            selected = _selectedCountry;
            active = _activeCountry;
            recent = [.. _recentCountries];
        }

        foreach (var priority in new[] { selected, active }.Concat(recent))
        {
            if (priority is not null && seen.Add(priority))
            {
                yield return (priority, IsPriority: true);
            }
        }

        foreach (var country in PopularCountries)
        {
            if (CountryCatalog.IsSupported(country) && seen.Add(country))
            {
                yield return (country, IsPriority: false);
            }
        }

        foreach (var country in CountryCatalog.All)
        {
            if (seen.Add(country.Code))
            {
                yield return (country.Code, IsPriority: false);
            }
        }
    }

    private void TouchRecent(string countryCode)
    {
        var node = _recentCountries.Find(countryCode);
        if (node is not null)
        {
            _recentCountries.Remove(node);
        }

        _recentCountries.AddFirst(countryCode);
        while (_recentCountries.Count > RecentCountriesLimit)
        {
            _recentCountries.RemoveLast();
        }
    }
}
