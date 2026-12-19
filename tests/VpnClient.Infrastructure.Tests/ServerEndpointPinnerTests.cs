using System.Net;
using System.Net.Sockets;
using VpnClient.Core.Models;
using VpnClient.Infrastructure.ConfigurationParsing;

namespace VpnClient.Infrastructure.Tests;

public sealed class ServerEndpointPinnerTests
{
    [Fact]
    public async Task Replaces_dns_name_with_a_public_literal_and_preserves_tls_server_name()
    {
        var resolver = new StaticAddressResolver(IPAddress.Parse("2001:4860:4860::8888"), IPAddress.Parse("93.184.216.34"));
        var configuration = MakeConfiguration();

        var pinned = await ServerEndpointPinner.PinPublicAddressAsync(configuration, resolver);

        Assert.Equal("93.184.216.34", pinned.Host);
        Assert.Equal("vpn.example.net", pinned.ServerName);
        Assert.Equal("vpn.example.net", resolver.LastHost);
    }

    [Fact]
    public async Task Defaults_missing_tls_server_name_to_the_original_dns_host()
    {
        var resolver = new StaticAddressResolver(IPAddress.Parse("93.184.216.34"));
        var configuration = MakeConfiguration() with { ServerName = string.Empty };

        var pinned = await ServerEndpointPinner.PinPublicAddressAsync(configuration, resolver);

        Assert.Equal("93.184.216.34", pinned.Host);
        Assert.Equal("vpn.example.net", pinned.ServerName);
    }

    [Fact]
    public async Task Defaults_missing_websocket_host_header_to_the_original_dns_host()
    {
        var resolver = new StaticAddressResolver(IPAddress.Parse("93.184.216.34"));
        var configuration = MakeConfiguration() with
        {
            Transport = VpnTransportKind.Ws,
            ServerName = string.Empty,
            HostHeader = string.Empty,
        };

        var pinned = await ServerEndpointPinner.PinPublicAddressAsync(configuration, resolver);

        Assert.Equal("vpn.example.net", pinned.ServerName);
        Assert.Equal("vpn.example.net", pinned.HostHeader);
        Assert.Equal("93.184.216.34", pinned.Host);
    }

    [Fact]
    public async Task Rejects_a_mixed_public_and_private_dns_answer_set()
    {
        var resolver = new StaticAddressResolver(
            IPAddress.Parse("93.184.216.34"),
            IPAddress.Loopback);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ServerEndpointPinner.PinPublicAddressAsync(MakeConfiguration(), resolver));
    }

    [Fact]
    public async Task Rejects_dns_answers_that_are_only_private_or_reserved()
    {
        var resolver = new StaticAddressResolver(IPAddress.Parse("10.0.0.10"));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ServerEndpointPinner.PinPublicAddressAsync(MakeConfiguration(), resolver));
    }

    [Fact]
    public async Task Rejects_empty_dns_answer_set()
    {
        var resolver = new StaticAddressResolver();

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ServerEndpointPinner.PinPublicAddressAsync(MakeConfiguration(), resolver));
    }

    [Fact]
    public async Task Does_not_resolve_an_already_literal_public_address()
    {
        var resolver = new StaticAddressResolver();
        var configuration = MakeConfiguration() with { Host = "8.8.8.8" };

        var pinned = await ServerEndpointPinner.PinPublicAddressAsync(configuration, resolver);

        Assert.Equal("8.8.8.8", pinned.Host);
        Assert.Null(resolver.LastHost);
    }

    [Fact]
    public async Task Rejects_a_non_public_literal_address_without_dns()
    {
        var resolver = new StaticAddressResolver();
        var configuration = MakeConfiguration() with { Host = "192.168.1.10" };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ServerEndpointPinner.PinPublicAddressAsync(configuration, resolver));

        Assert.Null(resolver.LastHost);
    }

    [Fact]
    public async Task Uses_ipv6_when_the_dns_answer_is_ipv6_only()
    {
        var resolver = new StaticAddressResolver(IPAddress.Parse("2001:4860:4860::8888"));

        var pinned = await ServerEndpointPinner.PinPublicAddressAsync(MakeConfiguration(), resolver);

        Assert.Equal("2001:4860:4860::8888", pinned.Host);
    }

    private static VpnServerConfiguration MakeConfiguration() => new()
    {
        Protocol = VpnProtocolKind.Trojan,
        Transport = VpnTransportKind.Tcp,
        Security = VpnSecurityKind.Tls,
        Host = "vpn.example.net",
        Port = 443,
        Password = "test-credential",
        ServerName = "vpn.example.net",
    };

    private sealed class StaticAddressResolver(params IPAddress[] addresses) : IServerAddressResolver
    {
        public string? LastHost { get; private set; }

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastHost = host;
            return Task.FromResult(addresses);
        }
    }
}
