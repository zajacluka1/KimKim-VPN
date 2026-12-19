using VpnClient.Core.Models;
using VpnClient.Infrastructure.ConfigurationParsing;

namespace VpnClient.Infrastructure.Tests;

public sealed class VpnServerConfigurationValidatorTests
{
    [Fact]
    public void Accepts_a_well_formed_catalog_entry()
    {
        var (server, configuration) = CreateValidRequest();

        VpnServerConfigurationValidator.Validate(server, configuration);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.10.10.10")]
    [InlineData("192.168.1.20")]
    [InlineData("169.254.10.2")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("4000::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2001:10::1")]
    [InlineData("2002:0808:0808::1")]
    [InlineData("3fff::1")]
    [InlineData("5f00::1")]
    [InlineData("localhost")]
    [InlineData("localhost.")]
    [InlineData("router")]
    [InlineData("vpn.internal")]
    [InlineData("vpn.lan")]
    [InlineData("vpn.home")]
    [InlineData("vpn.test")]
    [InlineData("vpn.invalid")]
    [InlineData("vpn.example")]
    public void Rejects_private_or_local_endpoints(string host)
    {
        var (server, configuration) = CreateValidRequest(host);
        Assert.Throws<InvalidDataException>(() => VpnServerConfigurationValidator.Validate(server, configuration));
    }

    [Theory]
    [InlineData("64:ff9b::808:808", true)]
    [InlineData("64:ff9b::a00:1", false)]
    public void Handles_the_well_known_nat64_prefix_by_validating_its_embedded_ipv4(
        string address,
        bool expectedPublic)
    {
        Assert.Equal(expectedPublic, VpnServerConfigurationValidator.IsPublicAddress(System.Net.IPAddress.Parse(address)));
    }

    [Fact]
    public void Rejects_a_configuration_that_does_not_match_its_reference()
    {
        var (server, configuration) = CreateValidRequest();
        var tampered = configuration with { Password = "attacker-controlled" };

        Assert.Throws<InvalidDataException>(() => VpnServerConfigurationValidator.Validate(server, tampered));
    }

    [Fact]
    public void Rejects_server_metadata_with_a_different_endpoint()
    {
        var (server, configuration) = CreateValidRequest();
        var tamperedServer = new VpnServer
        {
            Id = server.Id,
            CountryCode = server.CountryCode,
            DisplayName = server.DisplayName,
            Host = "other.example.net",
            Port = server.Port,
            ConfigurationReference = server.ConfigurationReference,
        };

        Assert.Throws<InvalidDataException>(() => VpnServerConfigurationValidator.Validate(tamperedServer, configuration));
    }

    [Fact]
    public void Rejects_invalid_protocol_values()
    {
        var (server, configuration) = CreateValidRequest();
        var tampered = configuration with { Protocol = (VpnProtocolKind)999 };

        Assert.Throws<InvalidDataException>(() => VpnServerConfigurationValidator.Validate(server, tampered));
    }

    [Fact]
    public void Rejects_unsupported_transport_combinations()
    {
        var (server, configuration) = CreateValidRequest();
        var tampered = configuration with { Security = VpnSecurityKind.None };

        Assert.Throws<InvalidDataException>(() => VpnServerConfigurationValidator.Validate(server, tampered));
    }

    [Fact]
    public void Rejects_unbounded_or_control_character_fields()
    {
        var (server, configuration) = CreateValidRequest();
        var tampered = configuration with { Path = new string('x', 4097) };

        Assert.Throws<InvalidDataException>(() => VpnServerConfigurationValidator.Validate(server, tampered));

        var controlCharacterConfig = configuration with { ServerName = "vpn.example.net\r\nX-Injected: true" };
        Assert.Throws<InvalidDataException>(() => VpnServerConfigurationValidator.Validate(server, controlCharacterConfig));
    }

    private static (VpnServer Server, VpnServerConfiguration Configuration) CreateValidRequest(
        string host = "vpn.example.net")
    {
        var configuration = new VpnServerConfiguration
        {
            Protocol = VpnProtocolKind.Trojan,
            Transport = VpnTransportKind.Tcp,
            Security = VpnSecurityKind.Tls,
            Host = host,
            Port = 443,
            Password = "not-a-real-password",
            ServerName = "vpn.example.net",
        };

        var server = ServerNormalizer.Create("nl", configuration, "Netherlands test node", DateTimeOffset.UtcNow);
        return (server, configuration);
    }
}
