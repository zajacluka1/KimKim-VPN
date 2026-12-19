using System.Globalization;
using System.Text.RegularExpressions;
using VpnClient.Core;
using VpnClient.Core.Errors;

namespace VpnClient.Infrastructure.ServerCatalog;

/// <summary>
/// Ключ подписки: скрейпинг главной страницы, кэш на диске (TTL), seed из ТЗ.
/// Приоритет: память → свежий кэш → скрейпинг → устаревший кэш → seed.
/// Ключ не логируется (SecretScrubber) и не показывается в UI (ТЗ §5.2).
/// </summary>
public sealed partial class SubscriptionKeyProvider
{
    private const int MaxHomePageResponseBytes = 1024 * 1024;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(12);

    private readonly HttpClient _http;
    private readonly V2NodesSourceConfig _config;
    private readonly string _cacheFilePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _memory;

    public SubscriptionKeyProvider(HttpClient http, V2NodesSourceConfig config, string cacheFilePath)
    {
        _http = http;
        _config = config;
        _cacheFilePath = cacheFilePath;
    }

    public async Task<string> GetKeyAsync(CancellationToken cancellationToken = default)
    {
        if (_memory is { Length: > 0 } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_memory is { Length: > 0 } secondCheck)
            {
                return secondCheck;
            }

            var (staleKey, cachedAt) = ReadCache();
            if (staleKey is { Length: > 0 } && DateTimeOffset.UtcNow - cachedAt < CacheTtl)
            {
                _memory = staleKey;
                return staleKey;
            }

            var scraped = await TryScrapeAsync(cancellationToken);
            if (scraped is { Length: > 0 } fresh)
            {
                WriteCache(fresh);
                _memory = fresh;
                return fresh;
            }

            if (staleKey is { Length: > 0 } fallback)
            {
                _memory = fallback;
                return fallback;
            }

            if (!string.IsNullOrEmpty(_config.SeedKey))
            {
                _memory = _config.SeedKey;
                return _config.SeedKey;
            }

            throw new VpnException(new VpnError(
                VpnErrorCode.SourceUnavailable,
                "Server source is unavailable",
                "Failed to obtain subscription key: scraping failed, no cache, no seed",
                isRetryable: true));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Сброс при признаках устаревшего ключа (HTTP 403 от подписки).</summary>
    public void Invalidate()
    {
        _memory = null;
        try
        {
            File.Delete(_cacheFilePath);
        }
        catch (IOException)
        {
        }
    }

    [GeneratedRegex("""<input[^>]*id="subscription"[^>]*>""")]
    private static partial Regex SubscriptionInputRegex();

    [GeneratedRegex("""key=([A-Za-z0-9]+)""")]
    private static partial Regex KeyRegex();

    private async Task<string?> TryScrapeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _config.HomePageUrl);
            request.Headers.UserAgent.ParseAdd(_config.UserAgent);
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var html = await BoundedHttpContentReader.ReadUtf8Async(
                response.Content,
                MaxHomePageResponseBytes,
                cancellationToken);
            var input = SubscriptionInputRegex().Match(html);
            if (!input.Success)
            {
                return null;
            }

            var key = KeyRegex().Match(input.Value).Groups[1].Value;
            return key.Length == 0 ? null : key;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            return null;
        }
    }

    private (string? Key, DateTimeOffset CachedAt) ReadCache()
    {
        try
        {
            if (!File.Exists(_cacheFilePath))
            {
                return (null, DateTimeOffset.MinValue);
            }

            var lines = File.ReadAllLines(_cacheFilePath);
            if (lines.Length < 2 || !DateTimeOffset.TryParse(lines[0], null, DateTimeStyles.AssumeUniversal, out var at))
            {
                return (null, DateTimeOffset.MinValue);
            }

            return (lines[1], at);
        }
        catch (IOException)
        {
            return (null, DateTimeOffset.MinValue);
        }
    }

    private void WriteCache(string key)
    {
        try
        {
            var directory = Path.GetDirectoryName(_cacheFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllLines(_cacheFilePath, [DateTimeOffset.UtcNow.ToString("O"), key]);
        }
        catch (IOException)
        {
            // Кэш не критичен: следующий запуск просто перескрейпит.
        }
    }
}
