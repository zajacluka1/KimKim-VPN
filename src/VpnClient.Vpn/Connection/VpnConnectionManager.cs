using System.ComponentModel;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Vpn.Engines;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.Vpn.Connection;

/// <summary>
/// Управление подключением (ТЗ §9): единая машина состояний, сериализация
/// управляющих операций, идемпотентное отключение, безопасное переключение
/// серверов (disconnect → connect). Монитор запускается на время подключения
/// и даёт статистику/верификацию туннеля.
/// </summary>
public sealed class VpnConnectionManager : IVpnConnectionManager, IUserIntentAwareVpnConnectionManager, IDisposable
{
    private static readonly TimeSpan[] VerifyRetryDelays =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(3),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(5),
    ];

    private readonly ISingBoxEngineController _adapter;
    private readonly IConfigurationResolver _resolver;
    private readonly VpnStateMachine _state;
    private readonly Func<SingBoxRunSettings> _settingsFactory;
    private readonly VpnConnectionMonitor _monitor;
    private readonly Func<CancellationToken, Task<bool>>? _tunnelVerifier;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public VpnConnectionManager(
        ISingBoxEngineController adapter,
        IConfigurationResolver resolver,
        VpnStateMachine state,
        Func<SingBoxRunSettings> settingsFactory,
        VpnConnectionMonitor monitor,
        Func<CancellationToken, Task<bool>>? tunnelVerifier = null)
    {
        _adapter = adapter;
        _resolver = resolver;
        _state = state;
        _settingsFactory = settingsFactory;
        _monitor = monitor;
        _tunnelVerifier = tunnelVerifier;
    }

    /// <summary>Публикуется до ожидания gate, чтобы отменить фоновый retry вовремя.</summary>
    public event EventHandler? ConnectRequested;

    /// <summary>Публикуется до ожидания gate, чтобы ручное отключение имело приоритет над retry.</summary>
    public event EventHandler? DisconnectRequested;

    public VpnServer? CurrentServer { get; private set; }

    /// <summary>Настройки фактического запуска движка — источник для монитора.</summary>
    public SingBoxRunSettings? ActiveSettings { get; private set; }

    public VpnStateMachine State => _state;

    public async Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        ConnectRequested?.Invoke(this, EventArgs.Empty);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_state.Current is VpnConnectionState.Connected && CurrentServer?.Id == server.Id)
            {
                return; // уже подключены к этому серверу
            }

            await DisconnectCoreAsync(cancellationToken);
            await ConnectCoreAsync(server, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        // Важно: событие до WaitAsync. Если автопереподключение уже ждёт gate,
        // его токен будет отменён и ручной Disconnect не окажется за ним в очереди.
        DisconnectRequested?.Invoke(this, EventArgs.Empty);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await DisconnectCoreAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await DisconnectCoreAsync(cancellationToken);
            await ConnectCoreAsync(server, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(_state.Current);

    /// <summary>Статистика из последнего снимка монитора (clash_api-счётчики трафика).</summary>
    public Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default)
    {
        var last = _monitor.Last;
        return Task.FromResult<ConnectionStatistics?>(
            last is null ? null : new ConnectionStatistics(null, last.BytesUploaded, last.BytesDownloaded));
    }

    private async Task ConnectCoreAsync(VpnServer server, CancellationToken cancellationToken)
    {
        _state.Force(VpnConnectionState.Disconnected);
        _state.TryTransition(VpnConnectionState.Preparing);

        if (!_resolver.TryResolve(server.ConfigurationReference, out var configuration))
        {
            _state.TryTransition(VpnConnectionState.Error);
            throw new VpnException(new VpnError(
                VpnErrorCode.InvalidConfiguration,
                "Failed to establish VPN connection",
                $"Configuration '{server.ConfigurationReference}' not found in catalog",
                isRetryable: false));
        }

        _state.TryTransition(VpnConnectionState.Connecting);
        var settings = _settingsFactory();
        try
        {
            await _adapter.StartAsync(configuration, settings, cancellationToken);

            // Пробер читает ActiveSettings: настройки текущего запуска обязаны быть
            // видны ДО верификации, иначе она всегда получает null (chicken-and-egg).
            CurrentServer = server;
            ActiveSettings = settings;

            // Подтверждение работоспособности до статуса Connected (§9.2, шаг 9):
            // движок поднялся, но сеть через туннель должна отвечать.
            if (_tunnelVerifier is not null && !await VerifyWithRetryAsync(cancellationToken))
            {
                var engineTail = string.Join(" | ", _adapter.RecentEngineOutput.TakeLast(5));
                throw new VpnException(new VpnError(
                    VpnErrorCode.ServerUnavailable,
                    "Server temporarily unavailable",
                    $"Tunnel started for '{server.Id}' but internet probe failed. Engine output: {engineTail}",
                    isRetryable: true));
            }
        }
        catch (OperationCanceledException)
        {
            await SafeStopEngineAsync();
            CurrentServer = null;
            ActiveSettings = null;
            _state.Force(VpnConnectionState.Disconnected);
            throw;
        }
        catch (Exception ex)
        {
            await SafeStopEngineAsync();
            CurrentServer = null;
            ActiveSettings = null;
            _state.TryTransition(VpnConnectionState.Error);
            throw Wrap(ex, server);
        }

        _state.TryTransition(VpnConnectionState.Connected);
        await _monitor.StartAsync(CancellationToken.None);
    }

    private async Task<bool> VerifyWithRetryAsync(CancellationToken cancellationToken)
    {
        foreach (var delay in VerifyRetryDelays)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (await _tunnelVerifier!(cancellationToken))
            {
                return true;
            }

            await Task.Delay(delay, cancellationToken);
        }

        return false;
    }

    private async Task DisconnectCoreAsync(CancellationToken cancellationToken)
    {
        var engineRunning = await _adapter.IsRunningAsync(cancellationToken);
        if (!engineRunning && _state.Current is VpnConnectionState.Disconnected or VpnConnectionState.Error)
        {
            var hasResidualState = _state.Current == VpnConnectionState.Error
                || CurrentServer is not null
                || ActiveSettings is not null
                || _monitor.Last is not null;

            if (!hasResidualState)
            {
                return; // already fully disconnected; preserve idempotence
            }

            // The process may already have exited unexpectedly. Still stop the monitor,
            // close any residual job handle, remove the runtime config and clear settings.
            try
            {
                await _monitor.StopAsync(CancellationToken.None);
                await _adapter.StopAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Cleanup is best-effort here; the adapter owns crash containment and
                // the service startup path removes any stale config before accepting IPC.
            }

            CurrentServer = null;
            ActiveSettings = null;
            _state.Force(VpnConnectionState.Disconnected);
            return;
        }

        _state.TryTransition(VpnConnectionState.Disconnecting);
        try
        {
            await _monitor.StopAsync(CancellationToken.None);
            await _adapter.StopAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Отключение не должно падать: движок будет убит повторно при следующем старте.
        }

        CurrentServer = null;
        ActiveSettings = null;
        _state.Force(VpnConnectionState.Disconnected);
    }

    private async Task SafeStopEngineAsync()
    {
        try
        {
            await _adapter.StopAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is VpnException or Win32Exception)
        {
            // Ресурсы освобождаются при следующем запуске/завершении приложения.
        }
    }

    private static Exception Wrap(Exception ex, VpnServer server) => ex switch
    {
        VpnException vpn => vpn,
        _ => new VpnException(new VpnError(
            VpnErrorCode.UnexpectedError,
            "Failed to establish VPN connection",
            $"Connect to '{server.Id}' ({server.Host}:{server.Port}) failed: {ex.Message}",
            isRetryable: true), ex),
    };

    public void Dispose() => _gate.Dispose();
}
