using System.Runtime.ExceptionServices;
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

    /// <summary>Removes and disposes a deferred backend that failed discovery or handover.</summary>
    public bool CancelDeferredUpgrade(IVpnConnectionManager replacement)
    {
        bool removed;
        lock (_gate)
        {
            removed = ReferenceEquals(_deferred, replacement);
            if (removed)
            {
                _deferred = null;
            }
        }

        if (removed)
        {
            (replacement as IConnectionManagerActivation)?.SetActive(false);
            (replacement as IDisposable)?.Dispose();
        }

        return removed;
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

        if (replacement is RemoteVpnConnectionManager remoteBackend)
        {
            // Transfer service reconnect ownership before publishing the new
            // backend as active. The service restores its own recovery on pipe close.
            await remoteBackend.ClaimRecoveryOwnershipAsync().ConfigureAwait(false);
        }

        IVpnConnectionManager? obsoleteDeferred;
        lock (_gate)
        {
            if (!ReferenceEquals(_current, current))
            {
                return false;
            }

            obsoleteDeferred = _deferred;
            _deferred = null;
            _current = replacement;
        }

        (current as IConnectionManagerActivation)?.SetActive(false);
        (replacement as IConnectionManagerActivation)?.SetActive(true);

        // A reconnect may replace a stale deferred manager created for an earlier
        // IPC session. Dispose it only after the new backend has committed.
        if (obsoleteDeferred is not null
            && !ReferenceEquals(obsoleteDeferred, replacement)
            && !ReferenceEquals(obsoleteDeferred, current))
        {
            (obsoleteDeferred as IConnectionManagerActivation)?.SetActive(false);
            (obsoleteDeferred as IDisposable)?.Dispose();
        }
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
            IVpnConnectionManager current;
            IVpnConnectionManager? pending;
            lock (_gate)
            {
                current = _current;
                pending = _deferred;
            }

            Exception? pendingFailure = null;
            if (pending is not null && !ReferenceEquals(pending, current))
            {
                // A deferred backend can already own a live system-service tunnel.
                // Manual Disconnect is global user intent: stop it before handing over.
                try
                {
                    await pending.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    pendingFailure = ex;
                }
            }

            Exception? currentFailure = null;
            try
            {
                await current.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                currentFailure = ex;
            }

            // Always make a best effort to stop both backends. Do not activate the
            // deferred one when its Disconnect failed, otherwise it may re-publish
            // Connected immediately after the user explicitly disconnected.
            if (pendingFailure is not null)
            {
                if (currentFailure is not null)
                {
                    pendingFailure.Data["CurrentBackendDisconnectFailure"] = currentFailure;
                }

                ExceptionDispatchInfo.Capture(pendingFailure).Throw();
            }

            if (currentFailure is not null)
            {
                ExceptionDispatchInfo.Capture(currentFailure).Throw();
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
