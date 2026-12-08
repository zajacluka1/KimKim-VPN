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
public sealed class ConnectionManagerRouter : IVpnConnectionManager, IUserIntentAwareVpnConnectionManager
{
    private readonly object _gate = new();
    // Все операции, способные менять туннель или выбранный backend, проходят
    // через один async gate. Иначе Connect мог бы начаться на старом backend
    // после проверки состояния, но до commit переключения.
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private IVpnConnectionManager _current;
    private IVpnConnectionManager? _deferred;

    public ConnectionManagerRouter(IVpnConnectionManager fallback) => _current = fallback;

    public event EventHandler? ConnectRequested;
    public event EventHandler? DisconnectRequested;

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
        bool alreadyCurrent;
        lock (_gate)
        {
            alreadyCurrent = ReferenceEquals(_current, replacement);
            previous = _deferred;
            _deferred = alreadyCurrent ? null : replacement;
        }

        if (previous is not null && !ReferenceEquals(previous, replacement))
        {
            (previous as IConnectionManagerActivation)?.SetActive(false);
            (previous as IDisposable)?.Dispose();
        }

        if (!alreadyCurrent)
        {
            (replacement as IConnectionManagerActivation)?.SetActive(false);
        }
    }

    public async Task<bool> TryUpgradeAsync(IVpnConnectionManager replacement)
    {
        await _operationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await TryUpgradeCoreAsync(replacement).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<bool> TryUpgradeCoreAsync(IVpnConnectionManager replacement)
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

        // Re-read immediately before commit. The operation gate prevents router-driven
        // Connect/Disconnect/Reconnect from racing this check and the backend swap.
        state = await current.GetConnectionStateAsync().ConfigureAwait(false);
        if (state is not (VpnConnectionState.Disconnected or VpnConnectionState.Error))
        {
            return false;
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_current, current))
            {
                return false;
            }

            _current = replacement;
            if (ReferenceEquals(_deferred, replacement))
            {
                _deferred = null;
            }
        }

        (current as IConnectionManagerActivation)?.SetActive(false);
        (replacement as IConnectionManagerActivation)?.SetActive(true);
        return true;
    }

    public async Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        // Publish intent before waiting for the router gate so it can cancel an
        // automatic reconnect that is currently holding the underlying manager.
        ConnectRequested?.Invoke(this, EventArgs.Empty);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Current.ConnectAsync(server, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        // Manual disconnect has priority over automatic recovery, even when it
        // arrives while the recovery operation is waiting for the manager gate.
        DisconnectRequested?.Invoke(this, EventArgs.Empty);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Current.DisconnectAsync(cancellationToken).ConfigureAwait(false);

            IVpnConnectionManager? pending;
            lock (_gate)
            {
                pending = _deferred;
            }

            if (pending is not null)
            {
                // Already owns _operationGate; call the core method to avoid re-entry.
                await TryUpgradeCoreAsync(pending).ConfigureAwait(false);
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Current.ReconnectAsync(server, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
        => Current.GetConnectionStateAsync(cancellationToken);

    public Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default)
        => Current.GetConnectionStatisticsAsync(cancellationToken);
}
