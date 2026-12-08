using System.Text.Json;
using System.Text.Json.Serialization;
using VpnClient.Core.Models;

namespace VpnClient.Ipc;

/// <summary>Команды GUI → служба.</summary>
public static class IpcCommands
{
    public const string Connect = "connect";
    public const string Reconnect = "reconnect";
    public const string Disconnect = "disconnect";
    public const string State = "state";
    public const string Statistics = "statistics";
    public const string SetRecoveryDelegated = "set-recovery-delegated";
}

/// <summary>События служба → GUI.</summary>
public static class IpcEvents
{
    public const string State = "state";
    public const string Snapshot = "snapshot";
}

/// <summary>Конверт IPC-протокола: запрос, ответ или событие в одном кадре.</summary>
public sealed class IpcEnvelope
{
    /// <summary>"req" | "res" | "evt".</summary>
    [JsonPropertyName("t")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("cmd")]
    public string? Command { get; set; }

    [JsonPropertyName("evt")]
    public string? Event { get; set; }

    [JsonPropertyName("ok")]
    public bool Ok { get; set; } = true;

    [JsonPropertyName("err")]
    public string? ErrorCode { get; set; }

    [JsonPropertyName("msg")]
    public string? ErrorMessage { get; set; }

    [JsonPropertyName("p")]
    public JsonElement? Payload { get; set; }

    public static IpcEnvelope Request(string id, string command, object? payload) => new()
    {
        Type = "req",
        Id = id,
        Command = command,
        Payload = ToElement(payload),
    };

    public static IpcEnvelope Response(string id, bool ok, object? payload = null, string? errorCode = null, string? errorMessage = null) => new()
    {
        Type = "res",
        Id = id,
        Ok = ok,
        Payload = ToElement(payload),
        ErrorCode = errorCode,
        ErrorMessage = errorMessage,
    };

    public static IpcEnvelope CreateEvent(string eventName, object? payload) => new()
    {
        Type = "evt",
        Event = eventName,
        Payload = ToElement(payload),
    };

    private static JsonElement? ToElement(object? payload)
    {
        if (payload is null)
        {
            return null;
        }

        if (payload is JsonElement element)
        {
            return element;
        }

        return JsonSerializer.SerializeToElement(payload);
    }
}


/// <summary>Авторитетное состояние службы и сервер, который удерживает её туннель.</summary>
public sealed record VpnConnectionStateDto(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("currentServer")] VpnServer? CurrentServer);


/// <summary>Указывает, что GUI принял управление восстановлением служебного туннеля.</summary>
public sealed record RecoveryDelegationDto(
    [property: JsonPropertyName("guiOwnsRecovery")] bool GuiOwnsRecovery);
