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
    private readonly SemaphoreSlim _ownershipGate = new(1, 1);
    // Serializes service-state updates with activation and publication. Without this
    // lock SetActive could publish an old snapshot after a newer IPC state event.
    private readonly object _stateSync = new();
    private int _syncedGeneration = -1;
    private int _delegatedGeneration = -1;
    private VpnConnectionState _serviceState = VpnConnectionState.Disconnected;
    private bool _hasServiceState;
    private int _active = 1;
    private int _disposed;
    private long _stateRevision;
    private VpnServer? _currentServer;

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

    public VpnServer? CurrentServer
    {
        get
        {
            lock (_stateSync)
            {
                return _currentServer;
            }
        }
        private set
        {
            lock (_stateSync)
            {
                _currentServer = value;
            }
        }
    }

    public event EventHandler<MonitorSnapshot>? SnapshotReceived;

    public event EventHandler<VpnConnectionState>? StateChanged;

    public void SetActive(bool active)
    {
        var wasActive = Volatile.Read(ref _active) != 0;
        lock (_stateSync)
        {
            Volatile.Write(ref _active, active ? 1 : 0);
            if (!active)
            {
                // Force an authoritative query before a future handover.
                _syncedGeneration = -1;
            }
            else if (!_client.IsConnected)
            {
                _syncedGeneration = -1;
                if (_hasServiceState)
                {
                    _serviceState = VpnConnectionState.Error;
                    _stateRevision++;
                    PublishStateLocked(VpnConnectionState.Error);
                }
            }
            else if (_hasServiceState)
            {
                // ResynchronizeAsync may have fetched an active service tunnel while
                // this manager was deferred. Publish only after router commit.
                PublishStateLocked(_serviceState);
            }
        }

        if (!active && wasActive && _client.IsConnected
            && Volatile.Read(ref _delegatedGeneration) == _client.ConnectionGeneration)
        {
            _ = ReleaseRecoveryOwnershipAsync();
        }
    }

    /// <summary>Claims recovery for this GUI after the router has confirmed handover.</summary>
    public async Task ClaimRecoveryOwnershipAsync(CancellationToken cancellationToken = default)
    {
        await _client.EnsureConnectedAsync(IpcConnectTimeout, cancellationToken).ConfigureAwait(false);
        await SetRecoveryDelegationCoreAsync(guiOwnsRecovery: true, cancellationToken).ConfigureAwait(false);

        // The service may have completed an autonomous retry while the GUI was
        // waiting to claim ownership. Force a fresh read before router activation.
        lock (_stateSync)
        {
            _syncedGeneration = -1;
        }

        await SynchronizeStateAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
        => ConnectWithCommandAsync(IpcCommands.Connect, server, cancellationToken);

    public Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
        => ConnectWithCommandAsync(IpcCommands.Reconnect, server, cancellationToken);

    private async Task ConnectWithCommandAsync(
        string command,
        VpnServer server,
        CancellationToken cancellationToken)
    {
        if (!_resolver.TryResolve(server.ConfigurationReference, out var configuration))
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.InvalidConfiguration,
                "Failed to establish VPN connection",
                $"Configuration '{server.ConfigurationReference}' not found in catalog",
                isRetryable: false));
        }

        var (response, revision) = await SendCommandWithRevisionAsync(
            command,
            new ConnectRequestDto(server, configuration),
            cancellationToken).ConfigureAwait(false);
        EnsureOk(response);
        SetServiceStateFromCommand(VpnConnectionState.Connected, server, revision);
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        var (response, revision) = await SendCommandWithRevisionAsync(
            IpcCommands.Disconnect, null, cancellationToken).ConfigureAwait(false);
        EnsureOk(response);
        SetServiceStateFromCommand(VpnConnectionState.Disconnected, null, revision);
    }

    /// <summary>Читает реальное состояние службы до активации удалённого менеджера.</summary>
    public async Task ResynchronizeAsync(CancellationToken cancellationToken = default)
    {
        await _client.EnsureConnectedAsync(IpcConnectTimeout, cancellationToken).ConfigureAwait(false);
        await EnsureRecoveryOwnershipIfActiveAsync(cancellationToken).ConfigureAwait(false);
        await SynchronizeStateAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
    {
        lock (_stateSync)
        {
            return Task.FromResult(_hasServiceState ? _serviceState : _localState.Current);
        }
    }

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
            await PrepareRequestAsync(cancellationToken).ConfigureAwait(false);
            return await _client.SendAsync(command, payload, _requestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or TaskCanceledException)
        {
            throw ToTransportException(command, ex);
        }
    }

    private async Task<(IpcEnvelope Response, long Revision)> SendCommandWithRevisionAsync(
        string command,
        object? payload,
        CancellationToken cancellationToken)
    {
        try
        {
            await PrepareRequestAsync(cancellationToken).ConfigureAwait(false);
            long revision;
            lock (_stateSync)
            {
                revision = _stateRevision;
            }

            var response = await _client.SendAsync(command, payload, _requestTimeout, cancellationToken)
                .ConfigureAwait(false);
            return (response, revision);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or TaskCanceledException)
        {
            throw ToTransportException(command, ex);
        }
    }

    private async Task PrepareRequestAsync(CancellationToken cancellationToken)
    {
        await _client.EnsureConnectedAsync(IpcConnectTimeout, cancellationToken).ConfigureAwait(false);
        await EnsureRecoveryOwnershipIfActiveAsync(cancellationToken).ConfigureAwait(false);
        await SynchronizeStateAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureRecoveryOwnershipIfActiveAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _active) == 0)
        {
            return;
        }

        await SetRecoveryDelegationCoreAsync(guiOwnsRecovery: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task SetRecoveryDelegationCoreAsync(bool guiOwnsRecovery, CancellationToken cancellationToken)
    {
        await _ownershipGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var generation = _client.ConnectionGeneration;
            if (guiOwnsRecovery && Volatile.Read(ref _delegatedGeneration) == generation)
            {
                return;
            }

            var response = await _client.SendAsync(
                IpcCommands.SetRecoveryDelegated,
                new RecoveryDelegationDto(guiOwnsRecovery),
                _requestTimeout,
                cancellationToken).ConfigureAwait(false);
            EnsureOk(response);
            Volatile.Write(ref _delegatedGeneration,
                guiOwnsRecovery && _client.ConnectionGeneration == generation ? generation : -1);
        }
        finally
        {
            _ownershipGate.Release();
        }
    }

    private async Task ReleaseRecoveryOwnershipAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                await SetRecoveryDelegationCoreAsync(guiOwnsRecovery: false, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Closing the IPC session also restores service ownership.
        }
    }

    private static VpnException ToTransportException(string command, Exception ex)
        => new(new VpnError(
            VpnErrorCode.EngineUnavailable,
            "VPN service is unavailable",
            $"IPC transport failure while executing '{command}': {ex.Message}",
            isRetryable: true), ex);

    private async Task SynchronizeStateAsync(CancellationToken cancellationToken)
    {
        int generation;
        long revision;
        lock (_stateSync)
        {
            generation = _client.ConnectionGeneration;
            if (_syncedGeneration == generation)
            {
                return;
            }

            revision = _stateRevision;
        }

        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateSync)
            {
                generation = _client.ConnectionGeneration;
                if (_syncedGeneration == generation)
                {
                    return;
                }

                // An IPC state event received before the query started is newer
                // than a cached value from the previous connection generation.
                revision = _stateRevision;
            }

            var response = await _client.SendAsync(IpcCommands.State, null, _requestTimeout, cancellationToken)
                .ConfigureAwait(false);
            EnsureOk(response);
            var parsed = ParseStatePayload(response.Payload);

            lock (_stateSync)
            {
                // Do not overwrite an event that arrived while the request was in flight.
                // EventReceived updates _stateRevision and _syncedGeneration atomically.
                if (_stateRevision == revision)
                {
                    ApplyServiceStateLocked(parsed, generation);
                }
            }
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
        lock (_stateSync)
        {
            _syncedGeneration = -1;
            Volatile.Write(ref _delegatedGeneration, -1);
            if (_disposed == 0)
            {
                _serviceState = VpnConnectionState.Error;
                _hasServiceState = true;
                _stateRevision++;
                PublishStateLocked(VpnConnectionState.Error);
            }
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
            var parsed = ParseStatePayload(statePayload);
            lock (_stateSync)
            {
                ApplyServiceStateLocked(parsed, _client.ConnectionGeneration);
            }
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

    private void ApplyServiceStateLocked(ParsedServiceState parsed, int generation)
    {
        _serviceState = parsed.State;
        _hasServiceState = true;
        if (parsed.HasCurrentServer)
        {
            _currentServer = parsed.CurrentServer;
        }
        else if (parsed.State == VpnConnectionState.Disconnected)
        {
            _currentServer = null;
        }

        _syncedGeneration = generation;
        _stateRevision++;
        PublishStateLocked(parsed.State);
    }

    private void SetServiceStateFromCommand(VpnConnectionState state, VpnServer? server, long expectedRevision)
    {
        lock (_stateSync)
        {
            // A service event received after the command started is authoritative.
            // Never replace a newer Error/Disconnected event with the command's
            // nominal success result.
            if (_stateRevision != expectedRevision)
            {
                return;
            }

            _serviceState = state;
            _hasServiceState = true;
            _currentServer = server;
            _syncedGeneration = _client.ConnectionGeneration;
            _stateRevision++;
            PublishStateLocked(state);
        }
    }

    // Caller holds _stateSync: state publication is part of the same serialized
    // operation as the revision check, so a stale activation cannot win afterward.
    private void PublishStateLocked(VpnConnectionState state)
    {
        if (_active == 0 || _disposed != 0)
        {
            return;
        }

        _localState.Force(state);
        StateChanged?.Invoke(this, state);
    }

    private static ParsedServiceState ParseStatePayload(JsonElement? payload)
    {
        if (payload is not { } element)
        {
            return new ParsedServiceState(VpnConnectionState.Error, null, false);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return new ParsedServiceState(ParseState(element.GetString() ?? string.Empty), null, false);
        }

        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty("state", out var stateElement))
        {
            var state = ParseState(stateElement.GetString() ?? string.Empty);
            var hasCurrentServer = element.TryGetProperty("currentServer", out var serverElement);
            var currentServer = hasCurrentServer && serverElement.ValueKind != JsonValueKind.Null
                ? serverElement.Deserialize<VpnServer>()
                : null;
            return new ParsedServiceState(state, currentServer, hasCurrentServer);
        }

        return new ParsedServiceState(VpnConnectionState.Error, null, false);
    }

    private static VpnConnectionState ParseState(string value)
        => Enum.TryParse<VpnConnectionState>(value, ignoreCase: false, out var state)
            ? state
            : VpnConnectionState.Error;

    private readonly record struct ParsedServiceState(
        VpnConnectionState State,
        VpnServer? CurrentServer,
        bool HasCurrentServer);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _client.EventReceived -= OnEventReceived;
        _client.Disconnected -= OnDisconnected;
        _syncGate.Dispose();
        _ownershipGate.Dispose();
        _ = _client.DisposeAsync();
    }
}
