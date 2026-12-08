using System.Text;
using System.Text.Json;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.ConfigurationParsing;

/// <summary>
/// Разбор share-ссылок в нормализованную VpnServerConfiguration.
/// Порт проверенного на этапе 1 референса spike/link2singbox.py, включая правила:
/// sni ← sni || host || адрес; "?ed=N" → max_early_data; grpc+tls → alpn ["h2"];
/// trojan всегда TLS. Названия протоколов наружу не exposed (ТЗ §6.2).
/// </summary>
public static class ShareLinkParser
{
    public static bool TryParse(string link, out VpnServerConfiguration config, out string displayName)
    {
        config = null!;
        displayName = string.Empty;
        if (string.IsNullOrWhiteSpace(link))
        {
            return false;
        }

        var scheme = link.Split(':', 2)[0].ToLowerInvariant();
        return scheme switch
        {
            "ss" => TryParseShadowsocks(link, out config, out displayName),
            "vmess" => TryParseVmess(link, out config, out displayName),
            "vless" => TryParseUserinfoLink(link, protocol: VpnProtocolKind.Vless, out config, out displayName),
            "trojan" => TryParseUserinfoLink(link, protocol: VpnProtocolKind.Trojan, out config, out displayName),
            _ => false,
        };
    }

    private static bool TryParseShadowsocks(string link, out VpnServerConfiguration config, out string displayName)
    {
        config = null!;
        displayName = string.Empty;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return false;
        }

        displayName = ReadFragment(uri);
        var userinfo = Uri.UnescapeDataString(uri.UserInfo);
        string method;
        string password;
        var separator = userinfo.IndexOf(':');
        if (separator > 0)
        {
            method = userinfo[..separator];
            password = userinfo[(separator + 1)..];
        }
        else
        {
            // Альтернативная форма: base64(method:password) целиком в userinfo.
            try
            {
                var decoded = DecodeBase64Flexible(userinfo);
                separator = decoded.IndexOf(':');
                if (separator <= 0)
                {
                    return false;
                }

                method = decoded[..separator];
                password = decoded[(separator + 1)..];
            }
            catch (FormatException)
            {
                return false;
            }
        }

