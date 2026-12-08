using VpnClient.Core.Errors;

namespace VpnClient.App.Localization;

/// <summary>
/// Локализация ошибок подключения en/es (ТЗ §21: интерфейс — только английский
/// и испанский). Ключ — код ошибки; UserMessage из слоёв — английский дефолт.
/// </summary>
public static class ErrorMessages
{
    private static readonly Dictionary<VpnErrorCode, (string En, string Es)> Messages = new()
    {
        [VpnErrorCode.SourceUnavailable] = ("Server list is unavailable", "La lista de servidores no está disponible"),
        [VpnErrorCode.InvalidConfiguration] = ("Failed to establish VPN connection", "No se pudo establecer la conexión VPN"),
        [VpnErrorCode.ServerUnavailable] = ("Server temporarily unavailable", "Servidor no disponible temporalmente"),
        [VpnErrorCode.ConnectionTimeout] = ("Connection timed out", "Tiempo de conexión agotado"),
        [VpnErrorCode.AuthenticationFailed] = ("Access denied by the server", "Acceso denegado por el servidor"),
        [VpnErrorCode.EngineUnavailable] = ("VPN service is unavailable", "El servicio VPN no está disponible"),
        [VpnErrorCode.PermissionDenied] = ("Elevated rights are required", "Se necesitan permisos elevados"),
        [VpnErrorCode.TunnelInitializationFailed] = ("Failed to create the tunnel", "No se pudo crear el túnel"),
        [VpnErrorCode.DnsFailure] = ("DNS problem", "Problema de DNS"),
        [VpnErrorCode.NetworkUnavailable] = ("No internet access", "Sin acceso a internet"),
        [VpnErrorCode.ConnectionLost] = ("Connection lost", "Conexión perdida"),
        [VpnErrorCode.UnexpectedError] = ("Something went wrong", "Algo salió mal"),
    };

    public static string Localize(VpnError error, string language)
    {
        if (Messages.TryGetValue(error.Code, out var message))
        {
            return language == "es" ? message.Es : message.En;
        }

        return error.UserMessage;
    }
}
