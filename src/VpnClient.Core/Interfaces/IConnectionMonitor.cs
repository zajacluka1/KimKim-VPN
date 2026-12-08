namespace VpnClient.Core.Interfaces;

/// <summary>Мониторинг активного туннеля (ТЗ §11): состояние движка, сети через туннель, DNS.</summary>
public interface IConnectionMonitor
{
    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}
