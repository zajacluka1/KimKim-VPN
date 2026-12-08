using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Vpn.Connection;

namespace VpnClient.Vpn.Tests;

/// <summary>Менеджер с программируемым поведением реконнекта.</summary>
internal sealed class ScriptedConnectionManager : IVpnConnectionManager, IUserIntentAwareVpnConnectionManager, IConnectionManagerActivation, IDisposable
{
    private VpnConnectionState _state = VpnConnectionState.Connected;

    public VpnServer? CurrentServer { get; set; }

    // Some tests share this state with a RemoteVpnConnectionManager to reproduce
    // the application's local/remote state-machine ownership.
    public VpnStateMachine? SharedState { get; set; }

    public VpnConnectionState State
    {
        get => SharedState?.Current ?? _state;
        set
        {
            if (SharedState is null)
            {
                _state = value;
            }
            else
            {
                SharedState.Force(value);
            }
        }
    }

    public int ReconnectCalls { get; private set; }

    public List<VpnServer> ConnectedWith { get; } = [];

    public List<VpnServer> ReconnectedWith { get; } = [];

    public int DisconnectCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public bool IsActive { get; private set; } = true;

    public void SetActive(bool active) => IsActive = active;

    public void Dispose() => DisposeCalls++;

    /// <summary>Сколько первых вызовов ReconnectAsync завершаются ошибкой.</summary>
    public int FailFirst { get; set; }

    public TaskCompletionSource? StateReadStarted { get; set; }

    public TaskCompletionSource? ContinueStateRead { get; set; }

    public TaskCompletionSource? ReconnectStarted { get; set; }

    public bool BlockReconnectUntilCanceled { get; set; }

    public TaskCompletionSource? ContinueReconnect { get; set; }

    public bool ReconnectWasCanceled { get; private set; }

    public event EventHandler? ConnectRequested;

    public event EventHandler? DisconnectRequested;

    public Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        ConnectRequested?.Invoke(this, EventArgs.Empty);
        ConnectedWith.Add(server);
        CurrentServer = server;
        State = VpnConnectionState.Connected;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        DisconnectRequested?.Invoke(this, EventArgs.Empty);
        DisconnectCalls++;
        CurrentServer = null;
        State = VpnConnectionState.Disconnected;
        return Task.CompletedTask;
    }

    public void RequestManualDisconnect()
    {
        // Event is raised before changing state, matching VpnConnectionManager's
        // notification-before-gate behavior.
        DisconnectRequested?.Invoke(this, EventArgs.Empty);
        DisconnectCalls++;
        CurrentServer = null;
        State = VpnConnectionState.Disconnected;
    }

    public async Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        ReconnectCalls++;
        ReconnectedWith.Add(server);
        ReconnectStarted?.TrySetResult();

        if (BlockReconnectUntilCanceled)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                ReconnectWasCanceled = true;
                throw;
            }
        }

        if (ContinueReconnect is { } continueReconnect)
        {
            await continueReconnect.Task.WaitAsync(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        if (ReconnectCalls <= FailFirst)
        {
            // Mirror VpnConnectionManager: failed ConnectCoreAsync clears CurrentServer.
            CurrentServer = null;
            State = VpnConnectionState.Error;
            throw new VpnException(new VpnError(VpnErrorCode.ConnectionTimeout, "x", "scripted failure", isRetryable: true));
        }

        CurrentServer = server;
        State = VpnConnectionState.Connected;
    }

    public async Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
    {
        StateReadStarted?.TrySetResult();
        if (ContinueStateRead is { } release)
        {
            await release.Task.WaitAsync(cancellationToken);
        }

        return State;
    }

    public Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<ConnectionStatistics?>(null);
}

public class VpnReconnectCoordinatorTests : IDisposable
{
    [Fact]
    public async Task Retries_with_backoff_until_success()
    {
        var manager = new ScriptedConnectionManager
        {
            CurrentServer = MakeServer(),
            FailFirst = 2, // успех на третьей попытке
        };
        using var coordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => null,
            NullLogger<VpnReconnectCoordinator>.Instance,
            backoffOverride: [TimeSpan.FromMilliseconds(10)]);

        coordinator.OnLinkLost();

