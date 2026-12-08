namespace VpnClient.Core.Models;

/// <summary>Единый источник истины о состоянии подключения (ТЗ §6.3).</summary>
public enum VpnConnectionState
{
    Disconnected,
    Preparing,
    Connecting,
    Connected,
    Reconnecting,
    Disconnecting,
    Error,
}