        config = Build(
            VpnProtocolKind.Shadowsocks, VpnTransportKind.Tcp, VpnSecurityKind.None,
            uri.Host, uri.Port, displayName,
            password: password, method: method);
        return true;
    }

    private static bool TryParseVmess(string link, out VpnServerConfiguration config, out string displayName)
    {
        config = null!;
        displayName = string.Empty;
        var payload = link["vmess://".Length..];
        try
        {
            var json = DecodeBase64Flexible(payload);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var host = GetString(root, "add");
            var portStr = GetString(root, "port");
            if (host.Length == 0 || !int.TryParse(portStr, out var port))
            {
                return false;
            }

            displayName = GetString(root, "ps");
            var net = GetString(root, "net").ToLowerInvariant();
            var transport = net switch
            {
                "ws" => VpnTransportKind.Ws,
                "grpc" => VpnTransportKind.Grpc,
                _ => VpnTransportKind.Tcp,
            };

            var tlsRaw = GetString(root, "tls").ToLowerInvariant();
            var security = tlsRaw == "tls" ? VpnSecurityKind.Tls : VpnSecurityKind.None;

            var hostHeader = GetString(root, "host");
            var sni = GetString(root, "sni");
            if (sni.Length == 0)
            {
                sni = hostHeader;
            }

            var path = GetString(root, "path");
            var earlyData = 0;
            var edIndex = path.IndexOf("?ed=", StringComparison.OrdinalIgnoreCase);
            if (edIndex > 0 && int.TryParse(path[(edIndex + 4)..], out var ed))
            {
                earlyData = ed;
                path = path[..edIndex];
            }

            config = Build(
                VpnProtocolKind.Vmess, transport, security,
                host, port, displayName,
                uuid: GetString(root, "id"),
                alterId: int.TryParse(GetString(root, "aid"), out var aid) ? aid : 0,
                securityCipher: GetString(root, "scy"),
                path: transport == VpnTransportKind.Ws ? path : null,
                hostHeader: transport == VpnTransportKind.Ws ? hostHeader : null,
                maxEarlyData: earlyData,
                serviceName: transport == VpnTransportKind.Grpc ? path : null,
                serverName: security == VpnSecurityKind.Tls ? sni : null,
                alpn: GrpcAlpn(transport, security),
                fingerprint: GetString(root, "fp"));
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryParseUserinfoLink(
        string link,
        VpnProtocolKind protocol,
        out VpnServerConfiguration config,
        out string displayName)
    {
        config = null!;
        displayName = string.Empty;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return false;
        }

        displayName = ReadFragment(uri);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var type = (query["type"] ?? "tcp").ToLowerInvariant();
        var transport = type switch
        {
            "ws" => VpnTransportKind.Ws,
            "grpc" => VpnTransportKind.Grpc,
            _ => VpnTransportKind.Tcp,
        };

        var securityRaw = (query["security"] ?? string.Empty).ToLowerInvariant();
        var security = securityRaw switch
        {
            "tls" => VpnSecurityKind.Tls,
            "reality" => VpnSecurityKind.Reality,
            _ => VpnSecurityKind.None,
        };
        if (protocol == VpnProtocolKind.Trojan && security == VpnSecurityKind.None)
        {
            security = VpnSecurityKind.Tls; // trojan TLS-обёрнут по определению протокола.
        }

        var hostHeader = query["host"] ?? string.Empty;
        var sni = query["sni"] ?? string.Empty;
        if (sni.Length == 0)
        {
            sni = hostHeader;
        }

        var path = query["path"] ?? string.Empty;
        var earlyData = 0;
        var edIndex = path.IndexOf("?ed=", StringComparison.OrdinalIgnoreCase);
        if (edIndex > 0 && int.TryParse(path[(edIndex + 4)..], out var ed))
        {
            earlyData = ed;
            path = path[..edIndex];
        }

        var fingerprint = query["fp"] ?? string.Empty;
        var alpnRaw = query["alpn"] ?? string.Empty;

        config = Build(
            protocol, transport, security,
            uri.Host, uri.Port, displayName,
            uuid: protocol == VpnProtocolKind.Vless ? Uri.UnescapeDataString(uri.UserInfo) : null,
            password: protocol == VpnProtocolKind.Trojan ? Uri.UnescapeDataString(uri.UserInfo) : null,
            flow: query["flow"],
            path: transport == VpnTransportKind.Ws ? path : null,
            hostHeader: transport == VpnTransportKind.Ws ? hostHeader : null,
            maxEarlyData: earlyData,
            serviceName: transport == VpnTransportKind.Grpc ? (query["serviceName"] ?? string.Empty) : null,
            serverName: security != VpnSecurityKind.None ? sni : null,
            alpn: GrpcAlpn(transport, security) ?? SplitAlpn(alpnRaw),
            fingerprint: fingerprint,
            realityPublicKey: query["pbk"],
            realityShortId: query["sid"]);
        return true;
    }

    private static IReadOnlyList<string>? GrpcAlpn(VpnTransportKind transport, VpnSecurityKind security)
        => transport == VpnTransportKind.Grpc && security == VpnSecurityKind.Tls
            ? new[] { "h2" }
            : null;

    private static IReadOnlyList<string>? SplitAlpn(string alpnRaw)
        => alpnRaw.Length == 0 ? null : alpnRaw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string ReadFragment(Uri uri)
    {
        var fragment = Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
        return fragment.Length == 0 ? $"{uri.Host}:{uri.Port}" : fragment;
    }

    private static string GetString(JsonElement root, string property)
        => root.TryGetProperty(property, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? string.Empty,
                JsonValueKind.Number => value.GetRawText(), // в реальных ссылках port/aid бывают числами
                _ => string.Empty,
            }
            : string.Empty;

    private static string DecodeBase64Flexible(string payload)
    {
        var normalized = payload.Trim().Replace('-', '+').Replace('_', '/');
        normalized += new string('=', (4 - normalized.Length % 4) % 4);
        return Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
    }

    private static VpnServerConfiguration Build(
        VpnProtocolKind protocol,
        VpnTransportKind transport,
        VpnSecurityKind security,
        string host,
        int port,
        string displayName,
        string? uuid = null,
        int alterId = 0,
        string? securityCipher = null,
        string? password = null,
        string? method = null,
        string? flow = null,
        string? path = null,
        string? hostHeader = null,
        int maxEarlyData = 0,
        string? serviceName = null,
        string? serverName = null,
        IReadOnlyList<string>? alpn = null,
        string? fingerprint = null,
        string? realityPublicKey = null,
        string? realityShortId = null) => new()
    {
        Protocol = protocol,
        Transport = transport,
        Security = security,
        Host = host,
        Port = port,
        Uuid = EmptyToNull(uuid),
        AlterId = alterId,
        SecurityCipher = EmptyToNull(securityCipher),
        Password = EmptyToNull(password),
        Method = EmptyToNull(method),
        Flow = EmptyToNull(flow),
        Path = EmptyToNull(path),
        HostHeader = EmptyToNull(hostHeader),
        MaxEarlyData = maxEarlyData,
        ServiceName = EmptyToNull(serviceName),
        ServerName = EmptyToNull(serverName) ?? (security != VpnSecurityKind.None ? host : null),
        Alpn = alpn,
        Fingerprint = EmptyToNull(fingerprint),
        RealityPublicKey = EmptyToNull(realityPublicKey),
        RealityShortId = EmptyToNull(realityShortId),
    };

    private static string? EmptyToNull(string? value)
        => string.IsNullOrEmpty(value) ? null : value;
}
