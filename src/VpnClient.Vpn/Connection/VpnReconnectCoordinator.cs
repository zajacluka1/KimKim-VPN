using Microsoft.Extensions.Logging;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Vpn.Connection;

/// <summary>
/// Переподключение с нарастающими интервалами (ТЗ §9.5): 1/2/5/10/20/30/60 c,
/// ограниченное число попыток. В автоматическом режиме сервер для следующей
/// попытки выбирается провайдером (карантин текущего — ответственность каталога).
/// </summary>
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
        _maxAttempts = maxAttempts;
    }

    /// <summary>Точка входа от монитора/адаптера; параллельные вызовы схлопываются.</summary>
    public void OnLinkLost() => _ = ReconnectLoopAsync();

    private async Task ReconnectLoopAsync()
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            return; // цикл уже идёт
        }

        try
        {
            for (var attempt = 1; attempt <= _maxAttempts; attempt++)
            {
                await Task.Delay(DelayFor(attempt)).ConfigureAwait(false);

                var target = _nextServerProvider() ?? _manager.CurrentServer;
                if (target is null)
                {
                    return;
                }

                try
                {
                    await _manager.ReconnectAsync(target).ConfigureAwait(false);
                    if (await _manager.GetConnectionStateAsync().ConfigureAwait(false) == VpnConnectionState.Connected)
                    {
                        _logger.LogInformation("Reconnected after {Attempt} attempt(s)", attempt);
                        return;
                    }
                }
                catch (VpnException ex)
                {
                    _logger.LogWarning("Reconnect attempt {Attempt}/{Max} failed: {Code}", attempt, _maxAttempts, ex.Error.Code);
                }
            }

            _logger.LogError("Reconnect attempts exhausted ({Max})", _maxAttempts);
        }
        finally
        {
            _gate.Release();
        }
    }

    private TimeSpan DelayFor(int attempt) => _backoff[Math.Min(attempt - 1, _backoff.Length - 1)];

    public void Dispose() => _gate.Dispose();
}
