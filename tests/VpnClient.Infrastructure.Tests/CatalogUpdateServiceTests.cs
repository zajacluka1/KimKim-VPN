using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Core.Settings;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.Infrastructure.Tests;

public class CatalogUpdateServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-upd-" + Guid.NewGuid().ToString("N"));

    private static string SubscriptionBody(params string[] links) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", links)));

    [Fact]
    public async Task Initial_refresh_uses_selected_country_first_and_marks_health()
    {
        var requests = new List<string>();
        var provider = CreateProvider(request =>
        {
            // Домашняя страница (скрейпинг ключа) тоже идёт через этот обработчик.
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/subscriptions", StringComparison.Ordinal))
            {
                requests.Add(path);
            }

            return FakeHttpHandler.Text(SubscriptionBody(
                "trojan://pw@10.1.1.1:443#ru-a",
                "trojan://pw@10.2.2.2:443#ru-b"));
        });
        var health = new FakeHealthChecker();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var service = CreateService(provider, health);
        service.SetSelectedCountry("ru");
        await service.StartAsync(cts.Token);

        await UntilAsync(() => provider.TryGetCachedServers("ru", out var servers) && servers.Count == 2);
        await UntilAsync(() => provider.TryGetCachedServers("ru", out var servers) && servers.All(s => s.IsAvailable));

        await service.StopAsync(cts.Token);

        Assert.Contains("/subscriptions/country/ru/", requests.First(), StringComparison.Ordinal);
        Assert.True(provider.TryGetCachedServers("ru", out var updated));
        Assert.All(updated, s => Assert.Equal(42, s.LatencyMs));
    }

    [Fact]
    public async Task Two_consecutive_failures_hide_server_and_success_restores_it()
    {
        var provider = CreateProvider(_ => FakeHttpHandler.Text(SubscriptionBody("trojan://pw@10.3.3.3:443#flaky")));
        var health = new FakeHealthChecker
        {
            Responder = server => new ServerHealthResult(
                ServerAvailability.Unavailable, null, "tcp-connect-failed", DateTimeOffset.UtcNow, HealthCheckType.Tcp),
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var service = CreateService(provider, health);
        service.SetSelectedCountry("tr");
        await service.StartAsync(cts.Token);

        await UntilAsync(() => provider.TryGetCachedServers("tr", out var servers)
            && servers.Count == 1
            && servers[0].ConsecutiveFailures >= 2
            && !servers[0].IsAvailable);

        health.Responder = server => new ServerHealthResult(
            ServerAvailability.Available, 55, null, DateTimeOffset.UtcNow, HealthCheckType.Tcp);

        await UntilAsync(() => provider.TryGetCachedServers("tr", out var servers)
            && servers.Count == 1
            && servers[0].IsAvailable);

        await service.StopAsync(cts.Token);
        Assert.True(provider.TryGetCachedServers("tr", out var restored));
        Assert.True(restored[0].IsAvailable);
        Assert.Equal(55, restored[0].LatencyMs);
    }

    [Fact]
    public async Task Startup_checks_servers_right_after_the_country_list_without_waiting_for_the_health_timer()
    {
        var provider = CreateProvider(_ => FakeHttpHandler.Text(SubscriptionBody("trojan://pw@10.5.5.5:443#ru-a")));
        var health = new FakeHealthChecker();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        // Интервалы так велики, что ни один таймер за время теста не сработает: серверы может
        // сделать доступными только проверка сразу после загрузки списка.
        var service = CreateService(provider, health, catalogInterval: FiveMinutes, healthInterval: FiveMinutes);
        service.SetSelectedCountry("ru");
        await service.StartAsync(cts.Token);

        await UntilAsync(() => provider.TryGetCachedServers("ru", out var servers) && servers.Count == 1 && servers[0].IsAvailable);

        await service.StopAsync(cts.Token);
    }

    [Fact]
    public async Task Without_a_selected_country_the_first_lists_are_popular_ones()
    {
        var requested = new ConcurrentQueue<string>();
        var provider = CreateProvider(request =>
        {
            requested.Enqueue(CountryOf(request.RequestUri!));
            return FakeHttpHandler.Text(SubscriptionBody("trojan://pw@10.6.6.6:443#any"));
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var service = CreateService(provider, new FakeHealthChecker(), catalogInterval: FiveMinutes, healthInterval: FiveMinutes);
        await service.StartAsync(cts.Token);

        await UntilAsync(() => requested.Where(IsCountry).Distinct().Count() >= 4);
        await service.StopAsync(cts.Token);

        Assert.Equal(["de", "nl", "us", "gb"], requested.Where(IsCountry).Distinct().Take(4));
    }

    [Fact]
    public async Task Refresh_failures_are_reported_and_do_not_stop_the_pass()
    {
        var results = new ConcurrentQueue<CountryCheckResult>();
        var provider = CreateProvider(request =>
        {
            var country = CountryOf(request.RequestUri!);
            if (country == "nl")
            {
                throw new HttpRequestException("scripted network failure"); // не VpnException: три попытки и исключение наружу
            }

            return FakeHttpHandler.Text(
                SubscriptionBody("trojan://pw@10.7.7.7:443#" + country),
                country == "de" ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var service = CreateService(provider, new FakeHealthChecker(), catalogInterval: FiveMinutes, healthInterval: FiveMinutes);
        service.CountryCheckCompleted += (_, result) => results.Enqueue(result);
        await service.StartAsync(cts.Token);

        await UntilAsync(() => results.Count >= 3);
        await service.StopAsync(cts.Token);

        var byCountry = results.ToDictionary(result => result.CountryCode, StringComparer.Ordinal);
        Assert.True(byCountry["de"].RefreshFailed);  // HTTP 500 от источника
        Assert.True(byCountry["nl"].RefreshFailed);  // сетевой сбой мимо VpnException
        var unitedStates = byCountry["us"];
        Assert.False(unitedStates.RefreshFailed);
        Assert.Equal((1, 1), (unitedStates.TotalServers, unitedStates.AvailableServers));
    }

    [Fact]
    public async Task Selecting_a_country_checks_its_servers_before_the_next_timer_tick()
    {
        var provider = CreateProvider(request =>
            FakeHttpHandler.Text(SubscriptionBody("trojan://pw@10.8.8.8:443#" + CountryOf(request.RequestUri!))));
        var completed = new ConcurrentQueue<string>();
        var healthChecks = 0;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var service = CreateService(
            provider,
            new FakeHealthChecker { Responder = server => { Interlocked.Increment(ref healthChecks); return new ServerHealthResult(ServerAvailability.Available, 42, null, DateTimeOffset.UtcNow, HealthCheckType.Tcp); } },
            catalogInterval: FiveMinutes,
            healthInterval: FiveMinutes);
        service.CountryCheckCompleted += (_, result) => completed.Enqueue(result.CountryCode);
        await service.StartAsync(cts.Token);

        // Ждём конец первичного прохода: все 53 страны объявлены.
        await UntilAsync(() => completed.Distinct().Count() == CountryCatalog.All.Count);
        var checksBefore = healthChecks;

        service.SetSelectedCountry("my"); // последняя страна справочника — в проходе была последней
        await UntilAsync(() => completed.Count(code => code == "my") >= 2);
        await service.StopAsync(cts.Token);

        Assert.True(provider.TryGetCachedServers("my", out var servers) && servers.All(s => s.IsAvailable));
        Assert.Equal(checksBefore, healthChecks); // свежепроверенные серверы повторно не проверялись
    }

    [Fact]
    public async Task RefreshNow_runs_a_full_pass_on_demand()
    {
        var catalogRequests = 0;
        var provider = CreateProvider(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/subscriptions", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref catalogRequests);
            }

            return FakeHttpHandler.Text(SubscriptionBody("trojan://pw@10.9.9.9:443#any"));
        });
        var completed = new ConcurrentQueue<string>();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var service = CreateService(provider, new FakeHealthChecker(), catalogInterval: FiveMinutes, healthInterval: FiveMinutes);
        service.CountryCheckCompleted += (_, result) => completed.Enqueue(result.CountryCode);
        await service.StartAsync(cts.Token);
        await UntilAsync(() => completed.Distinct().Count() == CountryCatalog.All.Count);
        var requestsAfterStartup = catalogRequests;

        await service.RefreshNowAsync(cts.Token);
        await service.StopAsync(cts.Token);

        Assert.Equal(requestsAfterStartup * 2, catalogRequests); // второй полный проход
    }

    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    private static bool IsCountry(string code) => code.Length > 0;

    /// <summary>Код страны из URL подписки; пусто для остальных запросов (домашняя страница ключа).</summary>
    private static string CountryOf(Uri uri)
    {
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 3 && segments[0] == "subscriptions" ? segments[^1] : string.Empty;
    }

    private static V2NodesCatalogProvider CreateProvider(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var handler = new FakeHttpHandler(responder);
        var http = new HttpClient(handler);
        var keyProvider = new SubscriptionKeyProvider(http, V2NodesSourceConfig.Default, Path.Combine(Path.GetTempPath(), "kimkim-upd-key.txt"));
        return new V2NodesCatalogProvider(http, keyProvider, V2NodesSourceConfig.Default, cacheTtl: TimeSpan.Zero);
    }

    private CatalogUpdateService CreateService(
        V2NodesCatalogProvider provider,
        FakeHealthChecker health,
        TimeSpan? catalogInterval = null,
        TimeSpan? healthInterval = null)
    {
        var settings = new JsonSettingsService(Path.Combine(_tempDir, "settings.json"));
        return new CatalogUpdateService(
            provider,
            health,
            settings,
            NullLogger<CatalogUpdateService>.Instance,
            catalogParallelism: 1,
            catalogInterval: catalogInterval ?? TimeSpan.FromMilliseconds(300),
            healthInterval: healthInterval ?? TimeSpan.FromMilliseconds(100));
    }

    private static async Task UntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("Condition was not met within timeout");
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
