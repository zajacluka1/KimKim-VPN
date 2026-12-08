using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Tests;

/// <summary>Настраиваемый чекер для детерминированных тестов правила доступности.</summary>
internal sealed class FakeHealthChecker : IServerHealthChecker
{
    public Func<VpnServer, ServerHealthResult> Responder { get; set; } = server => new ServerHealthResult(
        ServerAvailability.Available, 42, null, DateTimeOffset.UtcNow, HealthCheckType.Tcp);

    public Task<ServerHealthResult> CheckAvailabilityAsync(VpnServer server, CancellationToken cancellationToken = default)
        => Task.FromResult(Responder(server));

    public Task<int?> MeasureLatencyAsync(VpnServer server, CancellationToken cancellationToken = default)
        => Task.FromResult<int?>(42);
}
