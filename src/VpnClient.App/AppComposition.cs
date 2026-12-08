using Microsoft.Extensions.DependencyInjection;
using VpnClient.Core.Interfaces;
using VpnClient.Infrastructure;
using VpnClient.Infrastructure.HealthChecks;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Infrastructure.Storage;
using VpnClient.Vpn.Engines;

namespace VpnClient.App;

/// <summary>
/// DI-композиция приложения, вынесенная из WPF-стартапа для тестирования:
/// тест резолвит ключевые сервисы и ловит потери регистраций (регрессия
/// «No service for CatalogUpdateService» ушла в пакет незамеченной).
/// </summary>
public static class AppComposition
{
    public static void ConfigureServices(IServiceCollection services, AppPaths paths, string enginePath)
    {
        services.AddSingleton<ISettingsService>(new JsonSettingsService(paths.SettingsFilePath));
        services.AddHttpClient("catalog", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(V2NodesSourceConfig.Default.UserAgent);
        });
        services.AddSingleton<V2NodesSourceConfig>(V2NodesSourceConfig.Default);
        services.AddSingleton<SubscriptionKeyProvider>(sp => new SubscriptionKeyProvider(
            sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient("catalog"),
            sp.GetRequiredService<V2NodesSourceConfig>(),
            paths.KeyCacheFilePath));
        services.AddSingleton(sp => new V2NodesCatalogProvider(
            sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient("catalog"),
            sp.GetRequiredService<SubscriptionKeyProvider>(),
            sp.GetRequiredService<V2NodesSourceConfig>(),
            serversCacheFilePath: paths.ServersCacheFilePath,
            configStore: new DpapiConfigStore(paths.ConfigStoreFilePath)));
        services.AddSingleton<IServerCatalogProvider>(sp => sp.GetRequiredService<V2NodesCatalogProvider>());
        services.AddSingleton<IConfigurationResolver>(sp => sp.GetRequiredService<V2NodesCatalogProvider>());
        services.AddSingleton<IServerHealthChecker>(sp => new TransportHealthChecker(TimeSpan.FromSeconds(2)));
        services.AddSingleton<VpnConnectionMonitorAccessor>();
        services.AddSingleton<SingBoxConfigGenerator>();
        services.AddSingleton<SingBoxEngineAdapter>(sp => new SingBoxEngineAdapter(
            new SingBoxEngineOptions
            {
                ExecutablePath = enginePath,
                WorkingDirectory = paths.EngineWorkingDirectory,
            },
            sp.GetRequiredService<SingBoxConfigGenerator>(),
            new SingBoxRunSettings(SingBoxRunMode.Proxy, LocalProxyPort: 23334, ClashApiPort: 23335, ClashApiSecret: Guid.NewGuid().ToString("N"))));

        // AddHostedService<T> регистрирует только IHostedService — конкретный тип
        // нужен явно (App использует CatalogUpdateService для SetSelectedCountry).
        services.AddSingleton<CatalogUpdateService>();
        services.AddHostedService(sp => sp.GetRequiredService<CatalogUpdateService>());
    }
}
