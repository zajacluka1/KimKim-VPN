using Microsoft.Extensions.Logging;
using VpnClient.Infrastructure.Logging;

namespace VpnClient.Infrastructure.Tests;

public class RollingFileLoggerProviderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-log-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Writes_to_file_and_masks_secrets()
    {
        var logPath = Path.Combine(_tempDir, "app.log");
        using (var provider = new RollingFileLoggerProvider(logPath))
        {
            var logger = provider.CreateLogger("Test.Category");
            logger.LogInformation("request to https://www.v2nodes.com/subscriptions/country/de/?key=E94FD2A3A1003D5 done");
            logger.LogError(new IOException("boom at key=AB12CD34"), "operation failed");
        }

        var content = File.ReadAllText(logPath);
        Assert.Contains("key=***", content, StringComparison.Ordinal);
        Assert.DoesNotContain("E94FD2A3A1003D5", content, StringComparison.Ordinal);
        Assert.DoesNotContain("AB12CD34", content, StringComparison.Ordinal);
        Assert.Contains("[INFORMATION] Test.Category", content, StringComparison.Ordinal);
        Assert.Contains("[  ERROR]", content, StringComparison.Ordinal);
        Assert.Contains("boom", content, StringComparison.Ordinal);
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
