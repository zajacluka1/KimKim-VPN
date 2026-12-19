using System.Text.Json;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Ipc;
using VpnClient.Infrastructure.ConfigurationParsing;
using VpnClient.Vpn.Connection;

namespace VpnClient.Service;

/// <summary>Обработчик IPC-команд: транслирует их в менеджер подключения службы.</summary>
public sealed class IpcVpnRequestHandler : IIpcRequestHandler, IIpcClientSessionObserver
{
    private readonly VpnConnectionManager _manager;
    private readonly PushedConfigurationResolver _resolver;
    private readonly VpnReconnectCoordinator _reconnectCoordinator;
    private readonly CancellationToken _serviceLifetimeToken;
    private readonly IServerAddressResolver _addressResolver;

    public IpcVpnRequestHandler(
        VpnConnectionManager manager,
        PushedConfigurationResolver resolver,
        VpnReconnectCoordinator reconnectCoordinator,
        CancellationToken serviceLifetimeToken,
        IServerAddressResolver? addressResolver = null)
    {
        _manager = manager;
        _resolver = resolver;
        _reconnectCoordinator = reconnectCoordinator;
        _serviceLifetimeToken = serviceLifetimeToken;
        _addressResolver = addressResolver ?? new SystemServerAddressResolver();
    }

    public Task OnClientDisconnectedAsync()
        => _reconnectCoordinator.SetEnabledAsync(true);

    public async Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case IpcCommands.Connect:
            case IpcCommands.Reconnect:
            {
                var request = payload?.Deserialize<ConnectRequestDto>()
                    ?? throw new ArgumentException("connect payload is missing");
                try
                {
                    VpnServerConfigurationValidator.Validate(request.Server, request.Configuration);
                }
                catch (InvalidDataException ex)
                {
                    throw new VpnException(new VpnError(
                        VpnErrorCode.InvalidConfiguration,
                        "Server configuration is invalid",
                        ex.Message,
                        isRetryable: false,
                        ex));
                }

                var operationToken = command == IpcCommands.Reconnect
                    ? _serviceLifetimeToken
                    : cancellationToken;

                VpnServerConfiguration pinnedConfiguration;
                try
                {
                    pinnedConfiguration = await ServerEndpointPinner.PinPublicAddressAsync(
                        request.Configuration,
                        _addressResolver,
                        operationToken);
                }
                catch (InvalidDataException ex)
                {
                    throw new VpnException(new VpnError(
                        VpnErrorCode.InvalidConfiguration,
                        "Server configuration is invalid",
                        ex.Message,
                        isRetryable: false,
                        ex));
                }

                _resolver.Put(request.Server.ConfigurationReference, pinnedConfiguration);
                if (command == IpcCommands.Reconnect)
                {
                    // A GUI pipe can disappear while recovery is running. Keep the
                    // service-owned tunnel operation alive; only service shutdown
                    // should cancel it, and the session observer will restore recovery.
                    await _manager.ReconnectAsync(request.Server, _serviceLifetimeToken);
                }
                else
                {
                    await _manager.ConnectAsync(request.Server, cancellationToken);
                }

                return null;
            }

            case IpcCommands.Disconnect:
                // A manual stop must finish even if the GUI pipe disappears while
                // the command is executing. It also clears cached connection credentials:
                // service-owned recovery is no longer desired after explicit user intent.
                try
                {
                    await _manager.DisconnectAsync(_serviceLifetimeToken);
                }
                finally
                {
                    _resolver.Clear();
                }

                return null;

            case IpcCommands.State:
                return new VpnConnectionStateDto(
                    _manager.State.Current.ToString(),
                    _manager.CurrentServer ?? _reconnectCoordinator.LastRecoveryServer);

            case IpcCommands.SetRecoveryDelegated:
            {
                var delegation = payload?.Deserialize<RecoveryDelegationDto>()
                    ?? throw new ArgumentException("recovery delegation payload is missing");
                await _reconnectCoordinator.SetEnabledAsync(
                    enabled: !delegation.GuiOwnsRecovery,
                    cancellationToken);
                return null;
            }

            case IpcCommands.Statistics:
                var statistics = await _manager.GetConnectionStatisticsAsync(cancellationToken);
                return statistics is null
                    ? null
                    : new StatisticsDto(statistics.BytesSent, statistics.BytesReceived, statistics.ConnectedAt);

            default:
                throw new ArgumentException($"Unknown command: {command}");
        }
    }
}
