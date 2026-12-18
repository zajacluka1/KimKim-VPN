using System.IO;
using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VpnClient.App.Services;
using VpnClient.App.Theming;
using VpnClient.App.ViewModels;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Infrastructure;
using VpnClient.Infrastructure.Logging;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Ipc;
using VpnClient.Vpn.Connection;
using VpnClient.Vpn.Engines;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.App;

/// <summary>
/// Точка композиции (§14.1, §16.1). Стартап полностью асинхронен: тема применяется
/// до создания окна, окно поднимается на локальном стеке; служба подключается фоном
/// и подменяет менеджер через роутер (смена — только в отключённом состоянии).
/// Любое необработанное исключение пишется в crash-лог и показывается диалогом
/// вместо молчаливого исчезновения процесса.
/// </summary>
public partial class App : System.Windows.Application
{
    private IHost? _host;
    private TrayController? _tray;
    private MainWindow? _mainWindow;
    private MainViewModel? _mainViewModel;
    private string? _directExitIp;
    private readonly CancellationTokenSource _lifetimeCts = new();

    /// <summary>false только когда пользователь явно завершил приложение через «Выход».</summary>
    public bool AllowWindowClose { get; private set; }

    private static ThemePalette Palette => (ThemePalette)Current.FindResource("Palette");

    protected override void OnStartup(StartupEventArgs e)
    {
        InstallCrashHandlers();
        _ = StartupAsync();
        base.OnStartup(e);
    }

    /// <summary>Стартап без async void: любая ошибка — в crash-лог, процесс завершается с кодом 1.</summary>
    private async Task StartupAsync()
    {
        try
        {
            await StartupCoreAsync();
        }
        catch (Exception ex)
        {
            ReportFatal(ex, "startup");
            Shutdown(1);
        }
    }

    private async Task StartupCoreAsync()
    {
        var paths = AppPaths.Default;
        paths.EnsureDirectories();

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new RollingFileLoggerProvider(Path.Combine(paths.LogsDirectory, "app.log")));
        builder.Logging.SetMinimumLevel(LogLevel.Information);

        var enginePath = Environment.GetEnvironmentVariable("KIMKIM_ENGINE_BIN") ?? paths.EngineExecutablePath;
        AppComposition.ConfigureServices(builder.Services, paths, enginePath);

        _host = builder.Build();
        _host.Start();
        var services = _host.Services;
        var logger = services.GetRequiredService<ILogger<App>>();
        var state = new VpnStateMachine();
        var settingsService = services.GetRequiredService<ISettingsService>();

        // Тема — до создания окна, без вспышки «чужой» темы на первом кадре.
        var initialSettings = await settingsService.LoadAsync();
        ThemeManager.Apply(initialSettings.Theme, Palette);

        var resolver = services.GetRequiredService<IConfigurationResolver>();
        var catalogProvider = services.GetRequiredService<V2NodesCatalogProvider>();
        var catalogUpdate = services.GetRequiredService<CatalogUpdateService>();
        var ticker = new DispatcherTicker();

        // Локальный стек сразу (без сети/IPC — стартап не блокируется), апгрейд на службу фоном.
        // Прямой IP для верификации — фоном: verifier прочитает его к моменту Connect.
        _ = CaptureDirectExitIpAsync();
        var (localManager, localMonitor, localAdapter) = BuildLocalStack(services, state, resolver);
        var router = new ConnectionManagerRouter(localManager);

        // Recovery uses the router, not the local manager directly, so retries
        // participate in the same operation gate as backend handover and UI actions.
        var reconnectCoordinator = new VpnReconnectCoordinator(
            router,
            nextServerProvider: () => null,
            services.GetRequiredService<ILogger<VpnReconnectCoordinator>>(),
            failoverServerProvider: (current, attemptedServerIds) =>
            {
                if (current is null
                    || !catalogProvider.TryGetCachedServers(current.CountryCode, out var cachedServers))
                {
                    return null;
                }

                return cachedServers
                    .Where(server => server.IsAvailable && !attemptedServerIds.Contains(server.Id))
                    .OrderBy(server => server.LatencyMs ?? int.MaxValue)
                    .ThenBy(server => server.DisplayName, StringComparer.InvariantCulture)
                    .FirstOrDefault();
            });
        if (localMonitor is not null)
        {
            localMonitor.ConnectionLost += (_, _) =>
            {
                if (ReferenceEquals(router.Current, localManager))
                {
                    reconnectCoordinator.OnLinkLost();
                }
            };
        }

