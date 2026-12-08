using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;

namespace VpnClient.Vpn.Connection;

/// <summary>
/// Делегирует текущему менеджеру; позволяет синхронно стартовать с локальным
/// стеком и прозрачно перейти на службу, когда IPC-канал подтвердится.
/// Смена активного менеджера — только в состоянии Disconnected/Error.
/// </summary>
public sealed class ConnectionManagerRouter : IVpnConnectionManager
{
    private readonly object _gate = new();
    private IVpnConnectionManager _current;
    private IVpnConnectionManager? _deferred;

    public ConnectionManagerRouter(IVpnConnectionManager fallback) => _current = fallback;

    public IVpnConnectionManager Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public VpnServer? CurrentServer => Current.CurrentServer;

    /// <summary>Отложенный переход: применится при первом отключении.</summary>
    public void DeferUpgrade(IVpnConnectionManager replacement)
    {
        lock (_gate)
        {
            _deferred = replacement;
        }
    }

    public async Task<bool> TryUpgradeAsync(IVpnConnectionManager replacement)
    {
        var state = await Current.GetConnectionStateAsync();
        lock (_gate)
        {
            if (ReferenceEquals(_current, replacement))
            {
                return true;
            }
        }

        if (state is not (VpnConnectionState.Disconnected or VpnConnectionState.Error))
        {
            return false; // подключены локально — переключимся при следующем дисконнекте
        }

        lock (_gate)
        {
            _current = replacement;
            _deferred = null;
        }

        return true;
    }

    public Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
        => Current.ConnectAsync(server, cancellationToken);

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await Current.DisconnectAsync(cancellationToken);
        IVpnConnectionManager? pending;
        lock (_gate)
        {
            pending = _deferred;
        }

        if (pending is not null)
        {
            await TryUpgradeAsync(pending);
        }
    }

    public Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
        => Current.ReconnectAsync(server, cancellationToken);

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
        => Current.GetConnectionStateAsync(cancellationToken);

    public Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default)
        => Current.GetConnectionStatisticsAsync(cancellationToken);
}
