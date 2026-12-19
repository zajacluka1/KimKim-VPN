using VpnClient.Vpn.Connection;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.Vpn.Tests;

public class TunnelVerificationTests
{
    [Fact]
    public async Task Verifier_requires_exit_ip_to_differ_from_direct()
    {
        var prober = new FakeTunnelProber { InternetOk = true, ExitIp = "1.2.3.4" };
        var verifier = TunnelVerification.CreateVerifier(prober, directExitIp: "1.2.3.4");

        // Туннель отвечает, но внешний IP не сменился — трафик идёт мимо (кейс тестовой VM).
        Assert.False(await verifier(CancellationToken.None));

        prober.ExitIp = "5.6.7.8";
        Assert.True(await verifier(CancellationToken.None));
    }

    [Fact]
    public async Task Verifier_does_not_log_public_ip_addresses()
    {
        const string directIp = "203.0.113.10";
        const string exitIp = "198.51.100.20";
        var prober = new FakeTunnelProber { InternetOk = true, ExitIp = exitIp };
        var logMessages = new List<string>();
        var verifier = TunnelVerification.CreateVerifier(prober, directIp, logMessages.Add);

        Assert.True(await verifier(CancellationToken.None));

        var log = string.Join(Environment.NewLine, logMessages);
        Assert.DoesNotContain(directIp, log, StringComparison.Ordinal);
        Assert.DoesNotContain(exitIp, log, StringComparison.Ordinal);
        Assert.Contains("exitIpChanged=True", log, StringComparison.Ordinal);
        Assert.Contains("via=", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verifier_skips_ip_comparison_when_direct_ip_unknown()
    {
        var prober = new FakeTunnelProber { InternetOk = true, ExitIp = "1.2.3.4" };
        var verifier = TunnelVerification.CreateVerifier(prober, directExitIp: null);

        Assert.True(await verifier(CancellationToken.None));
    }

    [Fact]
    public async Task Verifier_fails_when_probe_fails()
    {
        var prober = new FakeTunnelProber { InternetOk = false };
        var verifier = TunnelVerification.CreateVerifier(prober, directExitIp: "1.2.3.4");

        Assert.False(await verifier(CancellationToken.None));
    }
}
