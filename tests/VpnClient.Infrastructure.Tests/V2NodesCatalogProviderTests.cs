using System.Net;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.Infrastructure.Tests;

public class V2NodesCatalogProviderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-cat-" + Guid.NewGuid().ToString("N"));

    private static string SubscriptionBody(params string[] links) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", links)));

    [Fact]
    public async Task Countries_come_from_static_catalog()
    {
        var provider = CreateProvider(_ => FakeHttpHandler.Text(""));
        var countries = await provider.GetCountriesAsync();
        Assert.Equal(53, countries.Count);
        Assert.Equal(countries.OrderBy(c => c.Name, StringComparer.InvariantCulture), countries);
    }

    [Fact]
    public async Task Servers_are_parsed_normalized_and_deduplicated()
    {
        var body = SubscriptionBody(
            "vless://uuid-1@1.2.3.4:443?security=tls&type=ws&path=/w&host=cdn.io#Node%20A",
            "vless://uuid-1@1.2.3.4:443?security=tls&type=ws&path=/w&host=cdn.io#Node%20A-duplicate",
            "trojan://pw@5.6.7.8:443#Node%20B",
            "not-a-link");

        var provider = CreateProvider(_ => FakeHttpHandler.Text(body));

        var servers = await provider.GetServersAsync("de");

        Assert.Equal(2, servers.Count);
        Assert.All(servers, s => Assert.Equal("de", s.CountryCode));
        Assert.All(servers, s =>
        {
            Assert.Equal(64, s.ConfigurationReference.Length);
            Assert.Equal(s.ConfigurationReference[..16], s.Id);
            Assert.NotNull(s.LastSeenAt);
        });
        Assert.Contains(servers, s => s.DisplayName == "Node A");
        Assert.Contains(servers, s => s.DisplayName == "Node B");
    }

    [Fact]
    public async Task Health_state_survives_refresh()
    {
        var body = SubscriptionBody("trojan://pw@5.6.7.8:443#Node");
        var provider = CreateProvider(_ => FakeHttpHandler.Text(body), cacheTtl: TimeSpan.Zero);

        var first = await provider.GetServersAsync("us");
        first[0].LatencyMs = 87;
        first[0].IsAvailable = true;

        await provider.RefreshAsync("us");
        var second = await provider.GetServersAsync("us");

        var same = Assert.Single(second);
        Assert.Equal(87, same.LatencyMs);
        Assert.True(same.IsAvailable);
    }

    [Fact]
    public async Task Fails_with_source_unavailable_on_http_500()
    {
        var provider = CreateProvider(_ => FakeHttpHandler.Text("err", HttpStatusCode.InternalServerError));
        await Assert.ThrowsAsync<VpnException>(() => provider.GetServersAsync("nl"));
    }

    [Fact]
    public async Task Rejects_an_oversized_subscription_response()
    {
        var oversizedBody = new string('A', 8 * 1024 * 1024 + 1);
        var provider = CreateProvider(_ => FakeHttpHandler.Text(oversizedBody));

        await Assert.ThrowsAsync<VpnException>(() => provider.GetServersAsync("nl"));
    }

    [Fact]
    public async Task Stale_cache_served_when_source_goes_down()
    {
        var calls = 0;
        var provider = CreateProvider(request =>
        {
            if (!request.RequestUri!.AbsolutePath.Contains("/subscriptions", StringComparison.Ordinal))
            {
                return FakeHttpHandler.Text("<html>home</html>");
            }

            calls++;
            return calls == 1
                ? FakeHttpHandler.Text(SubscriptionBody("trojan://pw@5.6.7.8:443#Node"))
                : FakeHttpHandler.Text("err", HttpStatusCode.InternalServerError);
        }, cacheTtl: TimeSpan.Zero);

        var first = await provider.GetServersAsync("nl");
        Assert.Single(first);

        await Assert.ThrowsAsync<VpnException>(() => provider.RefreshAsync("nl"));

        // Источник лежит, но пользователь получает устаревший список (ТЗ §7.6).
        var stale = await provider.GetServersAsync("nl");
        Assert.Same(first[0], stale[0]);
    }

    [Fact]
    public async Task Configurations_persist_through_disk_cache_and_dpapi()
    {
        var serversCache = Path.Combine(_tempDir, "servers.json");
        var configStore = new DpapiConfigStore(Path.Combine(_tempDir, "configs.bin"));
        var handler = new FakeHttpHandler(_ => FakeHttpHandler.Text(SubscriptionBody("trojan://pw@5.6.7.8:443#Node")));
        var http = new HttpClient(handler);
        var keyProvider = new SubscriptionKeyProvider(http, V2NodesSourceConfig.Default, Path.Combine(_tempDir, "k.txt"));

        var reference = string.Empty;
        var provider = new V2NodesCatalogProvider(http, keyProvider, V2NodesSourceConfig.Default,
            cacheTtl: TimeSpan.Zero, serversCacheFilePath: serversCache, configStore: configStore);
        var servers = await provider.GetServersAsync("nl");
        reference = servers[0].ConfigurationReference;
        Assert.True(provider.TryGetConfiguration(reference, out _));

        // Новый экземпляр (перезапуск приложения) поднимает каталог и конфиги с диска.
        var revived = new V2NodesCatalogProvider(http, keyProvider, V2NodesSourceConfig.Default,
            cacheTtl: TimeSpan.FromMinutes(15), serversCacheFilePath: serversCache, configStore: configStore);
        revived.LoadDiskCache();

        Assert.True(revived.TryGetCachedServers("nl", out var cached));
        Assert.Single(cached);
        Assert.True(revived.TryGetConfiguration(reference, out var configuration));
        Assert.Equal("pw", configuration.Password);
    }

    [Fact]
    public async Task Forbidden_subscription_refreshes_key_once_without_deadlocking_country_gate()
    {
        var homeRequests = 0;
        var subscriptionKeys = new List<string>();
        var config = new V2NodesSourceConfig
        {
            HomePageUrl = "https://unit.test/",
            SubscriptionUrlTemplate = "https://unit.test/subscriptions/country/{cc}/?key={key}",
            SeedKey = null,
        };
        var body = SubscriptionBody("trojan://pw@5.6.7.8:443#Node");
        var handler = new FakeHttpHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/")
            {
                var key = Interlocked.Increment(ref homeRequests) == 1 ? "oldkey" : "newkey";
                return FakeHttpHandler.Text($"""<input id="subscription" data-key="key={key}">""");
            }

            var keyValue = request.RequestUri.Query.Split('=', 2)[1];
            subscriptionKeys.Add(keyValue);
            return keyValue == "oldkey"
                ? FakeHttpHandler.Text("expired", HttpStatusCode.Forbidden)
                : FakeHttpHandler.Text(body);
        });
        using var http = new HttpClient(handler);
        var keyProvider = new SubscriptionKeyProvider(http, config, Path.Combine(_tempDir, "rotating-key.txt"));
        var provider = new V2NodesCatalogProvider(http, keyProvider, config, cacheTtl: TimeSpan.Zero);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var servers = await provider.GetServersAsync("de", timeout.Token);

        Assert.Single(servers);
        Assert.Equal(["oldkey", "newkey"], subscriptionKeys);
        Assert.Equal(2, homeRequests);

        // The per-country gate is released and remains usable after the key rotation retry.
        await provider.RefreshAsync("de", timeout.Token);
        Assert.Single(await provider.GetServersAsync("de", timeout.Token));
    }

    [Fact]
    public async Task Rejects_unsupported_country()
    {
        var provider = CreateProvider(_ => FakeHttpHandler.Text(""));
        await Assert.ThrowsAsync<VpnException>(() => provider.GetServersAsync("xx"));
    }

    private V2NodesCatalogProvider CreateProvider(
        Func<HttpRequestMessage, HttpResponseMessage> responder,
        TimeSpan? cacheTtl = null)
    {
        var handler = new FakeHttpHandler(responder);
        var http = new HttpClient(handler);
        var keyProvider = new SubscriptionKeyProvider(http, V2NodesSourceConfig.Default, Path.Combine(_tempDir, "key.txt"));
        return new V2NodesCatalogProvider(http, keyProvider, V2NodesSourceConfig.Default, cacheTtl);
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
