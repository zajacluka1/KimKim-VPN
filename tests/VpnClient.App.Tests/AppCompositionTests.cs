using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VpnClient.App;
using VpnClient.Core.Interfaces;
using VpnClient.Infrastructure;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Vpn.Engines;

namespace VpnClient.App.Tests;

/// <summary>
/// Регрессия: «No service for CatalogUpdateService» ушла в MSIX-пакет
/// незамеченной, потому что DI-композиция не покрывалась тестами.
/// </summary>
public class AppCompositionTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-comp-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void All_services_required_by_startup_resolve()
    {
        var paths = new AppPaths(_tempDir);
        var services = new ServiceCollection();
        AppComposition.ConfigureServices(services, paths, enginePath: Path.Combine(_tempDir, "missing.exe"));

        using var provider = services.BuildServiceProvider();

        // Всё, что запрашивает OnStartup, должно резолвиться.
        Assert.NotNull(provider.GetRequiredService<ISettingsService>());
        Assert.NotNull(provider.GetRequiredService<IServerCatalogProvider>());
        Assert.NotNull(provider.GetRequiredService<IConfigurationResolver>());
        Assert.NotNull(provider.GetRequiredService<IServerHealthChecker>());
        Assert.NotNull(provider.GetRequiredService<SubscriptionKeyProvider>());
        Assert.NotNull(provider.GetRequiredService<V2NodesCatalogProvider>());
        Assert.NotNull(provider.GetRequiredService<SingBoxConfigGenerator>());
        Assert.NotNull(provider.GetRequiredService<SingBoxEngineAdapter>());
        Assert.NotNull(provider.GetRequiredService<VpnConnectionMonitorAccessor>());

        // Hosted-сервис должен быть зарегистрирован И конкретный тип должен резолвиться.
        var updateService = provider.GetRequiredService<CatalogUpdateService>();
        Assert.NotNull(updateService);
        var hosted = provider.GetServices<IHostedService>();
        Assert.Contains(hosted, h => ReferenceEquals(h, updateService)); // один и тот же инстанс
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
