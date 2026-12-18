using VpnClient.Core.Settings;
using VpnClient.Infrastructure.Logging;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.Infrastructure.Tests;

public class SettingsLoggingUrlTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Settings_roundtrip_preserves_values()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        var service = new JsonSettingsService(path);
        var settings = new AppSettings
        {
            LastCountryCode = "de",
            LastServerId = "abc",
            Language = "es",
            AutoServerSelection = false,
            CatalogRefreshMinutes = 15,
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.Equal("de", loaded.LastCountryCode);
        Assert.Equal("abc", loaded.LastServerId);
        Assert.Equal("es", loaded.Language);
        Assert.False(loaded.AutoServerSelection);
        Assert.Equal(15, loaded.CatalogRefreshMinutes);
    }

    [Fact]
    public async Task Missing_settings_file_returns_defaults()
    {
        var service = new JsonSettingsService(Path.Combine(_tempDir, "missing.json"));
        var loaded = await service.LoadAsync();
        Assert.Equal("en", loaded.Language);
        Assert.True(loaded.MinimizeToTray);
    }

    [Fact]
    public async Task Corrupt_settings_file_returns_defaults_without_throwing()
    {
        var path = Path.Combine(_tempDir, "corrupt.json");
        Directory.CreateDirectory(_tempDir);
        await File.WriteAllTextAsync(path, "{ this is not json");
        var service = new JsonSettingsService(path);

        var loaded = await service.LoadAsync();

        Assert.Equal("en", loaded.Language);
    }

    [Fact]
    public void Scrubber_masks_subscription_key_in_urls()
    {
        var message = "GET https://www.v2nodes.com/subscriptions/country/de/?key=E94FD2A3A1003D5 failed";
        var scrubbed = SecretScrubber.Scrub(message);
        Assert.DoesNotContain("E94FD2A3A1003D5", scrubbed, StringComparison.Ordinal);
        Assert.Contains("key=***", scrubbed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\\"uuid\\":\\"private-uuid\\",\\"password\\":\\"private-password\\"}", "private-uuid")]
    [InlineData("outbound password=private-password token=private-token", "private-password")]
    [InlineData("Authorization: Bearer private-token", "private-token")]
    public void Scrubber_masks_structured_credentials(string message, string secret)
    {
        var scrubbed = SecretScrubber.Scrub(message);

        Assert.DoesNotContain(secret, scrubbed, StringComparison.Ordinal);
        Assert.Contains("***", scrubbed, StringComparison.Ordinal);
    }

    [Fact]
    public void Scrubber_keeps_ordinary_messages_intact()
    {
        const string message = "Connected to server de-01 (185.176.204.143:443) in 1240 ms";
        Assert.Equal(message, SecretScrubber.Scrub(message));
    }

    [Fact]
    public void Url_builder_substitutes_code_and_lowercases_it()
    {
        var builder = new SubscriptionUrlBuilder(V2NodesSourceConfig.Default);
        var url = builder.Build("DE", "KEY123");
        Assert.Equal("https://www.v2nodes.com/subscriptions/country/de/?key=KEY123", url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("d")]
    [InlineData("deu")]
    public void Url_builder_rejects_bad_country_codes(string code)
    {
        var builder = new SubscriptionUrlBuilder(V2NodesSourceConfig.Default);
        Assert.Throws<ArgumentException>(() => builder.Build(code, "KEY"));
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