        localAdapter.UnexpectedExit += (_, _) =>
        {
            if (ReferenceEquals(router.Current, localManager))
            {
                reconnectCoordinator.OnLinkLost();
            }
        };

        _mainViewModel = new MainViewModel(
            services.GetRequiredService<IServerCatalogProvider>(),
            router,
            state,
            settingsService,
            ticker,
            onCountrySelected: cc =>
            {
                catalogUpdate.SetSelectedCountry(cc);
                return Task.CompletedTask;
            },
            onThemeChanged: theme => ThemeManager.Apply(theme, Palette),
            onSettingsApplied: settings =>
            {
                if (_mainWindow is not null)
                {
                    _mainWindow.MinimizeToTrayOnClose = settings.MinimizeToTray;
                }
            },
            onRefreshRequested: () => catalogUpdate.RefreshNowAsync());

        // Фоновые обновления каталога: события здоровья летят на каждый сервер —
        // схлопываем в пакет на страну и подаём списки в VM, чтобы счётчики
        // всех стран обновлялись автоматически, а не только открытой пользователем.
        catalogProvider.CountryUpdated += (_, cc) => ScheduleCountryUpdate(catalogProvider, cc);
        catalogUpdate.CountryHealthChanged += (_, cc) => ScheduleCountryUpdate(catalogProvider, cc);

        // Итог прохода по стране (список + проверки): по нему интерфейс отличает «ещё проверяем»
        // от «в стране нет серверов» и «источник недоступен».
        catalogUpdate.CountryCheckCompleted += (_, result) =>
            DispatchOnUi(() => _mainViewModel!.OnCountryCheckCompleted(result));
        if (localMonitor is not null)
        {
            localMonitor.Snapshot += (_, snapshot) => DispatchOnUi(() => _mainViewModel!.OnSnapshot(snapshot));
        }
        _ = PushInitialCountryCountsAsync(catalogProvider);

        // Приоритет каталога: страна активного подключения (§7.1) + трей.
        state.StateChanged += (_, newState) => DispatchOnUi(() =>
        {
            catalogUpdate.SetActiveCountry(newState == VpnConnectionState.Connected
                ? router.CurrentServer?.CountryCode
                : null);
            _tray?.UpdateState(newState == VpnConnectionState.Connected, _mainViewModel!.StateText);
        });

        _tray = TrayController.Create(
            onShow: () => DispatchOnUi(() =>
            {
                if (_mainWindow is null)
                {
                    return;
                }

                if (_mainWindow.WindowState == WindowState.Minimized)
                {
                    _mainWindow.WindowState = WindowState.Normal;
                }

                _mainWindow.Show();
                _mainWindow.Activate();
            }),
            onConnect: () => DispatchOnUi(() => _mainViewModel!.ConnectCommand.Execute(null)),
            onDisconnect: () => DispatchOnUi(() => _mainViewModel!.DisconnectCommand.Execute(null)),
            onExit: () => DispatchOnUi(ExitApplication));

        _mainWindow = new MainWindow
        {
            DataContext = _mainViewModel,
            MinimizeToTrayOnClose = initialSettings.MinimizeToTray,
        };
        _mainWindow.Show();

