using VpnClient.Core.Models;
using VpnClient.Infrastructure.ConfigurationParsing;

namespace VpnClient.Infrastructure.Tests;

public class ShareLinkParserTests
{
    private static string B64(string value) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));

    [Fact]
    public void Parses_shadowsocks_with_plain_userinfo()
    {
        var link = $"ss://{Uri.EscapeDataString("aes-256-gcm:pass word")}@1.2.3.4:8388#SS%20Node";

        var ok = ShareLinkParser.TryParse(link, out var config, out var name);

        Assert.True(ok);
        Assert.Equal(VpnProtocolKind.Shadowsocks, config.Protocol);
        Assert.Equal("aes-256-gcm", config.Method);
        Assert.Equal("pass word", config.Password);
        Assert.Equal("1.2.3.4", config.Host);
        Assert.Equal(8388, config.Port);
        Assert.Equal("SS Node", name);
    }

    [Fact]
    public void Parses_shadowsocks_with_base64_userinfo()
    {
        var userinfo = B64("aes-128-gcm:secret");
        var link = $"ss://{userinfo}@9.9.9.9:443";

        Assert.True(ShareLinkParser.TryParse(link, out var config, out _));
        Assert.Equal("aes-128-gcm", config.Method);
        Assert.Equal("secret", config.Password);
    }

    [Fact]
    public void Parses_vmess_ws_tls_with_ed_param_and_sni_from_host()
    {
        var json = """
        {"v":"2","ps":"vm node","add":"a.example.com","port":"443","id":"11111111-2222-3333-4444-555555555555",
         "aid":"0","scy":"auto","net":"ws","host":"cdn.example.com","path":"/ws?ed=2048","tls":"tls","sni":null}
        """;
        var link = "vmess://" + B64(json);

        var ok = ShareLinkParser.TryParse(link, out var config, out var name);

        Assert.True(ok);
        Assert.Equal(VpnProtocolKind.Vmess, config.Protocol);
        Assert.Equal(VpnTransportKind.Ws, config.Transport);
        Assert.Equal(VpnSecurityKind.Tls, config.Security);
        Assert.Equal("11111111-2222-3333-4444-555555555555", config.Uuid);
        Assert.Equal("/ws", config.Path);
        Assert.Equal(2048, config.MaxEarlyData);
        Assert.Equal("cdn.example.com", config.HostHeader);
        Assert.Equal("cdn.example.com", config.ServerName); // sni=null → из host
        Assert.Equal("vm node", name);
    }

    [Fact]
    public void Parses_vless_reality()
    {
        var link = "vless://uuid-123@5.5.5.5:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=x.example.com&fp=chrome&pbk=PBKVALUE&sid=AB12&type=tcp#Reality%20Node";

        var ok = ShareLinkParser.TryParse(link, out var config, out var name);

        Assert.True(ok);
        Assert.Equal(VpnProtocolKind.Vless, config.Protocol);
        Assert.Equal(VpnSecurityKind.Reality, config.Security);
        Assert.Equal("uuid-123", config.Uuid);
        Assert.Equal("xtls-rprx-vision", config.Flow);
        Assert.Equal("x.example.com", config.ServerName);
        Assert.Equal("chrome", config.Fingerprint);
        Assert.Equal("PBKVALUE", config.RealityPublicKey);
        Assert.Equal("AB12", config.RealityShortId);
        Assert.Equal("Reality Node", name);
    }

    [Fact]
    public void Parses_vless_grpc_tls_with_h2_alpn_rule()
    {
        var link = "vless://uuid-9@7.7.7.7:443?security=tls&type=grpc&serviceName=gs1&host=cdn.io#grpc";

        Assert.True(ShareLinkParser.TryParse(link, out var config, out _));
        Assert.Equal(VpnTransportKind.Grpc, config.Transport);
        Assert.NotNull(config.Alpn);
        Assert.Contains("h2", config.Alpn);
        Assert.Equal("gs1", config.ServiceName);
    }

    [Fact]
    public void Parses_trojan_with_implicit_tls()
    {
        var link = "trojan://pass%40word@3.3.3.3:443#tj";

        Assert.True(ShareLinkParser.TryParse(link, out var config, out _));
        Assert.Equal(VpnProtocolKind.Trojan, config.Protocol);
        Assert.Equal("pass@word", config.Password);
        Assert.Equal(VpnSecurityKind.Tls, config.Security); // trojan всегда TLS
        Assert.Equal("3.3.3.3", config.ServerName);
    }

    [Fact]
    public void Rejects_unknown_scheme_and_garbage()
    {
        Assert.False(ShareLinkParser.TryParse("hysteria2://x@h:443", out _, out _));
        Assert.False(ShareLinkParser.TryParse("not a link", out _, out _));
        Assert.False(ShareLinkParser.TryParse("", out _, out _));
    }

    [Fact]
    public void Parses_vmess_with_numeric_port_and_aid()
    {
        var json = """
        {"v":"2","ps":"num","add":"h.example.com","port":8443,"id":"u1","aid":0,"net":"tcp","tls":"none"}
        """;
        var link = "vmess://" + B64(json);

        Assert.True(ShareLinkParser.TryParse(link, out var config, out _));
        Assert.Equal(8443, config.Port);
        Assert.Equal(VpnTransportKind.Tcp, config.Transport);
        Assert.Equal(VpnSecurityKind.None, config.Security);
    }

    [Fact]
    public void Normalizer_strips_provider_mention_from_display_name()
    {
        var json = """
        {"v":"2","ps":"🇩🇪[www.v2nodes.com] vmess-DE-1","add":"h.example.com","port":"443","id":"u","aid":"0","net":"tcp","tls":"tls"}
        """;
        var link = "vmess://" + B64(json);

        ShareLinkParser.TryParse(link, out var config, out _);
        var server = ServerNormalizer.Create("de", config, "🇩🇪[www.v2nodes.com] vmess-DE-1", DateTimeOffset.UtcNow);

        Assert.Equal("🇩🇪 DE-1", server.DisplayName);
    }

    [Theory]
    [InlineData("vless-DE-16054594", "DE-16054594")]     // типичное имя источника
    [InlineData("🇩🇪[www.v2nodes.com] vless-DE-5", "🇩🇪 DE-5")]
    [InlineData("Trojan-US-7", "US-7")]
    [InlineData("ss-JP-2", "JP-2")]
    [InlineData("Berlin premium", "Berlin premium")]     // без протокола — не трогаем
    public void Normalizer_strips_protocol_prefix(string source, string expected)
    {
        var config = new VpnServerConfiguration
        {
            Protocol = VpnProtocolKind.Vless,
            Transport = VpnTransportKind.Tcp,
            Security = VpnSecurityKind.Tls,
            Host = "h.example.com",
            Port = 443,
        };

        var server = ServerNormalizer.Create("de", config, source, DateTimeOffset.UtcNow);

        Assert.Equal(expected, server.DisplayName);
    }

    [Fact]
    public void Different_configs_get_different_references()
    {
        var link1 = "trojan://pa@1.1.1.1:443#a";
        var link2 = "trojan://pb@1.1.1.1:443#b";

        ShareLinkParser.TryParse(link1, out var c1, out _);
        ShareLinkParser.TryParse(link2, out var c2, out _);

        Assert.NotEqual(ServerNormalizer.ConfigurationReference(c1), ServerNormalizer.ConfigurationReference(c2));
    }
}
