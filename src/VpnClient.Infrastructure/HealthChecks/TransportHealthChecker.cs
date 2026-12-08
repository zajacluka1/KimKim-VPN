using System.Net.NetworkInformation;
using System.Net.Sockets;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.HealthChecks;

/// <summary>
/// Проверка доступности TCP-подключением (авторитетная) с ICMP-пробой задержки:
/// ICMP не отвечает за доступность — только за отображение задержки (ТЗ §7.3/§7.5).
/// Вывод этапа 1: TCP-доступность необходима, но не достаточна — финальная
/// верификация выполняется реальным подключением.
/// </summary>
public sealed class TransportHealthChecker(TimeSpan timeout) : IServerHealthChecker
{
    public async Task<ServerHealthResult> CheckAvailabilityAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        var (ok, elapsedMs) = await TryConnectAsync(server, cancellationToken);
        var latency = ok
            ? await TryIcmpAsync(server) ?? elapsedMs
            : null;

        return new ServerHealthResult(
            ok ? ServerAvailability.Available : ServerAvailability.Unavailable,
            latency,
            ok ? null : "tcp-connect-failed",
            DateTimeOffset.UtcNow,
            HealthCheckType.Tcp);
    }

    public async Task<int?> MeasureLatencyAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        var icmp = await TryIcmpAsync(server);
        if (icmp is int ms)
        {
            return ms;
        }

        var (ok, elapsedMs) = await TryConnectAsync(server, cancellationToken);
        return ok ? elapsedMs : null;
    }

    private async Task<int?> TryIcmpAsync(VpnServer server)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(server.Host, (int)Math.Min(timeout.TotalMilliseconds, int.MaxValue));
            return reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : null;
        }
        catch (Exception ex) when (ex is PingException or SocketException or OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<(bool Ok, int? ElapsedMs)> TryConnectAsync(VpnServer server, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        using var tcp = new TcpClient();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await tcp.ConnectAsync(server.Host, server.Port, timeoutCts.Token);
            stopwatch.Stop();
            return (true, (int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue));
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            stopwatch.Stop();
            return (false, null);
        }
    }
}
