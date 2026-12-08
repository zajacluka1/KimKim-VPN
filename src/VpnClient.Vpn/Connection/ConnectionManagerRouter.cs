using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Vpn.Connection;

/// <summary>Менеджер, который должен принимать состояние/события только когда выбран роутером.</summary>
public interface IConnectionManagerActivation
{
    void SetActive(bool active);
}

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

    public void DeferUpgrade(IVpnConnectionManager replacement)
    {
        IVpnConnectionManager? previous;
        lock (_gate)
        {
            previous = _deferred;
            _deferred = replacement;
        }

        if (!ReferenceEquals(previous, replacement))
        {
            (previous as IConnectionManagerActivation)?.SetActive(false);
            (previous as IDisposable)?.Dispose();
        }

        (replacement as IConnectionManagerActivation)?.SetActive(false);
    }

    public async Task<bool> TryUpgradeAsync(IVpnConnectionManager replacement)
    {
        var current = Current;
        if (ReferenceEquals(current, replacement))
        {
            return true;
        }

        var state = await current.GetConnectionStateAsync().ConfigureAwait(false);
        if (state is not (VpnConnectionState.Disconnected or VpnConnectionState.Error))
        {
            return false;
        }

        if (replacement is RemoteVpnConnectionManager remote)
        {
            // The local GUI may have restarted while the system service retained a tunnel.
            // Read the service's state before replacing the local state machine source.
            await remote.ResynchronizeAsync().ConfigureAwait(false);
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_current, current))
            {
                return false;
            }

            _current = replacement;
            _deferred = null;
        }

        (current as IConnectionManagerActivation)?.SetActive(false);
        (replacement as IConnectionManagerActivation)?.SetActive(true);
        return true;
    }

    public Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
        => Current.ConnectAsync(server, cancellationToken);

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await Current.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        IVpnConnectionManager? pending;
        lock (_gate)
        {
            pending = _deferred;
        }

        if (pending is not null)
        {
            await TryUpgradeAsync(pending).ConfigureAwait(false);
        }
    }

    public Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
        => Current.ReconnectAsync(server, cancellationToken);

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
        => Current.GetConnectionStateAsync(cancellationToken);

    public Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default)
        => Current.GetConnectionStatisticsAsync(cancellationToken);
}
