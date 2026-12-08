using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

/// <summary>Проверка доступности и задержки (ТЗ §7.3). Реализация различает ICMP/TCP/протокольную проверки.</summary>
public interface IServerHealthChecker
{
    Task<ServerHealthResult> CheckAvailabilityAsync(VpnServer server, CancellationToken cancellationToken = default);

    Task<int?> MeasureLatencyAsync(VpnServer server, CancellationToken cancellationToken = default);
}
