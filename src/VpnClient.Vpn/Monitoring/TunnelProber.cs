using VpnClient.Vpn.Engines;

namespace VpnClient.Vpn.Monitoring;

/// <summary>Проба интернета через туннель несколькими независимыми эндпоинтами (ТЗ §11).</summary>
public interface ITunnelProber
{
    Task<bool> ProbeAsync(CancellationToken cancellationToken = default);

    /// <summary>Внешний IP с учётом режима (Proxy — через socks, Tun — через системные маршруты); null — не удалось узнать.</summary>
    Task<string?> GetExitIpAsync(CancellationToken cancellationToken = default);

    /// <summary>Проба + внешний IP одним вызовом — для диагностики верификации.</summary>
    Task<ProbeDetails> ProbeDetailedAsync(CancellationToken cancellationToken = default);
}

/// <summary>Что именно удалось проверить: какой эндпоинт ответил и какой IP наружу.</summary>
public sealed record ProbeDetails(
    bool Ok,
    string? OkUrl,
    string? ExitIp)
{
    public static readonly ProbeDetails Failed = new(false, null, null);
}

/// <summary>
/// Проба с учётом режима: Proxy — через socks5 на локальный mixed-порт движка,
/// Tun — прямой запрос (трафик приложения уходит в туннель средствами ОС).
/// </summary>
public sealed class TunnelProber(Func<SingBoxRunSettings?> currentSettings) : ITunnelProber, IDisposable
{
    private sealed record ProbeUrl(string Url, bool RequireSuccessStatus);

    // Доменные эндпоинты требуют 2xx; IP-эндпоинт (без DNS) — любой HTTP-ответ:
    // сам факт ответа по голому адресу означает, что туннель и маршруты работают.
    private static readonly ProbeUrl[] ProbeUrls =
    [
        new("https://www.gstatic.com/generate_204", RequireSuccessStatus: true),
        new("https://cp.cloudflare.com/generate_204", RequireSuccessStatus: true),
        new("http://www.msftconnecttest.com/connecttest.txt", RequireSuccessStatus: true),
        new("http://204.79.197.200/", RequireSuccessStatus: false),
    ];

    // Пул exit-IP сервисов: на части серверов одиночный ipify таймаутится —
    // верификация не должна зависеть от одного стороннего хоста.
    private static readonly string[] ExitIpUrls =
    [
        "https://api.ipify.org",
        "https://icanhazip.com",
        "https://ipinfo.io/ip",
    ];

    private readonly HttpClient _directClient = new() { Timeout = TimeSpan.FromSeconds(5) };
    private HttpClient? _proxyClient;
    private int _proxyPort;

    public async Task<bool> ProbeAsync(CancellationToken cancellationToken = default)
        => (await ProbeDetailedAsync(cancellationToken)).Ok;

    public async Task<string?> GetExitIpAsync(CancellationToken cancellationToken = default)
    {
        var client = ClientForCurrentMode();
        if (client is null)
        {
            return null;
        }

        foreach (var url in ExitIpUrls)
        {
            try
            {
                var answer = (await client.GetStringAsync(url, cancellationToken)).Trim();
                if (System.Net.IPAddress.TryParse(answer.Split(' ', '\n')[0], out _))
                {
                    return answer.Split(' ', '\n')[0];
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
            }
        }

        return null;
    }

    public async Task<ProbeDetails> ProbeDetailedAsync(CancellationToken cancellationToken = default)
    {
        var client = ClientForCurrentMode();
        if (client is null)
        {
            return ProbeDetails.Failed;
        }

        string? okUrl = null;
        await Task.WhenAll(ProbeUrls.Select(async probe =>
        {
            try
            {
                using var response = await client.GetAsync(probe.Url, cancellationToken);
                var ok = probe.RequireSuccessStatus ? response.IsSuccessStatusCode : (int)response.StatusCode >= 100;
                if (ok)
                {
                    okUrl = probe.Url;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
            }
        }));

        if (okUrl is null)
        {
            return new ProbeDetails(false, null, null);
        }

        return new ProbeDetails(true, okUrl, await GetExitIpAsync(cancellationToken));
    }

    private HttpClient? ClientForCurrentMode()
    {
        var settings = currentSettings();
        if (settings is null)
        {
            return null;
        }

        return settings.Mode == SingBoxRunMode.Proxy
            ? GetProxyClient(settings.LocalProxyPort)
            : _directClient;
    }

    private HttpClient GetProxyClient(int port)
    {
        if (_proxyClient is not null && _proxyPort == port)
        {
            return _proxyClient;
        }

        _proxyClient?.Dispose();
        _proxyClient = new HttpClient(new System.Net.Http.SocketsHttpHandler
        {
            Proxy = new System.Net.WebProxy($"socks5://127.0.0.1:{port}"),
            UseProxy = true,
        })
        { Timeout = TimeSpan.FromSeconds(5) };
        _proxyPort = port;
        return _proxyClient;
    }

    public void Dispose()
    {
        _directClient.Dispose();
        _proxyClient?.Dispose();
    }
}
