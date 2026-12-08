using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;

namespace VpnClient.App.Tests;

public sealed class FakeCatalog : IServerCatalogProvider
{
    public Dictionary<string, List<VpnServer>> Countries { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> RequestedCountries { get; } = [];

    /// <summary>Страны, для которых источник отвечает ошибкой (например, их нет в источнике).</summary>
    public HashSet<string> FailingCountries { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<CountryInfo>> GetCountriesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CountryInfo>>(
        [
            new() { Code = "de", Name = "Germany", FlagCode = "de" },
            new() { Code = "us", Name = "United States", FlagCode = "us" },
        ]);

    public Task<IReadOnlyList<VpnServer>> GetServersAsync(string countryCode, CancellationToken cancellationToken = default)
    {
        RequestedCountries.Add(countryCode);
        if (FailingCountries.Contains(countryCode))
        {
            throw new VpnException(new VpnError(VpnErrorCode.SourceUnavailable, "Scripted source failure", "scripted", isRetryable: true));
        }

        return Task.FromResult<IReadOnlyList<VpnServer>>(
            Countries.TryGetValue(countryCode, out var servers) ? servers : []);
    }

    public Task RefreshAsync(string countryCode, CancellationToken cancellationToken = default)
        => GetServersAsync(countryCode, cancellationToken);
}

public sealed class FakeConnectionManager : IVpnConnectionManager
{
    public VpnServer? CurrentServer { get; set; }

    public VpnStateMachine State { get; } = new();

    public List<VpnServer> ConnectedWith { get; } = [];

    public HashSet<string> FailServerIds { get; } = new(StringComparer.Ordinal);

    public int DisconnectCalls { get; private set; }

    public TimeSpan ConnectDelay { get; set; }

    /// <summary>Все попытки подключения, включая неудачные.</summary>
    public List<string> ConnectAttempts { get; } = [];

    public async Task ConnectAsync(VpnServer server, CancellationToken cancellationToken = default)
    {
        ConnectAttempts.Add(server.Id);
        if (ConnectDelay > TimeSpan.Zero)
        {
            await Task.Delay(ConnectDelay, cancellationToken);
        }

        if (FailServerIds.Contains(server.Id))
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.ServerUnavailable, "Server temporarily unavailable", "scripted failure", isRetryable: true));
        }

        ConnectedWith.Add(server);
        CurrentServer = server;
        State.Force(VpnConnectionState.Connected);
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        DisconnectCalls++;
        CurrentServer = null;
        State.Force(VpnConnectionState.Disconnected);
        return Task.CompletedTask;
    }

    public Task ReconnectAsync(VpnServer server, CancellationToken cancellationToken = default) => ConnectAsync(server, cancellationToken);

    public Task<VpnConnectionState> GetConnectionStateAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(State.Current);

    public Task<ConnectionStatistics?> GetConnectionStatisticsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<ConnectionStatistics?>(null);
}

internal static class TestServers
{
    public static VpnServer Make(
        string id,
        string countryCode = "de",
        bool available = true,
        int? latencyMs = null,
        string name = "node") => new()
    {
        Id = id,
        CountryCode = countryCode,
        DisplayName = $"{name}-{id}",
        Host = $"10.0.0.{Math.Abs(id.GetHashCode()) % 250}",
        Port = 443,
        IsAvailable = available,
        LatencyMs = latencyMs,
        ConfigurationReference = $"ref-{id}",
    };
}
