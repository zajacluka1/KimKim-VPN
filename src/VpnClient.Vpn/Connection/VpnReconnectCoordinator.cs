using Microsoft.Extensions.Logging;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Vpn.Connection;

/// <summary>
/// Дополнительные сигналы явного пользовательского намерения. Автовосстановление
/// должно отменяться до того, как ручная операция начнёт ждать менеджерский gate.
/// </summary>
public interface IUserIntentAwareVpnConnectionManager
{
    event EventHandler? ConnectRequested;
    event EventHandler? DisconnectRequested;
}

public sealed class VpnReconnectCoordinator : IDisposable
{
    private static readonly TimeSpan[] DefaultBackoff =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60),
    ];

    private readonly IVpnConnectionManager _manager;
    private readonly Func<VpnServer?> _nextServerProvider;
    private readonly Func<VpnServer?, IReadOnlySet<string>, VpnServer?>? _failoverServerProvider;
    private readonly ILogger<VpnReconnectCoordinator> _logger;
    private readonly TimeSpan[] _backoff;
    private readonly int _maxAttempts;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly object _recoverySync = new();
    private readonly IUserIntentAwareVpnConnectionManager? _intentSource;
    private readonly VpnConnectionManager? _serviceManager;
    private CancellationTokenSource? _activeRecovery;
    private TaskCompletionSource? _activeRecoveryCompleted;
    private TaskCompletionSource _handoffSignal =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private VpnServer? _lastRecoveryServer;
    private int _signalPending;
    private int _userDisconnected;
    private int _enabled = 1;
    private int _disposed;

    public VpnReconnectCoordinator(
        IVpnConnectionManager manager,
        Func<VpnServer?> nextServerProvider,
        ILogger<VpnReconnectCoordinator> logger,
        int maxAttempts = 10,
        TimeSpan[]? backoffOverride = null,
        Func<VpnServer?, IReadOnlySet<string>, VpnServer?>? failoverServerProvider = null)
    {
        _manager = manager;
        _nextServerProvider = nextServerProvider;
        _failoverServerProvider = failoverServerProvider;
        _logger = logger;
        _backoff = backoffOverride ?? DefaultBackoff;
        _maxAttempts = Math.Max(1, maxAttempts);
        _lifetimeToken = _lifetime.Token;
        _serviceManager = manager as VpnConnectionManager;
        _lastRecoveryServer = manager.CurrentServer;

        if (_serviceManager is not null)
        {
            _serviceManager.State.StateChanged += OnManagerStateChanged;
        }

        _intentSource = manager as IUserIntentAwareVpnConnectionManager;
        if (_intentSource is not null)
        {
            _intentSource.ConnectRequested += OnUserConnectRequested;
            _intentSource.DisconnectRequested += OnUserDisconnectRequested;
        }
    }

    /// <summary>Сигналы потери канала схлопываются, но не теряются во время работающего цикла.</summary>
    /// <summary>The last known connected server retained while a failed reconnect clears CurrentServer.</summary>
    public VpnServer? LastRecoveryServer => GetLastRecoveryServer();

    public void OnLinkLost()
    {
        if (Volatile.Read(ref _disposed) != 0
            || Volatile.Read(ref _userDisconnected) != 0)
        {
            return;
        }

        if (Volatile.Read(ref _enabled) == 0)
        {
            // Remember a link-loss event while the GUI owns recovery. The service
            // can take over if the GUI session disappears before recovery succeeds.
            Interlocked.Exchange(ref _signalPending, 1);
            return;
        }

        Interlocked.Exchange(ref _signalPending, 1);
        // Закрывает гонку, когда Disconnect приходит между первой проверкой и
        // публикацией сигнала от уже поставленного в очередь события монитора.
        if (Volatile.Read(ref _userDisconnected) != 0)
        {
            Interlocked.Exchange(ref _signalPending, 0);
            return;
        }

        _ = ReconnectLoopAsync();
    }

    /// <summary>
    /// Lets the IPC host transfer reconnect ownership between the service and its GUI.
    /// The service remains the fallback owner when the GUI pipe session disappears.
    /// </summary>
    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Task? activeRecoveryTask = null;
        lock (_recoverySync)
        {
            if (!enabled)
            {
                Volatile.Write(ref _enabled, 0);
                _handoffSignal.TrySetResult();
                _lastRecoveryServer = _manager.CurrentServer ?? _lastRecoveryServer;
                if (_activeRecovery is not null)
                {
                    activeRecoveryTask = _activeRecoveryCompleted?.Task;
                    if (Volatile.Read(ref _userDisconnected) == 0)
                    {
                        Interlocked.Exchange(ref _signalPending, 1);
                    }
                }
            }
            else
            {
                if (Volatile.Read(ref _enabled) == 0)
                {
                    _handoffSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                Volatile.Write(ref _enabled, 1);
            }
        }

        if (!enabled)
        {
            // Drain the current service recovery operation before the GUI starts
            // issuing commands through IPC. Backoff waits are interrupted by the
            // handoff signal, but a manager operation is allowed to finish cleanly.
            if (activeRecoveryTask is not null)
            {
                await activeRecoveryTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        if (Volatile.Read(ref _userDisconnected) != 0)
        {
            Interlocked.Exchange(ref _signalPending, 0);
            return;
        }

        var state = await _manager.GetConnectionStateAsync(cancellationToken).ConfigureAwait(false);
        while (state is VpnConnectionState.Preparing
            or VpnConnectionState.Connecting
            or VpnConnectionState.Disconnecting)
        {
            // A GUI-owned Reconnect command may still be running with the
            // service lifetime token after its IPC session has closed.
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
            state = await _manager.GetConnectionStateAsync(cancellationToken).ConfigureAwait(false);
        }

        var pendingSignal = Volatile.Read(ref _signalPending) != 0;
        if (state == VpnConnectionState.Connected)
        {
            Interlocked.Exchange(ref _signalPending, 0);
            return;
        }

        if (pendingSignal || state is VpnConnectionState.Error or VpnConnectionState.Reconnecting)
        {
            Interlocked.Exchange(ref _signalPending, 0);
            OnLinkLost();
        }
    }

    private void OnUserDisconnectRequested(object? sender, EventArgs e)
    {
        Volatile.Write(ref _userDisconnected, 1);
        SetLastRecoveryServer(null);
        CancelActiveRecovery();
    }

    private void OnUserConnectRequested(object? sender, EventArgs e)
    {
        // A new manual Connect supersedes any previous recovery target and retry.
        // Automatic recovery uses the distinct Reconnect IPC command and does not
        // raise this user-intent event on the service side.
        Volatile.Write(ref _userDisconnected, 0);
        SetLastRecoveryServer(null);
        CancelActiveRecovery();
    }

    private void OnManagerStateChanged(object? sender, VpnConnectionState state)
    {
        if (state == VpnConnectionState.Connected && _manager.CurrentServer is { } server)
        {
            SetLastRecoveryServer(server);
        }
    }

    private void SetLastRecoveryServer(VpnServer? server)
    {
        lock (_recoverySync)
        {
            _lastRecoveryServer = server;
        }
    }

    private VpnServer? GetLastRecoveryServer()
    {
        lock (_recoverySync)
        {
            return _lastRecoveryServer;
        }
    }

    private void CancelActiveRecovery()
    {
        Interlocked.Exchange(ref _signalPending, 0);

        CancellationTokenSource? active;
        lock (_recoverySync)
        {
            active = _activeRecovery;
        }

        // Cancellation callbacks may resume the recovery loop. Invoke them outside
        // _recoverySync so its finally block can clear the active source without deadlock.
        try
        {
            active?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The recovery completed between taking the snapshot and cancelling it.
        }
    }

    private async Task ReconnectLoopAsync()
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        using var recovery = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        var recoveryCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_recoverySync)
        {
            _activeRecovery = recovery;
            _activeRecoveryCompleted = recoveryCompleted;
            if (Volatile.Read(ref _userDisconnected) != 0)
            {
                recovery.Cancel();
            }
        }

        try
        {
            while (!recovery.IsCancellationRequested && Volatile.Read(ref _enabled) != 0)
            {
                Interlocked.Exchange(ref _signalPending, 0);
                if (await ReconnectUntilStableAsync(recovery.Token).ConfigureAwait(false))
                {
                    if (Interlocked.Exchange(ref _signalPending, 0) == 0)
                    {
                        return;
                    }
                }
                else
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (recovery.IsCancellationRequested)
        {
            // Ручное Disconnect/Connect или завершение приложения отменили retry.
        }
        finally
        {
            lock (_recoverySync)
            {
                if (ReferenceEquals(_activeRecovery, recovery))
                {
                    _activeRecovery = null;
                    _activeRecoveryCompleted = null;
                }
            }

            _gate.Release();
            recoveryCompleted.TrySetResult();
            if (Volatile.Read(ref _disposed) == 0
                && Volatile.Read(ref _enabled) != 0
                && Volatile.Read(ref _userDisconnected) == 0
                && Volatile.Read(ref _signalPending) != 0)
            {
                _ = ReconnectLoopAsync();
            }
        }
    }

    private async Task<bool> ReconnectUntilStableAsync(CancellationToken cancellationToken)
    {
        // The real manager clears CurrentServer after a failed reconnect. Keep the
        // original target so later attempts do not accidentally terminate without a server.
        var target = _manager.CurrentServer ?? GetLastRecoveryServer();
        if (target is not null)
        {
            SetLastRecoveryServer(target);
        }
        var attemptedServerIds = new HashSet<string>(StringComparer.Ordinal);
        if (target is not null)
        {
            attemptedServerIds.Add(target.Id);
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            for (var attempt = 1; attempt <= _maxAttempts; attempt++)
            {
                if (!await WaitForBackoffOrHandoffAsync(DelayFor(attempt), cancellationToken).ConfigureAwait(false))
                {
                    return false; // Recovery ownership was transferred while waiting to retry.
                }

                if (Volatile.Read(ref _enabled) == 0)
                {
                    return false;
                }

                var connectionState = await _manager.GetConnectionStateAsync(cancellationToken).ConfigureAwait(false);
                if (connectionState == VpnConnectionState.Disconnected
                    && (Volatile.Read(ref _userDisconnected) != 0
                        || (_manager.CurrentServer ?? GetLastRecoveryServer()) is null))
                {
                    return false; // Respect explicit user intent; do not invent a reconnect target.
                }

                if (connectionState is VpnConnectionState.Preparing
                    or VpnConnectionState.Connecting
                    or VpnConnectionState.Disconnecting)
                {
                    // Another owner may still be completing an operation after IPC
                    // session loss. Observe it on the next backoff tick instead of
                    // queuing a duplicate reconnect behind the manager gate.
                    continue;
                }

                // Preserve the original target after a failed attempt clears CurrentServer.
                var explicitlyProvided = _nextServerProvider();
                if (explicitlyProvided is not null)
                {
                    target = explicitlyProvided;
                    attemptedServerIds.Add(target.Id);
                }
                else if (attempt > 1 && _failoverServerProvider is not null)
                {
                    var alternative = _failoverServerProvider(target, attemptedServerIds);
                    if (alternative is not null && attemptedServerIds.Add(alternative.Id))
                    {
                        target = alternative;
                    }
                }

                target ??= _manager.CurrentServer ?? GetLastRecoveryServer();
                if (target is null)
                {
                    return false;
                }

                SetLastRecoveryServer(target);

                try
                {
                    await _manager.ReconnectAsync(target, cancellationToken).ConfigureAwait(false);
                    if (await _manager.GetConnectionStateAsync(cancellationToken).ConfigureAwait(false)
                        == VpnConnectionState.Connected)
                    {
                        _logger.LogInformation("Reconnected to {ServerId} after {Attempt} attempt(s)", target.Id, attempt);
                        return true;
                    }

                    if (Volatile.Read(ref _enabled) == 0)
                    {
                        return false;
                    }
                }
                catch (VpnException ex)
                {
                    _logger.LogWarning("Reconnect attempt {Attempt}/{Max} to {ServerId} failed: {Code}",
                        attempt, _maxAttempts, target.Id, ex.Error.Code);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unexpected reconnect failure on attempt {Attempt}/{Max} to {ServerId}",
                        attempt, _maxAttempts, target.Id);
                }
            }

            _logger.LogError("Reconnect attempts exhausted ({Max}); next retry round in 60 seconds", _maxAttempts);
            if (!await WaitForBackoffOrHandoffAsync(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return false;
    }

    private async Task<bool> WaitForBackoffOrHandoffAsync(
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        Task handoffTask;
        lock (_recoverySync)
        {
            handoffTask = _handoffSignal.Task;
        }

        var delayTask = Task.Delay(delay, cancellationToken);
        var completed = await Task.WhenAny(delayTask, handoffTask).ConfigureAwait(false);
        if (completed != delayTask)
        {
            return false;
        }

        await delayTask.ConfigureAwait(false);
        return Volatile.Read(ref _enabled) != 0;
    }

    private TimeSpan DelayFor(int attempt) => _backoff[Math.Min(attempt - 1, _backoff.Length - 1)];

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_intentSource is not null)
        {
            _intentSource.ConnectRequested -= OnUserConnectRequested;
            _intentSource.DisconnectRequested -= OnUserDisconnectRequested;
        }

        if (_serviceManager is not null)
        {
            _serviceManager.State.StateChanged -= OnManagerStateChanged;
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
