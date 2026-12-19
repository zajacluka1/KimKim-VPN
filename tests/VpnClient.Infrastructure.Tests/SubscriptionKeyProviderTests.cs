using VpnClient.Core.Errors;
using System.Net;
using VpnClient.Infrastructure.ServerCatalog;

namespace VpnClient.Infrastructure.Tests;

public class SubscriptionKeyProviderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-key-" + Guid.NewGuid().ToString("N"));

    private const string HomePageHtml = """
        <html><body><div class="md-2">
          <input class="form-control" type="text" id="subscription"
                 data-config="https://www.v2nodes.com/subscriptions/country/all/?key=ABC123DEF456"
                 value="https://www.v2nodes.com/subscriptions/country/all/?key=ABC123DEF456" readonly="">
        </div></body></html>
        """;

    [Fact]
    public async Task Scrapes_key_from_home_page()
    {
        using var handler = new FakeHttpHandler(r =>
            r.RequestUri!.Host.Contains("v2nodes", StringComparison.Ordinal)
                ? FakeHttpHandler.Text(HomePageHtml)
                : FakeHttpHandler.Text("", HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var provider = new SubscriptionKeyProvider(http, V2NodesSourceConfig.Default, Path.Combine(_tempDir, "key.txt"));

        var key = await provider.GetKeyAsync();

        Assert.Equal("ABC123DEF456", key);
    }

    [Fact]
    public async Task Fails_when_homepage_exceeds_the_response_size_limit_and_no_seed_exists()
    {
        var config = new V2NodesSourceConfig
        {
            HomePageUrl = "https://unit.test/",
            SeedKey = null,
        };
        var oversizedHtml = new string('x', 1024 * 1024 + 1);
        using var handler = new FakeHttpHandler(_ => FakeHttpHandler.Text(oversizedHtml));
        using var http = new HttpClient(handler);
        var provider = new SubscriptionKeyProvider(http, config, Path.Combine(_tempDir, "oversized-key.txt"));

        await Assert.ThrowsAsync<VpnException>(() => provider.GetKeyAsync());
    }

    [Fact]
    public async Task Falls_back_to_seed_when_scraping_fails()
    {
        using var handler = new FakeHttpHandler(_ => FakeHttpHandler.Text("challenge", HttpStatusCode.Forbidden));
        using var http = new HttpClient(handler);
        var provider = new SubscriptionKeyProvider(http, V2NodesSourceConfig.Default, Path.Combine(_tempDir, "key2.txt"));

        var key = await provider.GetKeyAsync();

        Assert.Equal(V2NodesSourceConfig.Default.SeedKey, key);
    }

    [Fact]
    public async Task Persists_scraped_key_and_uses_cache_on_next_instance()
    {
        var cachePath = Path.Combine(_tempDir, "key3.txt");
        using (var handler = new FakeHttpHandler(_ => FakeHttpHandler.Text(HomePageHtml)))
        using (var http = new HttpClient(handler))
        {
            var first = new SubscriptionKeyProvider(http, V2NodesSourceConfig.Default, cachePath);
            await first.GetKeyAsync();
        }

        // Второй экземпляр без сети: должен взять ключ из кэша.
        using (var handler = new FakeHttpHandler(_ => throw new HttpRequestException("offline")))
        using (var http = new HttpClient(handler))
        {
            var second = new SubscriptionKeyProvider(http, V2NodesSourceConfig.Default, cachePath);
            var key = await second.GetKeyAsync();
            Assert.Equal("ABC123DEF456", key);
        }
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
