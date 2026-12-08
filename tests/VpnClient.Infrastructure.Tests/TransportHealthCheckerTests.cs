using System.Net;
using System.Net.Sockets;
using VpnClient.Core.Models;
using VpnClient.Infrastructure.HealthChecks;

namespace VpnClient.Infrastructure.Tests;

public class TransportHealthCheckerTests
{
    [Fact]
    public async Task Open_tcp_port_reports_available_with_latency()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = MakeServer("127.0.0.1", port);
        var checker = new TransportHealthChecker(TimeSpan.FromSeconds(2));

        var result = await checker.CheckAvailabilityAsync(server);

        Assert.Equal(ServerAvailability.Available, result.Availability);
        Assert.NotNull(result.LatencyMs);
        Assert.True(result.LatencyMs >= 0);
        Assert.Equal(HealthCheckType.Tcp, result.CheckType);
        listener.Stop();
    }

    [Fact]
    public async Task Closed_tcp_port_reports_unavailable()
    {
        // Занимаем и освобождаем порт, чтобы он почти наверняка был закрыт.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var server = MakeServer("127.0.0.1", port);
        var checker = new TransportHealthChecker(TimeSpan.FromMilliseconds(500));

        var result = await checker.CheckAvailabilityAsync(server);

        Assert.Equal(ServerAvailability.Unavailable, result.Availability);
        Assert.Null(result.LatencyMs);
        Assert.Equal("tcp-connect-failed", result.FailureReason);
    }

    private static VpnServer MakeServer(string host, int port) => new()
    {
        Id = "test",
        CountryCode = "us",
        DisplayName = "test",
        Host = host,
        Port = port,
        ConfigurationReference = "test-ref",
    };
}
