using System.Net;
using System.Net.Sockets;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.ConfigurationParsing;

/// <summary>Resolve host names so the privileged engine connects to a validated literal IP.</summary>
public interface IServerAddressResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>System DNS resolver used by the privileged service.</summary>
public sealed class SystemServerAddressResolver : IServerAddressResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
        => Dns.GetHostAddressesAsync(host, cancellationToken);
}

/// <summary>
/// Pins a VPN endpoint to a public address before it is handed to the privileged engine.
/// The original TLS server name remains untouched, so SNI/Reality/Host-header behaviour
/// is preserved while DNS is no longer consulted by sing-box at connection time.
/// </summary>
public static class ServerEndpointPinner
{
    public static async Task<VpnServerConfiguration> PinPublicAddressAsync(
        VpnServerConfiguration configuration,
        IServerAddressResolver addressResolver,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(addressResolver);

        if (IPAddress.TryParse(configuration.Host, out var literalAddress))
        {
            if (!VpnServerConfigurationValidator.IsPublicAddress(literalAddress))
            {
                throw new InvalidDataException("VPN endpoint IP address is not globally routable.");
            }

            return configuration;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await addressResolver.ResolveAsync(configuration.Host, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            throw new InvalidDataException("VPN endpoint DNS resolution failed.", ex);
        }

        if (addresses.Length == 0)
        {
            throw new InvalidDataException("VPN endpoint DNS resolution returned no addresses.");
        }

        // Reject the complete answer set if even one address is non-public. Do not
        // select only the public member of a mixed private/public DNS response.
        if (addresses.Any(address => !VpnServerConfigurationValidator.IsPublicAddress(address)))
        {
            throw new InvalidDataException("VPN endpoint DNS returned a private, local, or reserved IP address.");
        }

        // Prefer IPv4 where present for compatibility, otherwise retain IPv6-only nodes.
        var selectedAddress = addresses.FirstOrDefault(
            address => address.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];

        // sing-box must connect to the pinned address, but the TLS identity must stay
        // bound to the original DNS host. Older catalog links often omit SNI and WS
        // Host explicitly; in those cases the hostname is the correct default.
        var originalHost = configuration.Host.TrimEnd('.');
        var serverName = configuration.ServerName;
        if (configuration.Security != VpnSecurityKind.None && string.IsNullOrWhiteSpace(serverName))
        {
            serverName = originalHost;
        }

        var hostHeader = configuration.HostHeader;
        if (configuration.Transport == VpnTransportKind.Ws && string.IsNullOrWhiteSpace(hostHeader))
        {
            hostHeader = originalHost;
        }

        return configuration with
        {
            Host = selectedAddress.ToString(),
            ServerName = serverName,
            HostHeader = hostHeader,
        };
    }
}