        _ = SafeFireAndForget(_mainViewModel.InitializeAsync(), logger, "view model init");
        _ = SafeFireAndForget(
            TryUpgradeToServiceAsync(router, state, resolver, reconnectCoordinator, logger, _lifetimeCts.Token),
            logger,
            "service upgrade");
    }

    /// <summary>Аварийный журнал: необработанные исключения UI-потока, домена и задач.</summary>
    private static string CrashLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KimKimVPN", "logs", "crash.log");

    private void InstallCrashHandlers()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            ReportFatal(e.Exception, "dispatcher");
            e.Handled = true;
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            ReportFatal(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject.ToString() ?? "unknown"), "appdomain");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ReportFatal(e.Exception, "unobserved-task");
            e.SetObserved();
        };
    }

    private static void ReportFatal(Exception exception, string source)
    {
        try
        {
            var directory = Path.GetDirectoryName(CrashLogPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.AppendAllText(
                CrashLogPath,
                $"{DateTimeOffset.Now:O} [{source}] {SecretScrubber.Scrub(exception.ToString())}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Окно коалесценции событий каталога: события стран собираются в пачку не чаще раза в 400 мс.</summary>
    private static readonly TimeSpan CountryUpdateBatchInterval = TimeSpan.FromMilliseconds(400);

    private readonly object _countryUpdatesGate = new();
    private HashSet<string> _pendingCountryUpdates = new(StringComparer.OrdinalIgnoreCase);
    private bool _countryUpdateFlushRunning;

    /// <summary>
    /// Доставка обновлений каталога в VM — пачками не чаще раза в 400 мс. События проверок идут
    /// непрерывно весь проход по странам, поэтому таймер «400 мс после последнего события»
    /// откладывал бы первую пачку до конца прохода: интерфейс оставался бы без серверов, хотя
    /// они уже проверены.
    /// </summary>
    private void ScheduleCountryUpdate(V2NodesCatalogProvider provider, string countryCode)
    {
        lock (_countryUpdatesGate)
        {
            _pendingCountryUpdates.Add(countryCode);
            if (_countryUpdateFlushRunning)
            {
                return;
            }

            _countryUpdateFlushRunning = true;
        }

        _ = FlushCountryUpdatesAsync(provider);
    }

    private async Task FlushCountryUpdatesAsync(V2NodesCatalogProvider provider)
    {
        while (true)
        {
            await Task.Delay(CountryUpdateBatchInterval);

            List<string> snapshot;
            lock (_countryUpdatesGate)
            {
                if (_pendingCountryUpdates.Count == 0)
                {
                    _countryUpdateFlushRunning = false;
                    return;
                }

                snapshot = [.. _pendingCountryUpdates];
                _pendingCountryUpdates.Clear();
            }

            foreach (var country in snapshot)
            {
                if (provider.TryGetCachedServers(country, out var servers))
                {
                    var captured = servers;
                    DispatchOnUi(() => _mainViewModel?.UpdateCountryServers(country, captured));
                }
            }
        }
    }

    /// <summary>Начальные счётчики стран из кэша каталога (диск уже загружен сервисом).</summary>
    private async Task PushInitialCountryCountsAsync(V2NodesCatalogProvider provider)
    {
        await Task.Yield();
        foreach (var country in VpnClient.Core.Services.CountryCatalog.All)
        {
            if (provider.TryGetCachedServers(country.Code, out var servers))
            {
                var captured = servers;
                DispatchOnUi(() => _mainViewModel?.UpdateCountryServers(country.Code, captured));
            }
        }
    }

    private async Task CaptureDirectExitIpAsync()
    {
        _directExitIp = await TunnelVerification.CaptureDirectExitIpAsync();
    }

    private static async Task SafeFireAndForget(Task task, ILogger logger, string name)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Background startup task failed: {Name}", name);
        }
    }

    private (VpnConnectionManager Manager, VpnConnectionMonitor? Monitor, SingBoxEngineAdapter Adapter) BuildLocalStack(
        IServiceProvider services,
        VpnStateMachine state,
        IConfigurationResolver resolver)
    {
        var adapter = services.GetRequiredService<SingBoxEngineAdapter>();
        var logger = services.GetRequiredService<ILogger<VpnConnectionMonitor>>();
        VpnConnectionManager? managerRef = null;

        // Как и служба: системный TUN (иначе «подключено», а трафик идёт мимо —
        // именно это наблюдалось на тестовой VM). KIMKIM_VPN_MODE=proxy — отладка.
        var runMode = string.Equals(Environment.GetEnvironmentVariable("KIMKIM_VPN_MODE"), "proxy", StringComparison.OrdinalIgnoreCase)
            ? SingBoxRunMode.Proxy
            : SingBoxRunMode.Tun;
        var clashSecret = Guid.NewGuid().ToString("N");

        var prober = new TunnelProber(() => managerRef?.ActiveSettings);
        var monitor = new VpnConnectionMonitor(
            adapter,
            () => managerRef?.ActiveSettings,
            new HttpClashApiClient(),
            prober,
            TimeSpan.FromSeconds(7),
            logger);
        var manager = new VpnConnectionManager(
            adapter,
            resolver,
            state,
            () => new SingBoxRunSettings(runMode, LocalProxyPort: 23334, ClashApiPort: 23335, ClashApiSecret: clashSecret),
            monitor,
            tunnelVerifier: TunnelVerification.CreateVerifier(
                prober,
                _directExitIp,
                message => logger.LogInformation("{Message}", message)));
        managerRef = manager;

        services.GetRequiredService<VpnConnectionMonitorAccessor>().AttachMonitor(monitor);
        return (manager, monitor, adapter);
    }

    private async Task TryUpgradeToServiceAsync(
        ConnectionManagerRouter router,
        VpnStateMachine state,
        IConfigurationResolver resolver,
        VpnReconnectCoordinator reconnectCoordinator,
        ILogger<App> logger,
        CancellationToken cancellationToken)
    {
        // The service may start later than the GUI (for example after Windows service recovery).
        // Keep retrying until a working IPC channel has been established.
        while (!cancellationToken.IsCancellationRequested)
        {
            VpnServiceIpcClient? client = null;
            RemoteVpnConnectionManager? remote = null;
            try
            {
                client = new VpnServiceIpcClient("kimkim-vpn-service");
                await client.ConnectAsync(TimeSpan.FromSeconds(3), cancellationToken);
                remote = new RemoteVpnConnectionManager(client, state, resolver);
                remote.SetActive(false);
                remote.SnapshotReceived += (_, snapshot) => DispatchOnUi(() => _mainViewModel?.OnSnapshot(snapshot));
                remote.StateChanged += (_, newState) =>
                {
                    // When the pipe is gone, service-side recovery is automatically
                    // re-enabled by the IPC session observer. Avoid competing retries
                    // until this GUI has a live session and has reclaimed ownership.
                    if (newState == VpnConnectionState.Error
                        && client.IsConnected
                        && ReferenceEquals(router.Current, remote))
                    {
                        reconnectCoordinator.OnLinkLost();
                    }
                };

                if (await router.TryUpgradeAsync(remote))
                {
                    logger.LogInformation("Upgraded to service-backed connection manager (IPC)");
                }
                else
                {
                    logger.LogInformation("VPN service reachable; service upgrade deferred until local tunnel disconnects");
                    router.DeferUpgrade(remote);

                    // Keep the deferred backend inactive while the in-process tunnel is busy.
                    // Retry the handover when it later disconnects or enters Error; otherwise
                    // a failed local engine could leave the app on the fallback backend forever.
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                        if (await router.TryUpgradeAsync(remote))
                        {
                            logger.LogInformation("Activated service-backed connection manager after local tunnel became idle");
                            break;
                        }
                    }
                }

                if (ReferenceEquals(router.Current, remote))
                {
                    await MonitorActiveServiceBackendAsync(remote, logger, cancellationToken);
                }

                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (remote is not null)
                {
                    router.CancelDeferredUpgrade(remote);
                    remote.Dispose();
                }
                if (remote is null && client is not null)
                {
                    await client.DisposeAsync();
                }

                return;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or VpnException or OperationCanceledException)
            {
                if (remote is not null)
                {
                    router.CancelDeferredUpgrade(remote);
                    remote.Dispose();
                }
                if (remote is null && client is not null)
                {
                    await client.DisposeAsync();
                }

                logger.LogWarning("VPN service not available yet; retrying discovery: {Message}", ex.Message);
            }

            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
        }
    }

    private static async Task MonitorActiveServiceBackendAsync(
        RemoteVpnConnectionManager remote,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // Keep the IPC session alive while this GUI owns recovery. When the pipe
        // drops, the service resumes autonomous recovery; the next successful
        // resynchronization reclaims GUI ownership for catalog-based failover.
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await remote.ResynchronizeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or VpnException or ObjectDisposedException)
            {
                logger.LogWarning("Service IPC resynchronization failed; service retains recovery ownership: {Message}", ex.Message);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private void ExitApplication()
    {
        AllowWindowClose = true;
        _ = DisconnectBeforeExitAsync();
        Shutdown();
    }

    private async Task DisconnectBeforeExitAsync()
    {
        try
        {
            if (_mainViewModel is not null)
            {
                await _mainViewModel.DisconnectSilentlyAsync();
            }
        }
        catch (Exception)
        {
            // Завершение приложения не должно падать.
        }
    }

    private void DispatchOnUi(Action action) => Dispatcher.BeginInvoke(action);

    protected override void OnExit(ExitEventArgs e)
    {
        _lifetimeCts.Cancel();
        _tray?.Dispose();
        _mainViewModel?.Dispose();
        if (_host is not null)
        {
            _host.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            _host.Dispose();
        }

        base.OnExit(e);
    }
}

/// <summary>Даёт доступ к локальному монитору для подписки на снимки (dev-режим).</summary>
public sealed class VpnConnectionMonitorAccessor
{
    public VpnConnectionMonitor? Monitor { get; private set; }

    public void AttachMonitor(VpnConnectionMonitor monitor) => Monitor = monitor;
}
