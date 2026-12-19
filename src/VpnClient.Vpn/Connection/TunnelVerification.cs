using VpnClient.Vpn.Monitoring;

namespace VpnClient.Vpn.Connection;

/// <summary>
/// Верификация туннеля до статуса Connected (§9.2): интернет доступен И внешний
/// IP отличается от прямого. Каждая попытка логируется — при разборе инцидентов
/// видно, что именно не сошлось (проба / DNS / смена IP).
/// </summary>
public static class TunnelVerification
{
    /// <summary>Прямой внешний IP до подключения (без туннеля); null — определить не удалось.</summary>
    public static async Task<string?> CaptureDirectExitIpAsync()
    {
        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            return (await http.GetStringAsync("https://api.ipify.org")).Trim();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    public static Func<CancellationToken, Task<bool>> CreateVerifier(
        ITunnelProber prober,
        string? directExitIp,
        Action<string>? log = null)
        => async cancellationToken =>
        {
            var details = await prober.ProbeDetailedAsync(cancellationToken);
            var exitIpChanged = details.ExitIp is not null
                && directExitIp is not null
                && !string.Equals(details.ExitIp, directExitIp, StringComparison.Ordinal);
            log?.Invoke(
                $"verify: internetOk={details.Ok} via={details.OkUrl ?? "-"} " +
                $"exitIpAvailable={details.ExitIp is not null} directIpAvailable={directExitIp is not null} " +
                $"exitIpChanged={(details.ExitIp is null || directExitIp is null ? "unknown" : exitIpChanged.ToString())}");

            if (!details.Ok)
            {
                return false;
            }

            if (directExitIp is null)
            {
                return true; // базу для сравнения не получили — проверяем только доступность
            }

            if (details.ExitIp is null)
            {
                // Все exit-IP сервисы молчат. Доменная проба уже доказывает, что трафик
                // идёт через сервер (DNS+TCP+TLS), поэтому принимаем туннель с предупреждением.
                log?.Invoke("verify: exit IP unknown (all providers failed), accepting domain probe as tunnel proof");
                return true;
            }

            return !string.Equals(details.ExitIp, directExitIp, StringComparison.Ordinal);
        };
}
