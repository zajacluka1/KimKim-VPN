using System.Text.Json;
using System.Text.Json.Serialization;
using VpnClient.Core.Models;

namespace VpnClient.Vpn.Engines;

public enum SingBoxRunMode
{
    /// <summary>Локальный mixed-прокси — режим разработки и финальной верификации серверов.</summary>
    Proxy,

    /// <summary>Полноценный системный туннель (auto_route) — рабочий режим.</summary>
    Tun,
}

public sealed record SingBoxRunSettings(
    SingBoxRunMode Mode,
    int LocalProxyPort,
    int ClashApiPort,
    string ClashApiSecret);

/// <summary>
/// Генерация конфигурации sing-box 1.14 из нормализованной VpnServerConfiguration.
/// Обратная сторона ShareLinkParser; правила те же, что проверены на этапе 1:
/// grpc+tls → alpn ["h2"], reality-блок, ранние данные ws, trojan всегда TLS.
/// </summary>
public sealed class SingBoxConfigGenerator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public string Generate(VpnServerConfiguration configuration, SingBoxRunSettings settings)
        => JsonSerializer.Serialize(Build(configuration, settings), JsonOptions);

    public void WriteFile(VpnServerConfiguration configuration, SingBoxRunSettings settings, string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = Generate(configuration, settings);
        var tempPath = filePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
    }

    private static object Build(VpnServerConfiguration c, SingBoxRunSettings settings) => new
    {
        log = new { level = "info", timestamp = true }, // info: диагностика диалов/DNS/TUN в журнале службы
        dns = settings.Mode == SingBoxRunMode.Tun
            ? BuildTunDns()
            : null,
        inbounds = settings.Mode == SingBoxRunMode.Tun
            ? BuildTunInbounds()
            : BuildProxyInbounds(settings),
        outbounds = new object[]
        {
            BuildOutbound(c),
            new { type = "direct", tag = "direct" },
        },
        route = new
        {
            rules = settings.Mode == SingBoxRunMode.Tun
                ? new object[] { new { action = "sniff" }, new { protocol = "dns", action = "hijack-dns" } }
                : null,
            auto_detect_interface = settings.Mode == SingBoxRunMode.Tun,
            // Домены outbound-серверов резолвятся прямым каналом (обязателен с 1.14).
            default_domain_resolver = settings.Mode == SingBoxRunMode.Tun
                ? new { server = "dns-direct" }
                : null,
            final = "proxy",
        },
        experimental = new
        {
            clash_api = new
            {
                external_controller = $"127.0.0.1:{settings.ClashApiPort}",
                secret = settings.ClashApiSecret,
            },
        },
    };

    private static object BuildTunDns() => new
    {
        servers = new object[]
        {
            // Системный резолвер для адресов самих VPN-серверов.
            new { type = "local", tag = "dns-direct" },
            // Клиентский DNS — через туннель: DoH (TCP/443, не душится UDP-блокировками),
            // fallback — классический UDP на другом провайдере.
            new { type = "https", tag = "dns-remote", server = "1.1.1.1", detour = "proxy" },
            new { type = "udp", tag = "dns-remote-fallback", server = "8.8.8.8", detour = "proxy" },
        },
        final = "dns-remote",
    };

    private static object[] BuildTunInbounds() =>
    [
        new
        {
            type = "tun",
            tag = "tun-in",
            address = new[] { "172.19.0.1/30", "fdfe:dcba:9876::1/126" },
            auto_route = true,
            strict_route = true,
            stack = "mixed",
        },
    ];

    private static object[] BuildProxyInbounds(SingBoxRunSettings settings) =>
    [
        new { type = "mixed", tag = "in", listen = "127.0.0.1", listen_port = settings.LocalProxyPort },
    ];

    private static object BuildOutbound(VpnServerConfiguration c)
    {
        object? transport = c.Transport switch
        {
            VpnTransportKind.Ws when c.Path is not null || c.HostHeader is not null => new
            {
                type = "ws",
                path = c.Path,
                headers = c.HostHeader is null ? null : new { Host = c.HostHeader },
                max_early_data = c.MaxEarlyData > 0 ? (int?)c.MaxEarlyData : null,
                early_data_header_name = c.MaxEarlyData > 0 ? "Sec-WebSocket-Protocol" : null,
            },
            VpnTransportKind.Grpc => new { type = "grpc", service_name = c.ServiceName },
            _ => null,
        };

        // reality-клиент обязан использовать uTLS; отпечаток из ссылки, при отсутствии — chrome.
        var fingerprint = c.Fingerprint ?? (c.Security == VpnSecurityKind.Reality ? "chrome" : null);
        object? tls = c.Security == VpnSecurityKind.None
            ? null
            : new
            {
                enabled = true,
                server_name = c.ServerName,
                alpn = c.Alpn,
                utls = fingerprint is null ? null : new { enabled = true, fingerprint },
                reality = c.Security == VpnSecurityKind.Reality
                    ? new { enabled = true, public_key = c.RealityPublicKey, short_id = c.RealityShortId }
                    : null,
            };

        return c.Protocol switch
        {
            VpnProtocolKind.Vmess => new
            {
                type = "vmess",
                tag = "proxy",
                server = c.Host,
                server_port = c.Port,
                uuid = c.Uuid,
                security = c.SecurityCipher ?? "auto",
                alter_id = c.AlterId,
                transport,
                tls,
            },
            VpnProtocolKind.Vless => new
            {
                type = "vless",
                tag = "proxy",
                server = c.Host,
                server_port = c.Port,
                uuid = c.Uuid,
                flow = c.Flow,
                transport,
                tls,
            },
            VpnProtocolKind.Trojan => new
            {
                type = "trojan",
                tag = "proxy",
                server = c.Host,
                server_port = c.Port,
                password = c.Password,
                transport,
                tls,
            },
            VpnProtocolKind.Shadowsocks => new
            {
                type = "shadowsocks",
                tag = "proxy",
                server = c.Host,
                server_port = c.Port,
                method = c.Method,
                password = c.Password,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(c), c.Protocol, "Unsupported outbound protocol"),
        };
    }
}
