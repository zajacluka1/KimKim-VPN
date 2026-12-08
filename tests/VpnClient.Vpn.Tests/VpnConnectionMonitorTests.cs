using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Vpn.Engines;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.Vpn.Tests;

internal sealed class FakeClashApiClient : IClashApiClient
{
    public bool Alive { get; set; } = true;

    public long? DownloadTotal { get; set; }

    public long? UploadTotal { get; set; }

    public Task<ClashApiSnapshot> FetchAsync(SingBoxRunSettings settings, CancellationToken cancellationToken = default)
        => Task.FromResult(new ClashApiSnapshot(Alive, DownloadTotal, UploadTotal));
}

internal sealed class FakeTunnelProber : ITunnelProber
{
    public bool InternetOk { get; set; } = true;

    public string? ExitIp { get; set; } = "203.0.113.7";

    public Task<bool> ProbeAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(InternetOk);

    public Task<string?> GetExitIpAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(ExitIp);

    public Task<ProbeDetails> ProbeDetailedAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new ProbeDetails(InternetOk, InternetOk ? "fake://probe" : null, ExitIp));
}

public class VpnConnectionMonitorTests : IDisposable
{
    private readonly FakeEngineController _engine = new() { Running = true };
    private readonly FakeClashApiClient _clash = new() { Alive = true, DownloadTotal = 1000, UploadTotal = 500 };
    private readonly FakeTunnelProber _prober = new() { InternetOk = true };
    private readonly VpnConnectionMonitor _monitor;

    public VpnConnectionMonitorTests()
    {
        _monitor = new VpnConnectionMonitor(
            _engine,
            () => new SingBoxRunSettings(SingBoxRunMode.Proxy, 1, 2, "s"),
            _clash,
            _prober,
            TimeSpan.FromMilliseconds(50),
            NullLogger<VpnConnectionMonitor>.Instance);
    }

    [Fact]
    public async Task Healthy_cycle_emits_snapshot_with_traffic_and_uptime()
    {
        var snapshots = new List<MonitorSnapshot>();
        _monitor.Snapshot += (_, s) => snapshots.Add(s);
        await _monitor.StartAsync();

        await UntilAsync(() => snapshots.Count >= 2);
        await _monitor.StopAsync();

        var last = snapshots[^1];
        Assert.Equal(VpnLinkState.Healthy, last.State);
        Assert.Equal(1000, last.BytesDownloaded);
        Assert.Equal(500, last.BytesUploaded);
        Assert.NotNull(last.Uptime);
    }

    [Fact]
    public async Task Single_probe_failure_is_unstable_without_connection_lost()
    {
        var lost = false;
        _monitor.ConnectionLost += (_, _) => lost = true;
        await _monitor.StartAsync();
        await UntilAsync(() => _monitor.Last is not null);

        _prober.InternetOk = false; // первая неудача
        await _monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Equal(VpnLinkState.Unstable, _monitor.Last!.State);
        Assert.Equal("tunnel-no-internet", _monitor.Last.Detail);
        Assert.False(lost);

        await _monitor.StopAsync();
    }

    [Fact]
    public async Task Confirmed_engine_death_raises_connection_lost_once()
    {
        var lostCount = 0;
        _monitor.ConnectionLost += (_, _) => lostCount++;
        await _monitor.StartAsync();
        await UntilAsync(() => _monitor.Last?.State == VpnLinkState.Healthy);

        _engine.Running = false; // движок умер без команды Stop
        await _monitor.CheckOnceAsync(CancellationToken.None); // первая — Unstable
        await _monitor.CheckOnceAsync(CancellationToken.None); // вторая — Down + событие
        await _monitor.CheckOnceAsync(CancellationToken.None); // третья — без повторного события

        Assert.Equal(VpnLinkState.Down, _monitor.Last!.State);
        Assert.Equal("engine-not-running", _monitor.Last.Detail);
        Assert.Equal(1, lostCount);

        await _monitor.StopAsync();
    }

    [Fact]
    public async Task Recovery_resets_failure_streaks()
    {
        var lost = false;
        _monitor.ConnectionLost += (_, _) => lost = true;
        await _monitor.StartAsync();
        await UntilAsync(() => _monitor.Last?.State == VpnLinkState.Healthy);

        _clash.Alive = false;
        await _monitor.CheckOnceAsync(CancellationToken.None);
        _clash.Alive = true; // восстановилось до подтверждения сбоя
        await _monitor.CheckOnceAsync(CancellationToken.None);

        Assert.Equal(VpnLinkState.Healthy, _monitor.Last!.State);
        Assert.False(lost);

        await _monitor.StopAsync();
    }

    private static async Task UntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail("Condition was not met within timeout");
    }

    public void Dispose() => _monitor.Dispose();
}
