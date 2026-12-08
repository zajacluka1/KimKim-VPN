using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public sealed record ConnectionStatistics(
    DateTimeOffset? ConnectedAt,
    long? BytesSent,
    long? BytesReceived);

/// <summary>Управление подключением; скрывает конкретный движок (ТЗ §9.1).</summary>
public interface IVpnConnectionManager
{
    /// <summary>Сервер активного соединения; null, когда отключены.</summary>
    VpnServer? CurrentServer { get; }

    Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default);

    /// <summary>Идемпотентна: повторный вызов без активного соединения — не ошибка (ТЗ §9.3).</summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default);

    Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default);

    Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default);
}
