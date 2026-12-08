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

public sealed class RemoteVpnConnectionManager : IVpnConnectionManager, IConnectionManagerActivation, IDisposable
{
    private static readonly TimeSpan IpcConnectTimeout = TimeSpan.FromSeconds(3);
    private readonly VpnServiceIpcClient _client;
    private readonly VpnStateMachine _localState;
    private readonly IConfigurationResolver _resolver;
    private readonly TimeSpan _requestTimeout;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private int _syncedGeneration = -1;
    // Keep service state separate while this manager is deferred. Resynchronizing
    // an inactive backend must not overwrite the local manager's shared state machine.
    private int _serviceState = (int)VpnConnectionState.Disconnected;
    private int _hasServiceState;
    private int _active = 1;
    private int _disposed;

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
        _client.Disconnected += OnDisconnected;
    }

    public VpnServer? CurrentServer { get; private set; }

    public event EventHandler<MonitorSnapshot>? SnapshotReceived;

    public event EventHandler<VpnConnectionState>? StateChanged;

    public void SetActive(bool active)
    {
        Interlocked.Exchange(ref _active, active ? 1 : 0);
        if (!active)
        {
            // Force an authoritative query before a future handover.
            Volatile.Write(ref _syncedGeneration, -1);
            return;
        }

        if (!_client.IsConnected)
        {
            Volatile.Write(ref _syncedGeneration, -1);
            if (Volatile.Read(ref _hasServiceState) != 0)
            {
                PublishState(VpnConnectionState.Error);
            }

            return;
        }

        // ResynchronizeAsync may have fetched an active service tunnel while this
        // manager was deferred. Publish it only after the router commits the handover.
        if (Volatile.Read(ref _hasServiceState) != 0)
        {
            PublishState((VpnConnectionState)Volatile.Read(ref _serviceState));
        }
    }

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

        var response = await SendAsync(IpcCommands.Connect, new ConnectRequestDto(server, configuration), cancellationToken)
            .ConfigureAwait(false);
        EnsureOk(response);
        CurrentServer = server;
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(IpcCommands.Disconnect, null, cancellationToken).ConfigureAwait(false);
        EnsureOk(response);
        CurrentServer = null;
    }

    public Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
        => ConnectAsync(server, cancellationToken);

    /// <summary>Читает реальное состояние службы до активации удалённого менеджера.</summary>
    public async Task ResynchronizeAsync(CancellationToken cancellationToken = default)
    {
        await _client.EnsureConnectedAsync(IpcConnectTimeout, cancellationToken).ConfigureAwait(false);
        await SynchronizeStateAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(_localState.Current);

    public async Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(IpcCommands.Statistics, null, cancellationToken).ConfigureAwait(false);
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
            await _client.EnsureConnectedAsync(IpcConnectTimeout, cancellationToken).ConfigureAwait(false);
            await SynchronizeStateAsync(cancellationToken).ConfigureAwait(false);
            return await _client.SendAsync(command, payload, _requestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or TaskCanceledException)
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.EngineUnavailable,
                "VPN service is unavailable",
                $"IPC transport failure while executing '{command}': {ex.Message}",
                isRetryable: true), ex);
        }
    }

    private async Task SynchronizeStateAsync(CancellationToken cancellationToken)
    {
        var generation = _client.ConnectionGeneration;
        if (Volatile.Read(ref _syncedGeneration) == generation)
        {
            return;
        }

        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            generation = _client.ConnectionGeneration;
            if (Volatile.Read(ref _syncedGeneration) == generation)
            {
                return;
            }

            var response = await _client.SendAsync(IpcCommands.State, null, _requestTimeout, cancellationToken)
                .ConfigureAwait(false);
            EnsureOk(response);
            var state = ParseState(response.Payload?.GetString() ?? string.Empty);
            Volatile.Write(ref _serviceState, (int)state);
            Volatile.Write(ref _hasServiceState, 1);
            Volatile.Write(ref _syncedGeneration, generation);

            // During handover this manager is deliberately inactive. Do not mutate
            // the shared VpnStateMachine until the router has selected this backend.
            PublishState(state);
        }
        finally
        {
            _syncGate.Release();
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

    private void OnDisconnected(object? sender, EventArgs e)
    {
        Volatile.Write(ref _syncedGeneration, -1);
        if (Volatile.Read(ref _disposed) == 0)
        {
            Volatile.Write(ref _serviceState, (int)VpnConnectionState.Error);
            Volatile.Write(ref _hasServiceState, 1);
            PublishState(VpnConnectionState.Error);
        }
    }

    private void OnEventReceived(object? sender, IpcEnvelope envelope)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (envelope.Event == IpcEvents.State && envelope.Payload is { } statePayload)
        {
            // Keep authoritative service events while deferred, but do not mutate
            // the GUI's shared state machine until this manager is activated.
            var state = ParseState(statePayload.GetString() ?? string.Empty);
            Volatile.Write(ref _serviceState, (int)state);
            Volatile.Write(ref _hasServiceState, 1);
            Volatile.Write(ref _syncedGeneration, _client.ConnectionGeneration);
            PublishState(state);
        }
        else if (Volatile.Read(ref _active) == 1
            && envelope.Event == IpcEvents.Snapshot
            && envelope.Payload is { } snapshotPayload)
        {
            var snapshot = snapshotPayload.Deserialize<MonitorSnapshot>();
            if (snapshot is not null)
            {
                SnapshotReceived?.Invoke(this, snapshot);
            }
        }
    }

    private void PublishState(VpnConnectionState state)
    {
        if (Volatile.Read(ref _active) == 0 || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _localState.Force(state);
        StateChanged?.Invoke(this, state);
    }

    private static VpnConnectionState ParseState(string value)
        => Enum.TryParse<VpnConnectionState>(value, ignoreCase: false, out var state)
            ? state
            : VpnConnectionState.Error;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _client.EventReceived -= OnEventReceived;
        _client.Disconnected -= OnDisconnected;
        _syncGate.Dispose();
        _ = _client.DisposeAsync();
    }
}
