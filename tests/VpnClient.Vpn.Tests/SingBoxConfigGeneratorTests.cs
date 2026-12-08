using System.Text.Json;
using VpnClient.Core.Models;
using VpnClient.Vpn.Engines;

namespace VpnClient.Vpn.Tests;

public class SingBoxConfigGeneratorTests
{
    private static readonly SingBoxConfigGenerator Generator = new();

    private static SingBoxRunSettings Settings(SingBoxRunMode mode = SingBoxRunMode.Proxy) =>
        new(mode, LocalProxyPort: 23334, ClashApiPort: 23335, ClashApiSecret: "secret-1");

    private static JsonElement OutboundOf(JsonElement config) => config.GetProperty("outbounds")[0];

    [Fact]
    public void Proxy_mode_has_mixed_inbound_and_clash_api()
    {
        var json = Generator.Generate(MakeVmess(), Settings());

        using var config = JsonDocument.Parse(json);
        var inbound = config.RootElement.GetProperty("inbounds")[0];
        Assert.Equal("mixed", inbound.GetProperty("type").GetString());
        Assert.Equal("127.0.0.1", inbound.GetProperty("listen").GetString());
        Assert.Equal(23334, inbound.GetProperty("listen_port").GetInt32());

        var clash = config.RootElement.GetProperty("experimental").GetProperty("clash_api");
        Assert.Equal("127.0.0.1:23335", clash.GetProperty("external_controller").GetString());
        Assert.Equal("secret-1", clash.GetProperty("secret").GetString());
    }

    [Fact]
    public void Tun_mode_has_tun_inbound_routes_and_dns_hijack()
    {
        var json = Generator.Generate(MakeVmess(), Settings(SingBoxRunMode.Tun));

        using var config = JsonDocument.Parse(json);
        var inbound = config.RootElement.GetProperty("inbounds")[0];
        Assert.Equal("tun", inbound.GetProperty("type").GetString());
        Assert.True(inbound.GetProperty("auto_route").GetBoolean());
        Assert.True(inbound.GetProperty("strict_route").GetBoolean());

        var route = config.RootElement.GetProperty("route");
        Assert.True(route.GetProperty("auto_detect_interface").GetBoolean());
        Assert.Equal("proxy", route.GetProperty("final").GetString());
        var rules = route.GetProperty("rules");
        Assert.Contains(rules.EnumerateArray(), r => r.GetProperty("action").GetString() == "hijack-dns");

        var dns = config.RootElement.GetProperty("dns");
        Assert.Equal("dns-remote", dns.GetProperty("final").GetString());
        var dnsServers = dns.GetProperty("servers");
        Assert.Equal("local", dnsServers[0].GetProperty("type").GetString()); // системный резолв адресов серверов
        Assert.Equal("https", dnsServers[1].GetProperty("type").GetString()); // клиентский DNS — DoH через туннель
        Assert.Equal("proxy", dnsServers[1].GetProperty("detour").GetString());
        Assert.Equal("proxy", dnsServers[2].GetProperty("detour").GetString()); // UDP-fallback тоже через туннель
    }

    [Fact]
    public void Vmess_ws_tls_maps_transport_early_data_and_sni()
    {
        var config = MakeVmess();
        var json = Generator.Generate(config, Settings());

        var outbound = OutboundOf(JsonDocument.Parse(json).RootElement);
        Assert.Equal("vmess", outbound.GetProperty("type").GetString());
        Assert.Equal("auto", outbound.GetProperty("security").GetString());

        var transport = outbound.GetProperty("transport");
        Assert.Equal("ws", transport.GetProperty("type").GetString());
        Assert.Equal("/ws", transport.GetProperty("path").GetString());
        Assert.Equal(2048, transport.GetProperty("max_early_data").GetInt32());
        Assert.Equal("Sec-WebSocket-Protocol", transport.GetProperty("early_data_header_name").GetString());
        Assert.Equal("cdn.example.com", transport.GetProperty("headers").GetProperty("Host").GetString());

        var tls = outbound.GetProperty("tls");
        Assert.True(tls.GetProperty("enabled").GetBoolean());
        Assert.Equal("cdn.example.com", tls.GetProperty("server_name").GetString());
    }

    [Fact]
    public void Vless_reality_maps_flow_utls_and_keys()
    {
        var json = Generator.Generate(MakeVlessReality(), Settings());

        var outbound = OutboundOf(JsonDocument.Parse(json).RootElement);
        Assert.Equal("vless", outbound.GetProperty("type").GetString());
        Assert.Equal("xtls-rprx-vision", outbound.GetProperty("flow").GetString());

        var tls = outbound.GetProperty("tls");
        var reality = tls.GetProperty("reality");
        Assert.True(reality.GetProperty("enabled").GetBoolean());
        Assert.Equal("PBK", reality.GetProperty("public_key").GetString());
        Assert.Equal("SID", reality.GetProperty("short_id").GetString());
        Assert.Equal("chrome", tls.GetProperty("utls").GetProperty("fingerprint").GetString());
    }

