namespace VpnClient.Core.Models;

public enum VpnProtocolKind
{
    Vmess,
    Vless,
    Trojan,
    Shadowsocks,
}

public enum VpnTransportKind
{
    Tcp,
    Ws,
    Grpc,
}

public enum VpnSecurityKind
{
    None,
    Tls,
    Reality,
}

/// <summary>
/// Нормализованные параметры подключения. Содержит секреты (uuid/пароли/ключи):
/// не связывается с GUI и не сериализуется в пользовательский JSON (ТЗ §6.2).
/// Отображаемое имя протокола в UI не используется — внутренняя сущность.
/// </summary>
public sealed record VpnServerConfiguration
{
    public required VpnProtocolKind Protocol { get; init; }

    public required VpnTransportKind Transport { get; init; }

    public required VpnSecurityKind Security { get; init; }

    public required string Host { get; init; }

    public required int Port { get; init; }

    // Аутентификация.
    public string? Uuid { get; init; }          // vmess / vless

    public int AlterId { get; init; }           // vmess

    public string? Password { get; init; }      // trojan / shadowsocks

    public string? Method { get; init; }        // shadowsocks

    public string? SecurityCipher { get; init; } // vmess "scy", default auto

    public string? Flow { get; init; }          // vless reality vision

    // Транспорт.
    public string? Path { get; init; }          // ws

    public string? HostHeader { get; init; }    // ws Host

    public int MaxEarlyData { get; init; }      // ws ?ed=N

    public string? ServiceName { get; init; }   // grpc

    // TLS.
    public string? ServerName { get; init; }    // sni || host-header || host

    public IReadOnlyList<string>? Alpn { get; init; } // grpc+tls -> ["h2"]

    public string? Fingerprint { get; init; }   // uTLS fp

    // Reality.
    public string? RealityPublicKey { get; init; }

    public string? RealityShortId { get; init; }
}
