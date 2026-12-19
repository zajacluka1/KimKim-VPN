using System.Net;
using VpnClient.Core.Models;
using VpnClient.Core.Services;

namespace VpnClient.Infrastructure.ConfigurationParsing;

/// <summary>
/// Validates untrusted GUI-to-service connection payloads before they are retained
/// by the privileged service or used to generate a sing-box configuration.
/// </summary>
public static class VpnServerConfigurationValidator
{
    private const int MaxHostLength = 253;
    private const int MaxPathLength = 4096;
    private const int MaxPasswordLength = 2048;

    public static void Validate(VpnServer? server, VpnServerConfiguration? configuration)
    {
        if (server is null)
        {
            throw new InvalidDataException("Server metadata is missing.");
        }

        if (configuration is null)
        {
            throw new InvalidDataException("Server configuration is missing.");
        }

        if (!CountryCatalog.IsSupported(server.CountryCode))
        {
            throw new InvalidDataException("Server country is not supported.");
        }

        ValidateRequiredText(server.DisplayName, "server display name", 160);
        ValidateRequiredText(server.ConfigurationReference, "configuration reference", 64);
        ValidateRequiredText(server.Id, "server identifier", 16);

        if (server.Port is < 1 or > 65535)
        {
            throw new InvalidDataException("Server port is outside the valid range.");
        }

        ValidateConfiguration(configuration);

        var expectedReference = ServerNormalizer.ConfigurationReference(configuration);
        if (!string.Equals(server.ConfigurationReference, expectedReference, StringComparison.Ordinal)
            || !string.Equals(server.Id, expectedReference[..16], StringComparison.Ordinal))
        {
            throw new InvalidDataException("Server metadata does not match the supplied configuration.");
        }

        if (!string.Equals(server.Host, configuration.Host, StringComparison.OrdinalIgnoreCase)
            || server.Port != configuration.Port)
        {
            throw new InvalidDataException("Server endpoint does not match the supplied configuration.");
        }
    }

    private static void ValidateConfiguration(VpnServerConfiguration configuration)
    {
        if (!Enum.IsDefined(configuration.Protocol)
            || !Enum.IsDefined(configuration.Transport)
            || !Enum.IsDefined(configuration.Security))
        {
            throw new InvalidDataException("Configuration contains an unsupported protocol, transport, or security mode.");
        }

        ValidateHost(configuration.Host);
        if (configuration.Port is < 1 or > 65535)
        {
            throw new InvalidDataException("Configuration port is outside the valid range.");
        }

        ValidateOptionalText(configuration.Uuid, "UUID", 128);
        ValidateOptionalText(configuration.Password, "password", MaxPasswordLength);
        ValidateOptionalText(configuration.Method, "cipher method", 128);
        ValidateOptionalText(configuration.SecurityCipher, "security cipher", 64);
        ValidateOptionalText(configuration.Flow, "flow", 64);
        ValidateOptionalText(configuration.Path, "transport path", MaxPathLength);
        ValidateOptionalText(configuration.HostHeader, "Host header", MaxHostLength);
        ValidateOptionalText(configuration.ServiceName, "gRPC service name", 256);
        ValidateOptionalText(configuration.ServerName, "TLS server name", MaxHostLength);
        ValidateOptionalText(configuration.Fingerprint, "TLS fingerprint", 64);
        ValidateOptionalText(configuration.RealityPublicKey, "Reality public key", 512);
        ValidateOptionalText(configuration.RealityShortId, "Reality short ID", 128);

        if (configuration.MaxEarlyData is < 0 or > 65536)
        {
            throw new InvalidDataException("WebSocket early-data limit is outside the supported range.");
        }

        if (configuration.Alpn is { } alpn)
        {
            if (alpn.Count > 8)
            {
                throw new InvalidDataException("Too many ALPN identifiers were supplied.");
            }

            foreach (var protocol in alpn)
            {
                ValidateRequiredText(protocol, "ALPN identifier", 32);
            }
        }

        switch (configuration.Protocol)
        {
            case VpnProtocolKind.Vmess:
            case VpnProtocolKind.Vless:
                ValidateRequiredText(configuration.Uuid, "UUID", 128);
                break;
            case VpnProtocolKind.Trojan:
                ValidateRequiredText(configuration.Password, "password", MaxPasswordLength);
                if (configuration.Security != VpnSecurityKind.Tls)
                {
                    throw new InvalidDataException("Trojan configurations must use TLS.");
                }
                break;
            case VpnProtocolKind.Shadowsocks:
                ValidateRequiredText(configuration.Method, "cipher method", 128);
                ValidateRequiredText(configuration.Password, "password", MaxPasswordLength);
                if (configuration.Transport != VpnTransportKind.Tcp
                    || configuration.Security != VpnSecurityKind.None)
                {
                    throw new InvalidDataException("The selected Shadowsocks transport or security mode is not supported.");
                }
                break;
            default:
                throw new InvalidDataException("The selected VPN protocol is not supported.");
        }

        if (configuration.Security == VpnSecurityKind.Reality)
        {
            if (configuration.Protocol != VpnProtocolKind.Vless)
            {
                throw new InvalidDataException("Reality is supported only for VLESS configurations.");
            }

            ValidateRequiredText(configuration.RealityPublicKey, "Reality public key", 512);
        }
    }

