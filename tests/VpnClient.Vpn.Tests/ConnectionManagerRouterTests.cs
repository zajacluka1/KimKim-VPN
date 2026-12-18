using System.IO.Pipes;
using System.Text.Json;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Ipc;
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
    public async Task Replacing_backend_disposes_old_deferred_manager_and_clears_its_reference()
    {
        var local = new ScriptedConnectionManager { State = VpnConnectionState.Disconnected };
        var staleDeferred = new ScriptedConnectionManager { State = VpnConnectionState.Disconnected };
        var replacement = new ScriptedConnectionManager { State = VpnConnectionState.Disconnected };
        var router = new ConnectionManagerRouter(local);

        router.DeferUpgrade(staleDeferred);
        Assert.False(staleDeferred.IsActive);

        Assert.True(await router.TryUpgradeAsync(replacement));
        Assert.Same(replacement, router.Current);
        Assert.Equal(1, staleDeferred.DisposeCalls);
        Assert.False(staleDeferred.IsActive);

        await router.DisconnectAsync();
        Assert.Equal(0, staleDeferred.DisconnectCalls);
        Assert.Equal(1, replacement.DisconnectCalls);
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
        Assert.Equal(1, remote.DisconnectCalls);
        Assert.Equal(VpnConnectionState.Disconnected, remote.State);
        Assert.Equal(VpnConnectionState.Disconnected, await router.GetConnectionStateAsync());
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
    public async Task Upgrade_when_service_is_already_connected_keeps_local_state_until_handover_commits()
    {
        var pipeName = $"kimkim-review-{Guid.NewGuid():N}";
        using var pipeServer = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        var keepServerOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverTask = Task.Run(async () =>
        {
            await pipeServer.WaitForConnectionAsync();
            var request = await IpcProtocol.ReadAsync(pipeServer, CancellationToken.None);
            Assert.NotNull(request);
            Assert.Equal(IpcCommands.State, request.Command);

            await IpcProtocol.WriteAsync(
                pipeServer,
                IpcEnvelope.Response(
                    request.Id!,
                    ok: true,
                    payload: new VpnConnectionStateDto(
                        VpnConnectionState.Connected.ToString(),
                        MakeServer("service-active"))),
                CancellationToken.None);

            var ownershipRequest = await IpcProtocol.ReadAsync(pipeServer, CancellationToken.None);
            Assert.NotNull(ownershipRequest);
            Assert.Equal(IpcCommands.SetRecoveryDelegated, ownershipRequest.Command);
            var ownership = ownershipRequest.Payload!.Value.Deserialize<RecoveryDelegationDto>();
            Assert.True(ownership!.GuiOwnsRecovery);
            await IpcProtocol.WriteAsync(
                pipeServer,
                IpcEnvelope.Response(ownershipRequest.Id!, ok: true),
                CancellationToken.None);

            // ClaimRecoveryOwnership refreshes service state after the service's
            // autonomous recovery loop has been drained.
            var refreshedStateRequest = await IpcProtocol.ReadAsync(pipeServer, CancellationToken.None);
            Assert.NotNull(refreshedStateRequest);
            Assert.Equal(IpcCommands.State, refreshedStateRequest.Command);
            await IpcProtocol.WriteAsync(
                pipeServer,
                IpcEnvelope.Response(
                    refreshedStateRequest.Id!,
                    ok: true,
                    payload: new VpnConnectionStateDto(
                        VpnConnectionState.Connected.ToString(),
                        MakeServer("service-active"))),
                CancellationToken.None);
            await keepServerOpen.Task;
        });

        var sharedState = new VpnStateMachine();
        var local = new ScriptedConnectionManager { SharedState = sharedState };
        var remote = new RemoteVpnConnectionManager(
            new VpnServiceIpcClient(pipeName, Environment.ProcessPath),
            sharedState,
            new TestConfigurationResolver());
        remote.SetActive(false);

        var router = new ConnectionManagerRouter(local);

        try
        {
            // No caller-side pre-sync: the router itself must read the already
            // connected service before activation, without leaking state early.
            var publishedStates = new List<VpnConnectionState>();
            remote.StateChanged += (_, newState) => publishedStates.Add(newState);

            Assert.True(await router.TryUpgradeAsync(remote).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Same(remote, router.Current);
            Assert.Equal(VpnConnectionState.Connected, sharedState.Current);
            Assert.Equal("service-active", remote.CurrentServer?.Id);
            Assert.Single(publishedStates);
            Assert.Equal(VpnConnectionState.Connected, publishedStates[0]);
        }
        finally
        {
            keepServerOpen.TrySetResult();
            remote.Dispose();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class TestConfigurationResolver : IConfigurationResolver
    {
        public bool TryResolve(string configurationReference, out VpnServerConfiguration configuration)
        {
            configuration = null!;
            return false;
        }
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
