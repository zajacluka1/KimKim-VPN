using System.Text.Json;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Ipc;
using VpnClient.Vpn.Engines;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.Vpn.Connection;

/// <summary>
/// Реализация IVpnConnectionManager на стороне GUI: команды уходят в службу
/// по IPC, состояние синхронизируется событиями службы (единая машина
/// состояний остаётся источником истины — ТЗ §6.3).
/// </summary>
public sealed class RemoteVpnConnectionManager : IVpnConnectionManager, IDisposable
{
    private readonly VpnServiceIpcClient _client;
    private readonly VpnStateMachine _localState;
    private readonly IConfigurationResolver _resolver;
    private readonly TimeSpan _requestTimeout;

    public RemoteVpnConnectionManager(
        VpnServiceIpcClient client,
        VpnStateMachine localState,
        IConfigurationResolver resolver,
        TimeSpan? requestTimeout = null)
    {
        _client = client;
        _localState = localState;
        _resolver = resolver;
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(40);
        _client.EventReceived += OnEventReceived;
    }

    public VpnServer? CurrentServer { get; private set; }

    /// <summary>Снимок монитора службы (трафик/состояние линии) — для GUI.</summary>
    public event EventHandler<MonitorSnapshot>? SnapshotReceived;

    public event EventHandler<VpnConnectionState>? StateChanged;

    public async Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        if (!_resolver.TryResolve(server.ConfigurationReference, out var configuration))
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.InvalidConfiguration,
                "Failed to establish VPN connection",
                $"Configuration '{server.ConfigurationReference}' not found in catalog",
                isRetryable: false));
        }

        var response = await SendAsync(
            IpcCommands.Connect,
            new ConnectRequestDto(server, configuration),
            cancellationToken);
        EnsureOk(response);
        CurrentServer = server;
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(IpcCommands.Disconnect, null, cancellationToken);
        EnsureOk(response);
        CurrentServer = null;
    }

    /// <summary>Служебная сторона выполняет безопасное переключение внутри connect.</summary>
    public Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
        => ConnectAsync(server, cancellationToken);

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(_localState.Current);

    public async Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(IpcCommands.Statistics, null, cancellationToken);
        EnsureOk(response);
        if (response.Payload is not { } payload || payload.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var dto = payload.Deserialize<StatisticsDto>();
        return dto is null ? null : new ConnectionStatistics(dto.ConnectedAt, dto.BytesSent, dto.BytesReceived);
    }

    private async Task<IpcEnvelope> SendAsync(string command, object? payload, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.SendAsync(command, payload, _requestTimeout, cancellationToken);
        }
        catch (IOException ex)
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.EngineUnavailable,
                "VPN service is unavailable",
                $"IPC transport failure: {ex.Message}",
                isRetryable: true), ex);
        }
        catch (TimeoutException ex)
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.EngineUnavailable,
                "VPN service is not responding",
                $"IPC command '{command}' timed out",
                isRetryable: true), ex);
        }
    }

    private static void EnsureOk(IpcEnvelope response)
    {
        if (!response.Ok)
        {
            var code = Enum.TryParse<VpnErrorCode>(response.ErrorCode, out var parsed)
                ? parsed
                : VpnErrorCode.UnexpectedError;
            throw new VpnException(new VpnError(
                code,
                response.ErrorMessage ?? "Operation failed",
                $"Service reported error: {response.ErrorCode}",
                isRetryable: true));
        }
    }

    private void OnEventReceived(object? sender, IpcEnvelope envelope)
    {
        if (envelope.Event == IpcEvents.State && envelope.Payload is { } statePayload)
        {
            var state = ParseState(statePayload.GetString() ?? string.Empty);
            _localState.Force(state);
            StateChanged?.Invoke(this, state);
        }
        else if (envelope.Event == IpcEvents.Snapshot && envelope.Payload is { } snapshotPayload)
        {
            var snapshot = snapshotPayload.Deserialize<MonitorSnapshot>();
            if (snapshot is not null)
            {
                SnapshotReceived?.Invoke(this, snapshot);
            }
        }
    }

    private static VpnConnectionState ParseState(string value)
        => Enum.TryParse<VpnConnectionState>(value, ignoreCase: false, out var state)
            ? state
            : VpnConnectionState.Error;

    public void Dispose() => _client.EventReceived -= OnEventReceived;
}
