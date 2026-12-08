using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Vpn.Connection;

namespace VpnClient.Vpn.Tests;

public class ConnectionManagerRouterTests
{
    [Fact]
    public async Task Upgrade_switches_when_disconnected()
    {
        var local = new ScriptedConnectionManager { State = VpnConnectionState.Disconnected };
        var remote = new ScriptedConnectionManager();
        var router = new ConnectionManagerRouter(local);

        Assert.True(await router.TryUpgradeAsync(remote));

        var server = MakeServer();
        await router.ConnectAsync(server);

        Assert.Same(remote, router.Current);
        Assert.Single(remote.ConnectedWith);
        Assert.Empty(local.ConnectedWith);
    }

    [Fact]
    public async Task Upgrade_deferred_while_connected_applies_on_disconnect()
    {
        var local = new ScriptedConnectionManager();
        var router = new ConnectionManagerRouter(local);
        var server = MakeServer();
        await router.ConnectAsync(server);
        Assert.Equal(VpnConnectionState.Connected, await router.GetConnectionStateAsync());

        // Служба стала доступна в момент локального подключения.
        var remote = new ScriptedConnectionManager();
        Assert.False(await router.TryUpgradeAsync(remote));
        router.DeferUpgrade(remote);

        await router.DisconnectAsync();
        Assert.Same(remote, router.Current);
        Assert.Equal(1, local.DisconnectCalls);
    }

    [Fact]
    public async Task Connect_waits_until_backend_handover_finishes()
    {
        var stateReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueStateRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var local = new ScriptedConnectionManager
        {
            State = VpnConnectionState.Disconnected,
            StateReadStarted = stateReadStarted,
            ContinueStateRead = continueStateRead,
        };
        var remote = new ScriptedConnectionManager();
        var router = new ConnectionManagerRouter(local);
        var server = MakeServer();

        var upgrade = router.TryUpgradeAsync(remote);
        await stateReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var connect = router.ConnectAsync(server);
        await Task.Delay(50);
        Assert.False(connect.IsCompleted); // serialized behind the in-progress handover

        continueStateRead.SetResult();
        Assert.True(await upgrade);
        await connect;

        Assert.Same(remote, router.Current);
        Assert.Single(remote.ConnectedWith);
        Assert.Empty(local.ConnectedWith);
    }

    [Fact]
    public async Task Delegates_current_server_and_state()
    {
        var local = new ScriptedConnectionManager { CurrentServer = MakeServer("abc") };
        var router = new ConnectionManagerRouter(local);

        Assert.Equal("abc", router.CurrentServer?.Id);
        Assert.Equal(await local.GetConnectionStateAsync(), await router.GetConnectionStateAsync());
    }

    private static VpnServer MakeServer(string id = "srv") => new()
    {
        Id = id,
        CountryCode = "de",
        DisplayName = id,
        Host = "h.example.com",
        Port = 443,
        ConfigurationReference = $"ref-{id}",
    };
}
