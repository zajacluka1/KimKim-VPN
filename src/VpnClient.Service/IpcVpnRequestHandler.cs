using System.Text.Json;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Ipc;
using VpnClient.Vpn.Connection;

namespace VpnClient.Service;

/// <summary>Обработчик IPC-команд: транслирует их в менеджер подключения службы.</summary>
public sealed class IpcVpnRequestHandler : IIpcRequestHandler
{
    private readonly VpnConnectionManager _manager;
    private readonly PushedConfigurationResolver _resolver;

    public IpcVpnRequestHandler(VpnConnectionManager manager, PushedConfigurationResolver resolver)
    {
        _manager = manager;
        _resolver = resolver;
    }

    public async Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case IpcCommands.Connect:
            {
                var request = payload?.Deserialize<ConnectRequestDto>()
                    ?? throw new ArgumentException("connect payload is missing");
                _resolver.Put(request.Server.ConfigurationReference, request.Configuration);
                await _manager.ConnectAsync(request.Server, cancellationToken);
                return null;
            }

            case IpcCommands.Disconnect:
                await _manager.DisconnectAsync(cancellationToken);
                return null;

            case IpcCommands.State:
                return new VpnConnectionStateDto(_manager.State.Current.ToString(), _manager.CurrentServer);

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
