using System.Diagnostics;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.Infrastructure.Tests;

/// <summary>
/// Нагрузочный тест каталога (ТЗ §19.4): 5000 серверных записей проходят
/// полный конвейер (декодирование подписки → парсинг → дедуп → фоновой
/// сервис) за регламентный бюджет.
/// </summary>
public class CatalogLoadTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-load-" + Guid.NewGuid().ToString("N"));

    private sealed record InstantHealthChecker : IServerHealthChecker
    {
        public Task<ServerHealthResult> CheckAvailabilityAsync(VpnServer server, CancellationToken cancellationToken = default)
            => Task.FromResult(new ServerHealthResult(ServerAvailability.Available, 10, null, DateTimeOffset.UtcNow, HealthCheckType.Tcp));

        public Task<int?> MeasureLatencyAsync(VpnServer server, CancellationToken cancellationToken = default)
            => Task.FromResult<int?>(10);
    }

    [Fact]
    public async Task Five_thousand_servers_process_within_budget()
    {
        const int count = 5000;
        var links = Enumerable.Range(0, count)
            .Select(i => $"trojan://pw{i}@10.1.{i / 254}.{i % 254 + 1}:443#load-{i}");
        var body = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", links)));

        var handler = new FakeHttpHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("/subscriptions", StringComparison.Ordinal)
                ? FakeHttpHandler.Text(body)
                : FakeHttpHandler.Text("<html>home</html>"));
        using var http = new HttpClient(handler);
        var keyProvider = new SubscriptionKeyProvider(http, V2NodesSourceConfig.Default, Path.Combine(_tempDir, "key.txt"));
        var provider = new V2NodesCatalogProvider(http, keyProvider, V2NodesSourceConfig.Default, cacheTtl: TimeSpan.Zero);
        var settings = new JsonSettingsService(Path.Combine(_tempDir, "settings.json"));

        var parsed = await provider.GetServersAsync("de");
        Assert.Equal(count, parsed.Count); // дедуп ничего не съел

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var service = new CatalogUpdateService(
            provider,
            new InstantHealthChecker(),
            settings,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CatalogUpdateService>.Instance,
            catalogParallelism: 1,
            catalogInterval: TimeSpan.FromMilliseconds(500),
            healthInterval: TimeSpan.FromMilliseconds(100));
        service.SetSelectedCountry("de");
        var stopwatch = Stopwatch.StartNew();
        await service.StartAsync(cts.Token);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (provider.TryGetCachedServers("de", out var servers)
                && servers.Count == count
                && servers.All(s => s.IsAvailable && s.LastCheckedAt is not null))
            {
                stopwatch.Stop();
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30),
                    $"health cycle too slow: {stopwatch.Elapsed}");
                await service.StopAsync(cts.Token);
                return;
            }

            await Task.Delay(200);
        }

        await service.StopAsync(cts.Token);
        Assert.Fail("5000 servers were not health-checked within 30s budget");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
