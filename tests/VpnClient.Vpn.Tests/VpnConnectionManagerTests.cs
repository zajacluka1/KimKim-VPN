using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Vpn.Connection;
using VpnClient.Vpn.Engines;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.Vpn.Tests;

/// <summary>Движок, управляемый сценарием: без реального процесса sing-box.</summary>
internal sealed class FakeEngineController : ISingBoxEngineController
{
    public IReadOnlyList<string> RecentEngineOutput { get; } = [];

    public bool Running { get; set; }

    public int StartCalls { get; private set; }

    public int StopCalls { get; private set; }

    public List<VpnServerConfiguration> StartedConfigurations { get; } = [];

    public Func<VpnServerConfiguration, Task> OnStart { get; set; } = _ => Task.CompletedTask;

    public Task StartAsync(VpnServerConfiguration configuration, SingBoxRunSettings settings, CancellationToken cancellationToken = default)
    {
        StartCalls++;
        StartedConfigurations.Add(configuration);
        return OnStart(configuration);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        StopCalls++;
        Running = false;
        return Task.CompletedTask;
    }

    public Task<bool> IsRunningAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(Running);
}

internal sealed class MapResolver : IConfigurationResolver
{
    public Dictionary<string, VpnServerConfiguration> Map { get; } = [];

    public bool TryResolve(string configurationReference, out VpnServerConfiguration configuration)
        => Map.TryGetValue(configurationReference, out configuration!);
}

public class VpnConnectionManagerTests : IDisposable
{
    private readonly VpnStateMachine _state = new();
    private readonly FakeEngineController _engine = new() { Running = false };
    private readonly MapResolver _resolver = new();
    private readonly VpnConnectionMonitor _monitor;
    private readonly VpnConnectionManager _manager;

    public VpnConnectionManagerTests()
    {
        _monitor = new VpnConnectionMonitor(
            _engine,
            () => _manager?.ActiveSettings,
            new FakeClashApiClient(),
            new FakeTunnelProber(),
            TimeSpan.FromMilliseconds(50),
            NullLogger<VpnConnectionMonitor>.Instance);
        _manager = new VpnConnectionManager(
            _engine,
            _resolver,
            _state,
            () => new SingBoxRunSettings(SingBoxRunMode.Proxy, 0, 0, "s"),
            _monitor);
    }

    [Fact]
    public async Task Successful_connect_walks_states_and_sets_current_server()
    {
        var server = RegisterServer("srv-1");
        _engine.OnStart = _ => Task.Run(() => _engine.Running = true);

        await _manager.ConnectAsync(server);

        Assert.Equal(VpnConnectionState.Connected, _state.Current);
        Assert.Equal("srv-1", _manager.CurrentServer?.Id);
        Assert.Single(_engine.StartedConfigurations);
        Assert.NotNull(_manager.ActiveSettings);

        // Монитор живёт, пока живо подключение (ТЗ §11), и даёт статистику.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        ConnectionStatistics? statistics;
        do
        {
            await Task.Delay(50);
            statistics = await _manager.GetConnectionStatisticsAsync();
        }
        while (statistics is null && DateTime.UtcNow < deadline);
        Assert.NotNull(statistics);

        await _manager.DisconnectAsync();
        Assert.Null(await _manager.GetConnectionStatisticsAsync());
    }

    [Fact]
    public async Task Connect_to_same_running_server_is_noop()
    {
        var server = RegisterServer("srv-1");
        _engine.OnStart = _ => Task.Run(() => _engine.Running = true);
        await _manager.ConnectAsync(server);
        Assert.Equal(1, _engine.StartCalls);

        await _manager.ConnectAsync(server);

        Assert.Equal(1, _engine.StartCalls);
        Assert.Equal(VpnConnectionState.Connected, _state.Current);
    }

    [Fact]
    public async Task Switching_server_disconnects_first()
    {
        var first = RegisterServer("srv-1");
        var second = RegisterServer("srv-2");
        _engine.OnStart = _ => Task.Run(() => _engine.Running = true);
        await _manager.ConnectAsync(first);

        await _manager.ConnectAsync(second);

        Assert.Equal(2, _engine.StartCalls);
        Assert.Equal(1, _engine.StopCalls); // разрыв старого соединения перед новым
        Assert.Equal("srv-2", _manager.CurrentServer?.Id);
        Assert.Equal(VpnConnectionState.Connected, _state.Current);
    }

