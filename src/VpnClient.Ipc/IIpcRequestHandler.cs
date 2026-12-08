using System.Text.Json;

namespace VpnClient.Ipc;

/// <summary>Обработчик команд на стороне службы. Ошибка — исключение: транспорт превратит его в ответ с кодом.</summary>
public interface IIpcRequestHandler
{
    Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken);
}

/// <summary>Полезная нагрузка команды connect: сервер каталога и его конфигурация (секреты идут только по локальному каналу).</summary>
public sealed record ConnectRequestDto(
    VpnClient.Core.Models.VpnServer Server,
    VpnClient.Core.Models.VpnServerConfiguration Configuration);

/// <summary>Полезная нагрузка ответа statistics.</summary>
public sealed record StatisticsDto(long? BytesSent, long? BytesReceived, DateTimeOffset? ConnectedAt);


/// <summary>Уведомляет обработчик о закрытии сессии подключённого GUI.</summary>
public interface IIpcClientSessionObserver
{
    Task OnClientDisconnectedAsync();
}
