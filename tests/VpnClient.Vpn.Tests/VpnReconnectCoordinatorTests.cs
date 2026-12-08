using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Vpn.Connection;

namespace VpnClient.Vpn.Tests;

/// <summary>Менеджер с программируемым поведением реконнекта.</summary>
internal sealed class ScriptedConnectionManager : IVpnConnectionManager
{
    public VpnServer? CurrentServer { get; set; }

    public VpnConnectionState State { get; set; } = VpnConnectionState.Connected;

    public int ReconnectCalls { get; private set; }

    public List<VpnServer> ConnectedWith { get; } = [];

    public int DisconnectCalls { get; private set; }

    /// <summary>Сколько первых вызовов ReconnectAsync завершаются ошибкой.</summary>
    public int FailFirst { get; set; }

    public Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        ConnectedWith.Add(server);
        CurrentServer = server;
        State = VpnConnectionState.Connected;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        DisconnectCalls++;
        CurrentServer = null;
        State = VpnConnectionState.Disconnected;
        return Task.CompletedTask;
    }

    public async Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        ReconnectCalls++;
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

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(State);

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
        Assert.Equal(3, manager.ReconnectCalls); // лимит соблюдён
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