    private static void ValidateHost(string host)
    {
        ValidateRequiredText(host, "server host", MaxHostLength);

        if (IPAddress.TryParse(host, out var address))
        {
            if (IsNonPublicAddress(address))
            {
                throw new InvalidDataException("Private, loopback, link-local, and reserved IP addresses cannot be used as VPN endpoints.");
            }

            return;
        }

        var dnsName = host.TrimEnd('.');
        if (Uri.CheckHostName(host) != UriHostNameType.Dns
            || !dnsName.Contains('.', StringComparison.Ordinal)
            || string.Equals(dnsName, "localhost", StringComparison.OrdinalIgnoreCase)
            || dnsName.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || dnsName.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || dnsName.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || dnsName.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
            || dnsName.EndsWith(".home", StringComparison.OrdinalIgnoreCase)
            || dnsName.EndsWith(".test", StringComparison.OrdinalIgnoreCase)
            || dnsName.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase)
            || dnsName.EndsWith(".example", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Server host must be a public fully qualified DNS name or public IP address.");
        }
    }

    /// <summary>Returns true only for globally routable unicast endpoint addresses.</summary>
    public static bool IsPublicAddress(IPAddress address)
        => address is not null && !IsNonPublicAddress(address);

    private static bool IsNonPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            var ipv6Bytes = address.GetAddressBytes();
            if (IsIpv6WellKnownNat64Prefix(ipv6Bytes))
            {
                // The well-known NAT64 prefix is globally reachable. Permit it only
                // when the embedded IPv4 endpoint is itself globally routable.
                return IsNonPublicAddress(new IPAddress(ipv6Bytes[12..16]));
            }

            return address.Equals(IPAddress.IPv6Any)
                || address.Equals(IPAddress.IPv6Loopback)
                || address.IsIPv6LinkLocal
                || address.IsIPv6Multicast
                || IsIpv6SiteLocalAddress(address)
                || IsIpv6UniqueLocalAddress(address)
                || IsIpv6DocumentationAddress(address)
                || !IsIpv6GlobalUnicast(ipv6Bytes)
                || IsIpv6SpecialPurposeRange(ipv6Bytes);
        }

        var bytes = address.GetAddressBytes();
        var first = bytes[0];
        var second = bytes[1];

        return first == 0
            || first == 10
            || first == 127
            || first >= 224
            || (first == 169 && second == 254)
            || (first == 172 && second is >= 16 and <= 31)
            || (first == 192 && second == 168)
            || (first == 100 && second is >= 64 and <= 127)
            || (first == 192 && second == 0 && bytes[2] == 0)
            || (first == 192 && second == 0 && bytes[2] == 2)
            || (first == 198 && second is 18 or 19)
            || (first == 198 && second == 51 && bytes[2] == 100)
            || (first == 203 && second == 0 && bytes[2] == 113);
    }

    private static bool IsIpv6GlobalUnicast(byte[] bytes)
        // IANA defines the assignable IPv6 global-unicast range as 2000::/3.
        => bytes.Length == 16 && (bytes[0] & 0xe0) == 0x20;

    private static bool IsIpv6WellKnownNat64Prefix(byte[] bytes)
    {
        if (bytes.Length != 16
            || bytes[0] != 0x00
            || bytes[1] != 0x64
            || bytes[2] != 0xff
            || bytes[3] != 0x9b)
        {
            return false;
        }

        return bytes.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0;
    }

    private static bool IsIpv6SpecialPurposeRange(byte[] bytes)
    {
        // These special-purpose ranges are not accepted as general-purpose VPN server endpoints.
        // The entire 2001::/23 IETF protocol-assignment block is rejected conservatively,
        // including its more-specific special-purpose allocations. 2002::/16 is 6to4;
        // 3fff::/20 is reserved for documentation.
        return (bytes[0] == 0x20 && bytes[1] == 0x01 && (bytes[2] & 0xfe) == 0x00)
            || (bytes[0] == 0x20 && bytes[1] == 0x02)
            || (bytes[0] == 0x3f && bytes[1] == 0xff && (bytes[2] & 0xf0) == 0x00);
    }

    private static bool IsIpv6UniqueLocalAddress(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 16 && (bytes[0] & 0xfe) == 0xfc;
    }

    private static bool IsIpv6SiteLocalAddress(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 16 && bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0xc0;
    }

    private static bool IsIpv6DocumentationAddress(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 16
            && bytes[0] == 0x20
            && bytes[1] == 0x01
            && bytes[2] == 0x0d
            && bytes[3] == 0xb8;
    }

    private static void ValidateRequiredText(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || value.Any(char.IsControl))
        {
            throw new InvalidDataException($"The {field} is empty, too long, or contains control characters.");
        }
    }

    private static void ValidateOptionalText(string? value, string field, int maxLength)
    {
        if (value is not null
            && (value.Length > maxLength || value.Any(char.IsControl)))
        {
            throw new InvalidDataException($"The {field} is too long or contains control characters.");
        }
    }
}