        await UntilAsync(() => manager.ReconnectCalls >= 3 && manager.State == VpnConnectionState.Connected);
        Assert.Equal(3, manager.ReconnectCalls);
    }

    [Fact]
    public async Task Stops_after_max_attempts()
    {
        var manager = new ScriptedConnectionManager
        {
            CurrentServer = MakeServer(),
            FailFirst = 100, // всегда ошибка
        };
        using var coordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => null,
            NullLogger<VpnReconnectCoordinator>.Instance,
            maxAttempts: 3,
            backoffOverride: [TimeSpan.FromMilliseconds(10)]);

        coordinator.OnLinkLost();

        await UntilAsync(() => manager.ReconnectCalls >= 3);
        await Task.Delay(100);
        Assert.Equal(3, manager.ReconnectCalls); // лимит соблюдён в текущем retry-раунде
    }

    [Fact]
    public async Task Uses_next_server_from_provider_when_catalog_offers_one()
    {
        var replacement = MakeServer("auto-pick");
        var manager = new ScriptedConnectionManager { CurrentServer = MakeServer("dead-one") };
        using var coordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => replacement,
            NullLogger<VpnReconnectCoordinator>.Instance,
            backoffOverride: [TimeSpan.FromMilliseconds(10)]);

        coordinator.OnLinkLost();

        await UntilAsync(() => manager.ReconnectCalls >= 1 && manager.CurrentServer?.Id == "auto-pick");
    }

    [Fact]
    public async Task Fails_over_to_another_healthy_server_after_first_server_fails()
    {
        var original = MakeServer("dead-one");
        var alternative = MakeServer("healthy-two");
        var candidates = new[] { original, alternative };
        var manager = new ScriptedConnectionManager
        {
            CurrentServer = original,
            FailFirst = 1,
        };
        using var coordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => null,
            NullLogger<VpnReconnectCoordinator>.Instance,
            backoffOverride: [TimeSpan.FromMilliseconds(10)],
            failoverServerProvider: (_, attempted) =>
                candidates.FirstOrDefault(server => !attempted.Contains(server.Id)));

        coordinator.OnLinkLost();

        await UntilAsync(() => manager.State == VpnConnectionState.Connected
            && manager.CurrentServer?.Id == alternative.Id);

        Assert.Collection(
            manager.ReconnectedWith,
            first => Assert.Equal(original.Id, first.Id),
            second => Assert.Equal(alternative.Id, second.Id));
    }

    [Fact]
    public async Task Recovery_ownership_handoff_waits_for_in_flight_manager_operation_without_canceling_it()
    {
        var reconnectStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueReconnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = MakeServer("service-live");
        var manager = new ScriptedConnectionManager
        {
            CurrentServer = server,
            State = VpnConnectionState.Error,
            ReconnectStarted = reconnectStarted,
            ContinueReconnect = continueReconnect,
        };
        using var coordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => null,
            NullLogger<VpnReconnectCoordinator>.Instance,
            backoffOverride: [TimeSpan.FromMilliseconds(10)]);

        coordinator.OnLinkLost();
        await reconnectStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var handoff = coordinator.SetEnabledAsync(false);
        await Task.Delay(50);
        Assert.False(handoff.IsCompleted);

        continueReconnect.SetResult();
        await handoff.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, manager.ReconnectCalls);
        Assert.Equal(VpnConnectionState.Connected, manager.State);
        Assert.False(manager.ReconnectWasCanceled);
    }

    [Fact]
    public async Task Resumes_recovery_after_service_ownership_is_released()
    {
        var manager = new ScriptedConnectionManager
        {
            CurrentServer = MakeServer(),
            State = VpnConnectionState.Error,
        };
        using var coordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => null,
            NullLogger<VpnReconnectCoordinator>.Instance,
            backoffOverride: [TimeSpan.FromMilliseconds(10)]);

        await coordinator.SetEnabledAsync(false);
        coordinator.OnLinkLost();
        await Task.Delay(100);
        Assert.Equal(0, manager.ReconnectCalls);

        await coordinator.SetEnabledAsync(true);
        await UntilAsync(() => manager.ReconnectCalls == 1
            && manager.State == VpnConnectionState.Connected);
    }

    [Fact]
    public async Task Resumed_recovery_keeps_last_target_after_failed_attempt_clears_current_server()
    {
        var original = MakeServer("service-original");
        var manager = new ScriptedConnectionManager
        {
            CurrentServer = original,
            State = VpnConnectionState.Error,
            FailFirst = 1,
        };
        using var coordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => null,
            NullLogger<VpnReconnectCoordinator>.Instance,
            backoffOverride:
            [
                TimeSpan.FromMilliseconds(10),
                TimeSpan.FromSeconds(1),
            ]);

        coordinator.OnLinkLost();
        await UntilAsync(() => manager.ReconnectCalls == 1
            && manager.CurrentServer is null
            && manager.State == VpnConnectionState.Error);

        await coordinator.SetEnabledAsync(false);
        await Task.Delay(50);
        Assert.Equal(1, manager.ReconnectCalls);

        await coordinator.SetEnabledAsync(true);
        await UntilAsync(() => manager.State == VpnConnectionState.Connected
            && manager.CurrentServer?.Id == original.Id);
        Assert.Equal(original.Id, manager.ReconnectedWith.Last().Id);
    }

    [Fact]
    public async Task Manual_disconnect_cancels_in_flight_retry_and_ignores_late_link_lost_signal()
    {
        var reconnectStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = new ScriptedConnectionManager
        {
            CurrentServer = MakeServer(),
            BlockReconnectUntilCanceled = true,
            ReconnectStarted = reconnectStarted,
        };
        using var coordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => null,
            NullLogger<VpnReconnectCoordinator>.Instance,
            backoffOverride: [TimeSpan.FromMilliseconds(10)]);

        coordinator.OnLinkLost();
        await reconnectStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Notification is emitted before the manager waits for its own operation gate.
        manager.RequestManualDisconnect();
        await UntilAsync(() => manager.ReconnectWasCanceled);

        // A delayed monitor callback from the previous tunnel must not re-arm recovery.
        coordinator.OnLinkLost();
        await Task.Delay(100);

        Assert.Equal(1, manager.ReconnectCalls);
        Assert.Equal(VpnConnectionState.Disconnected, manager.State);
        Assert.Null(manager.CurrentServer);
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

    public void Dispose()
    {
    }
}