    [Fact]
    public void Grpc_tls_gets_h2_alpn()
    {
        var json = Generator.Generate(MakeVlessGrpc(), Settings());

        var outbound = OutboundOf(JsonDocument.Parse(json).RootElement);
        var transport = outbound.GetProperty("transport");
        Assert.Equal("grpc", transport.GetProperty("type").GetString());
        Assert.Equal("gs1", transport.GetProperty("service_name").GetString());
        Assert.Equal("h2", outbound.GetProperty("tls").GetProperty("alpn")[0].GetString());
    }

    [Fact]
    public void Trojan_and_shadowsocks_map_credentials()
    {
        var trojanJson = Generator.Generate(MakeTrojan(), Settings());
        var trojan = OutboundOf(JsonDocument.Parse(trojanJson).RootElement);
        Assert.Equal("trojan", trojan.GetProperty("type").GetString());
        Assert.Equal("pw", trojan.GetProperty("password").GetString());
        Assert.True(trojan.GetProperty("tls").GetProperty("enabled").GetBoolean());

        var ssJson = Generator.Generate(MakeShadowsocks(), Settings());
        var ss = OutboundOf(JsonDocument.Parse(ssJson).RootElement);
        Assert.Equal("shadowsocks", ss.GetProperty("type").GetString());
        Assert.Equal("aes-256-gcm", ss.GetProperty("method").GetString());
        Assert.Equal("pw2", ss.GetProperty("password").GetString());
    }

    [Fact]
    public void No_security_leaves_tls_block_out()
    {
        var json = Generator.Generate(MakeVmess(tls: false), Settings());

        var outbound = OutboundOf(JsonDocument.Parse(json).RootElement);
        Assert.False(outbound.TryGetProperty("tls", out _));
    }

    [Fact]
    public void Vless_reality_without_fingerprint_gets_default_chrome_utls()
    {
        // sing-box: "uTLS is required by reality client" — отпечаток обязателен.
        var config = new VpnServerConfiguration
        {
            Protocol = VpnProtocolKind.Vless,
            Transport = VpnTransportKind.Tcp,
            Security = VpnSecurityKind.Reality,
            Host = "5.5.5.5",
            Port = 443,
            Uuid = "u",
            ServerName = "x.example.com",
            RealityPublicKey = "PBK",
            RealityShortId = "SID",
        };

        var json = Generator.Generate(config, Settings());

        var outbound = OutboundOf(JsonDocument.Parse(json).RootElement);
        var tls = outbound.GetProperty("tls");
        Assert.Equal("chrome", tls.GetProperty("utls").GetProperty("fingerprint").GetString());
    }

    private static VpnServerConfiguration MakeVmess(bool tls = true) => new()
    {
        Protocol = VpnProtocolKind.Vmess,
        Transport = tls ? VpnTransportKind.Ws : VpnTransportKind.Tcp,
        Security = tls ? VpnSecurityKind.Tls : VpnSecurityKind.None,
        Host = "a.example.com",
        Port = 443,
        Uuid = "uuid-1",
        Path = "/ws",
        HostHeader = "cdn.example.com",
        MaxEarlyData = 2048,
        ServerName = "cdn.example.com",
    };

    private static VpnServerConfiguration MakeVlessReality() => new()
    {
        Protocol = VpnProtocolKind.Vless,
        Transport = VpnTransportKind.Tcp,
        Security = VpnSecurityKind.Reality,
        Host = "5.5.5.5",
        Port = 443,
        Uuid = "uuid-2",
        Flow = "xtls-rprx-vision",
        ServerName = "x.example.com",
        Fingerprint = "chrome",
        RealityPublicKey = "PBK",
        RealityShortId = "SID",
    };

    private static VpnServerConfiguration MakeVlessGrpc() => new()
    {
        Protocol = VpnProtocolKind.Vless,
        Transport = VpnTransportKind.Grpc,
        Security = VpnSecurityKind.Tls,
        Host = "7.7.7.7",
        Port = 443,
        Uuid = "uuid-3",
        ServiceName = "gs1",
        ServerName = "grpc.example.com",
        Alpn = ["h2"],
    };

    private static VpnServerConfiguration MakeTrojan() => new()
    {
        Protocol = VpnProtocolKind.Trojan,
        Transport = VpnTransportKind.Tcp,
        Security = VpnSecurityKind.Tls,
        Host = "3.3.3.3",
        Port = 443,
        Password = "pw",
        ServerName = "3.3.3.3",
    };

    private static VpnServerConfiguration MakeShadowsocks() => new()
    {
        Protocol = VpnProtocolKind.Shadowsocks,
        Transport = VpnTransportKind.Tcp,
        Security = VpnSecurityKind.None,
        Host = "1.2.3.4",
        Port = 8388,
        Method = "aes-256-gcm",
        Password = "pw2",
    };
}