    [Fact]
    public async Task Disconnect_is_idempotent()
    {
        var server = RegisterServer("srv-1");
        _engine.OnStart = _ => Task.Run(() => _engine.Running = true);
        await _manager.ConnectAsync(server);

        await _manager.DisconnectAsync();
        await _manager.DisconnectAsync();
        await _manager.DisconnectAsync();

        Assert.Equal(VpnConnectionState.Disconnected, _state.Current);
        Assert.Null(_manager.CurrentServer);
        Assert.Equal(1, _engine.StopCalls);
    }

    [Fact]
    public async Task Disconnect_after_unexpected_engine_exit_cleans_monitor_and_returns_to_disconnected()
    {
        var server = RegisterServer("srv-engine-exited");
        _engine.OnStart = _ => Task.Run(() => _engine.Running = true);
        await _manager.ConnectAsync(server);

        // Simulate the child process exiting outside the manager's Stop path.
        _engine.Running = false;
        _state.Force(VpnConnectionState.Error);

        await _manager.DisconnectAsync();

        Assert.Equal(VpnConnectionState.Disconnected, _state.Current);
        Assert.Null(_manager.CurrentServer);
        Assert.Null(_manager.ActiveSettings);
        Assert.False(_engine.Running);
        Assert.Null(await _manager.GetConnectionStatisticsAsync());
    }

    [Fact]
    public async Task Connect_failure_sets_error_state_and_stops_engine()
    {
        var server = RegisterServer("srv-1");
        _engine.OnStart = _ => Task.FromException(new VpnException(new VpnError(
            VpnErrorCode.TunnelInitializationFailed, "x", "boom", isRetryable: true)));

        await Assert.ThrowsAnyAsync<VpnException>(() => _manager.ConnectAsync(server));

        Assert.Equal(VpnConnectionState.Error, _state.Current);
        Assert.Equal(1, _engine.StopCalls);
        Assert.False(_engine.Running);
    }

    [Fact]
    public async Task Unknown_configuration_fails_with_invalid_configuration()
    {
        var server = MakeServer("srv-x", "missing-ref");

        var ex = await Assert.ThrowsAsync<VpnException>(() => _manager.ConnectAsync(server));

        Assert.Equal(VpnErrorCode.InvalidConfiguration, ex.Error.Code);
        Assert.Equal(VpnConnectionState.Error, _state.Current);
        Assert.Equal(0, _engine.StartCalls);
    }

    [Fact]
    public async Task Connect_cancellation_returns_to_disconnected_and_stops_engine()
    {
        var server = RegisterServer("srv-slow");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        // Фейк движка обязан уважать токен — как реальный адаптер (StartupGrace/HTTP).
        _engine.OnStart = _ => { _engine.Running = true; return Task.Delay(TimeSpan.FromSeconds(30), cts.Token); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _manager.ConnectAsync(server, cts.Token));

        Assert.Equal(VpnConnectionState.Disconnected, _state.Current);
        await UntilEngineStoppedAsync();
        Assert.Null(_manager.CurrentServer);
    }

    [Fact]
    public async Task Connect_again_after_error_recovers()
    {
        var server = RegisterServer("srv-flaky");
        var fail = true;
        _engine.OnStart = _ => fail
            ? Task.FromException(new VpnException(new VpnError(
                VpnErrorCode.ServerUnavailable, "x", "scripted", isRetryable: true)))
            : Task.Run(() => _engine.Running = true);

        await Assert.ThrowsAnyAsync<VpnException>(() => _manager.ConnectAsync(server));
        Assert.Equal(VpnConnectionState.Error, _state.Current);

        fail = false;
        await _manager.ConnectAsync(server);

        Assert.Equal(VpnConnectionState.Connected, _state.Current);
    }

