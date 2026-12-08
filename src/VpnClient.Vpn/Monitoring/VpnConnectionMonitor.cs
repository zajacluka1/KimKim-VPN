using Microsoft.Extensions.Logging;
using VpnClient.Core.Interfaces;
using VpnClient.Vpn.Engines;

namespace VpnClient.Vpn.Monitoring;

/// <summary>
/// Монитор активного подключения (ТЗ §11): движок + clash_api + проба интернета
/// через туннель. Различает сценарии: движок умер («engine-not-running»),
/// clash_api не отвечает («clash-api-dead»), туннель есть но интернета нет
/// («tunnel-no-internet»), единичный сбой пробы (Unstable). Подтверждённый
/// сбой (две подряд неудачных проверки) → событие ConnectionLost.
/// </summary>
public sealed class VpnConnectionMonitor : IConnectionMonitor, IDisposable
{
    private const int FailureThreshold = 2;

    private readonly ISingBoxEngineController _engine;
    private readonly Func<SingBoxRunSettings?> _currentSettings;
    private readonly IClashApiClient _clash;
    private readonly ITunnelProber _prober;
    private readonly TimeSpan _interval;
    private readonly ILogger<VpnConnectionMonitor> _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private DateTimeOffset? _connectedSince;
    private int _engineLostStreak;
    private int _probeFailStreak;
    private bool _lostNotified;

    public VpnConnectionMonitor(
        ISingBoxEngineController engine,
        Func<SingBoxRunSettings?> currentSettings,
        IClashApiClient clash,
        ITunnelProber prober,
        TimeSpan interval,
        ILogger<VpnConnectionMonitor> logger)
    {
        _engine = engine;
        _currentSettings = currentSettings;
        _clash = clash;
        _prober = prober;
        _interval = interval;
        _logger = logger;
    }

    /// <summary>Снимок по итогам последнего цикла — источник статистики для GUI.</summary>
    public MonitorSnapshot? Last { get; private set; }

    public event EventHandler<MonitorSnapshot>? Snapshot;

    public event EventHandler? ConnectionLost;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_loop is not null)
            {
                return Task.CompletedTask;
            }

            _cts = new CancellationTokenSource();
            _connectedSince = DateTimeOffset.UtcNow;
            _engineLostStreak = 0;
            _probeFailStreak = 0;
            _lostNotified = false;
            _loop = Task.Run(() => LoopAsync(_cts.Token));
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? loop;
        lock (_gate)
        {
            if (_cts is null)
            {
                return;
            }

            _cts.Cancel();
            loop = _loop;
            _loop = null;
        }

        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        lock (_gate)
        {
            _cts?.Dispose();
            _cts = null;
            _connectedSince = null;
            Last = null;
        }
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_interval);
        while (!cancellationToken.IsCancellationRequested
            && await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await CheckOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Monitor cycle failed");
            }
        }
    }

    public async Task CheckOnceAsync(CancellationToken cancellationToken)
    {
        var settings = _currentSettings();
        if (settings is null)
        {
            return;
        }

        var engineAlive = await _engine.IsRunningAsync(cancellationToken).ConfigureAwait(false);
        var clash = await _clash.FetchAsync(settings, cancellationToken).ConfigureAwait(false);

        VpnLinkState state;
        string? detail;
        long? down = null;
        long? up = null;

        if (!engineAlive || !clash.Alive)
        {
            _engineLostStreak++;
            detail = !engineAlive ? "engine-not-running" : "clash-api-dead";
            state = _engineLostStreak >= FailureThreshold ? VpnLinkState.Down : VpnLinkState.Unstable;
        }
        else
        {
            _engineLostStreak = 0;
            var internetOk = await _prober.ProbeAsync(cancellationToken).ConfigureAwait(false);
            if (internetOk)
            {
                _probeFailStreak = 0;
                state = VpnLinkState.Healthy;
                detail = null;
            }
            else
            {
                _probeFailStreak++;
                detail = "tunnel-no-internet";
                state = _probeFailStreak >= FailureThreshold ? VpnLinkState.Down : VpnLinkState.Unstable;
            }

            down = clash.DownloadTotal;
            up = clash.UploadTotal;
        }

        var snapshot = new MonitorSnapshot(
            state,
            DateTimeOffset.UtcNow,
            down,
            up,
            _connectedSince is { } since ? DateTimeOffset.UtcNow - since : null,
            detail);
        Last = snapshot;
        Snapshot?.Invoke(this, snapshot);

        if (state == VpnLinkState.Down && !_lostNotified)
        {
            _lostNotified = true;
            _logger.LogWarning("Connection lost confirmed: {Detail}", detail);
            ConnectionLost?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
