using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

/// <summary>Адаптер конкретного VPN-движка (sing-box) за интерфейсом менеджера.</summary>
public interface IVpnEngineAdapter
{
    Task StartAsync(VpnServerConfiguration configuration, CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    Task<bool> IsRunningAsync(CancellationToken cancellationToken = default);
}