    [Fact]
    public async Task Tunnel_verification_failure_blocks_connected_state()
    {
        var server = RegisterServer("srv-dead-tunnel");
        _engine.OnStart = _ => Task.Run(() => _engine.Running = true);
        var verifierCalls = 0;
        Func<CancellationToken, Task<bool>> verifier = _ => { verifierCalls++; return Task.FromResult(false); };

        using var strict = new VpnConnectionManager(
            _engine,
            _resolver,
            new VpnStateMachine(),
            () => new SingBoxRunSettings(SingBoxRunMode.Proxy, 0, 0, "s"),
            MakeMonitor(out _),
            tunnelVerifier: verifier);

        var ex = await Assert.ThrowsAsync<VpnException>(() => strict.ConnectAsync(server));

        Assert.Equal(VpnErrorCode.ServerUnavailable, ex.Error.Code);
        Assert.Equal(VpnConnectionState.Error, strict.State.Current);
        Assert.Equal(1, _engine.StopCalls); // движок остановлен при провале верификации
        Assert.Equal(6, verifierCalls); // 6 итераций повтора VerifyRetryDelays
    }

    /// <summary>
    /// Регрессия VM-инцидента: пробер читает ActiveSettings, которые раньше
    /// проставлялись только ПОСЛЕ верификации — она всегда получала null и
    /// «не проходила» при живом туннеле.
    /// </summary>
    [Fact]
    public async Task Verifier_sees_run_settings_during_verification()
    {
        var server = RegisterServer("srv-order");
        _engine.OnStart = _ => Task.Run(() => _engine.Running = true);

        VpnConnectionManager? managerRef = null;
        var strict = new VpnConnectionManager(
            _engine,
            _resolver,
            new VpnStateMachine(),
            () => new SingBoxRunSettings(SingBoxRunMode.Proxy, 23334, 23335, "s"),
            MakeMonitor(out _),
            tunnelVerifier: _ => Task.FromResult(managerRef?.ActiveSettings is not null));
        managerRef = strict;

        await strict.ConnectAsync(server);

        Assert.Equal(VpnConnectionState.Connected, strict.State.Current);
    }

    [Fact]
    public async Task Tunnel_verification_success_allows_connected()
    {
        var server = RegisterServer("srv-live-tunnel");
        _engine.OnStart = _ => Task.Run(() => _engine.Running = true);

        using var strict = new VpnConnectionManager(
            _engine,
            _resolver,
            new VpnStateMachine(),
            () => new SingBoxRunSettings(SingBoxRunMode.Proxy, 0, 0, "s"),
            MakeMonitor(out _),
            tunnelVerifier: _ => Task.FromResult(true));

        await strict.ConnectAsync(server);

        Assert.Equal(VpnConnectionState.Connected, strict.State.Current);
    }

    private VpnConnectionMonitor MakeMonitor(out FakeEngineController engineRef)
    {
        engineRef = _engine;
        return new VpnConnectionMonitor(
            _engine,
            () => null,
            new FakeClashApiClient(),
            new FakeTunnelProber(),
            TimeSpan.FromSeconds(30),
            NullLogger<VpnConnectionMonitor>.Instance);
    }

    private async Task UntilEngineStoppedAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            if (!_engine.Running)
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail("Engine still running");
    }

    [Fact]
    public async Task Concurrent_connects_are_serialized()
    {
        var a = RegisterServer("srv-a");
        var b = RegisterServer("srv-b");
        var inFlight = 0;
        var maxInFlight = 0;
        _engine.OnStart = _ => Task.Run(async () =>
        {
            var current = Interlocked.Increment(ref inFlight);
            maxInFlight = Math.Max(maxInFlight, current);
            await Task.Delay(50);
            _engine.Running = true;
            Interlocked.Decrement(ref inFlight);
        });

        await Task.WhenAll(_manager.ConnectAsync(a), _manager.ConnectAsync(b));

        Assert.Equal(1, maxInFlight);
        Assert.Equal(VpnConnectionState.Connected, _state.Current);
    }

    private VpnServer RegisterServer(string id)
    {
        var server = MakeServer(id, $"ref-{id}");
        _resolver.Map[$"ref-{id}"] = new VpnServerConfiguration
        {
            Protocol = VpnProtocolKind.Trojan,
            Transport = VpnTransportKind.Tcp,
            Security = VpnSecurityKind.Tls,
            Host = "h.example.com",
            Port = 443,
            Password = "pw",
        };
        return server;
    }

    private static VpnServer MakeServer(string id, string reference) => new()
    {
        Id = id,
        CountryCode = "de",
        DisplayName = id,
        Host = "h.example.com",
        Port = 443,
        ConfigurationReference = reference,
    };

    public void Dispose() => _manager.Dispose();
}
