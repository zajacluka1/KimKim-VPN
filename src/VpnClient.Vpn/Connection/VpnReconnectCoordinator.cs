using Microsoft.Extensions.Logging;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Vpn.Connection;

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
    private readonly ILogger<VpnReconnectCoordinator> _logger;
    private readonly TimeSpan[] _backoff;
    private readonly int _maxAttempts;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private int _signalPending;
    private int _disposed;

    public VpnReconnectCoordinator(
        IVpnConnectionManager manager,
        Func<VpnServer?> nextServerProvider,
        ILogger<VpnReconnectCoordinator> logger,
        int maxAttempts = 10,
        TimeSpan[]? backoffOverride = null)
    {
        _manager = manager;
        _nextServerProvider = nextServerProvider;
        _logger = logger;
        _backoff = backoffOverride ?? DefaultBackoff;
        _maxAttempts = Math.Max(1, maxAttempts);
    }

    /// <summary>Сигналы потери канала схлопываются, но не теряются во время работающего цикла.</summary>
    public void OnLinkLost()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref _signalPending, 1);
        _ = ReconnectLoopAsync();
    }

    private async Task ReconnectLoopAsync()
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                Interlocked.Exchange(ref _signalPending, 0);
                if (await ReconnectUntilStableAsync(_lifetime.Token).ConfigureAwait(false))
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
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        finally
        {
            _gate.Release();
            if (Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _signalPending) != 0)
            {
                _ = ReconnectLoopAsync();
            }
        }
    }

    private async Task<bool> ReconnectUntilStableAsync(CancellationToken cancellationToken)
    {
        // The real manager clears CurrentServer after a failed reconnect. Keep the
        // original target so later attempts do not accidentally terminate without a server.
        var originalServer = _manager.CurrentServer;

        while (!cancellationToken.IsCancellationRequested)
        {
            for (var attempt = 1; attempt <= _maxAttempts; attempt++)
            {
                await Task.Delay(DelayFor(attempt), cancellationToken).ConfigureAwait(false);

                if (await _manager.GetConnectionStateAsync(cancellationToken).ConfigureAwait(false)
                    == VpnConnectionState.Disconnected)
                {
                    return false; // Пользователь отключил VPN — не поднимаем его самопроизвольно.
                }

                var target = _nextServerProvider() ?? originalServer ?? _manager.CurrentServer;
                if (target is null)
                {
                    return false;
                }

                try
                {
                    await _manager.ReconnectAsync(target, cancellationToken).ConfigureAwait(false);
                    if (await _manager.GetConnectionStateAsync(cancellationToken).ConfigureAwait(false)
                        == VpnConnectionState.Connected)
                    {
                        _logger.LogInformation("Reconnected after {Attempt} attempt(s)", attempt);
                        return true;
                    }
                }
                catch (VpnException ex)
                {
                    _logger.LogWarning("Reconnect attempt {Attempt}/{Max} failed: {Code}",
                        attempt, _maxAttempts, ex.Error.Code);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unexpected reconnect failure on attempt {Attempt}/{Max}",
                        attempt, _maxAttempts);
                }
            }

            _logger.LogError("Reconnect attempts exhausted ({Max}); next retry round in 60 seconds", _maxAttempts);
            await Task.Delay(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    private TimeSpan DelayFor(int attempt) => _backoff[Math.Min(attempt - 1, _backoff.Length - 1)];

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
