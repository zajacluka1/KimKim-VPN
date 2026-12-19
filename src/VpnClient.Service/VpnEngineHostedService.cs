using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Ipc;
using VpnClient.Service;
using VpnClient.Vpn.Connection;
using VpnClient.Vpn.Engines;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.Service;

/// <summary>
/// Хост службы: собирает движок/менеджер/монитор/реконнект и выставляет их
/// через IPC. Запускается Windows-службой (SYSTEM) из манифеста MSIX
/// (desktop6:Service) либо вручную для отладки.
/// </summary>
public sealed class VpnEngineHostedService : BackgroundService
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<VpnEngineHostedService> _logger;

    public VpnEngineHostedService(ILoggerFactory loggerFactory, ILogger<VpnEngineHostedService> logger)
    {
        _loggerFactory = loggerFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var engineDirectory = AppContext.BaseDirectory;
        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "KimKimVPN");
        VpnClient.Infrastructure.Storage.WindowsDirectorySecurity.RestrictToSystemAndAdministrators(dataDirectory);
        var runtimeDirectory = Path.Combine(dataDirectory, "runtime");
        VpnClient.Infrastructure.Storage.WindowsDirectorySecurity.RestrictToSystemAndAdministrators(runtimeDirectory);
        RemoveStaleEngineConfiguration(runtimeDirectory);

        var generator = new SingBoxConfigGenerator();
        var resolver = new PushedConfigurationResolver();
        var state = new VpnStateMachine();
        VpnConnectionManager? managerRef = null;

        // Рабочий режим — системный TUN; KIMKIM_VPN_MODE=proxy оставлен для отладки службы.
        var runMode = string.Equals(Environment.GetEnvironmentVariable("KIMKIM_VPN_MODE"), "proxy", StringComparison.OrdinalIgnoreCase)
            ? SingBoxRunMode.Proxy
            : SingBoxRunMode.Tun;
        var clashSecret = Guid.NewGuid().ToString("N");

        var adapter = new SingBoxEngineAdapter(
            new SingBoxEngineOptions
            {
                // The packaged service always launches the engine shipped in its own
                // read-only MSIX package. Environment overrides are reserved for the
                // unprivileged GUI development path and are not honored under SYSTEM.
                ExecutablePath = Path.Combine(engineDirectory, "sing-box.exe"),
                WorkingDirectory = runtimeDirectory,
            },
            generator,
            new SingBoxRunSettings(runMode, LocalProxyPort: 23334, ClashApiPort: 23335, ClashApiSecret: clashSecret));

        var prober = new TunnelProber(() => managerRef?.ActiveSettings);
        var monitor = new VpnConnectionMonitor(
            adapter,
            () => managerRef?.ActiveSettings,
            new HttpClashApiClient(),
            prober,
            TimeSpan.FromSeconds(7),
            _loggerFactory.CreateLogger<VpnConnectionMonitor>());

        var directExitIp = await TunnelVerification.CaptureDirectExitIpAsync();
        var manager = new VpnConnectionManager(
            adapter,
            resolver,
            state,
            () => new SingBoxRunSettings(runMode, LocalProxyPort: 23334, ClashApiPort: 23335, ClashApiSecret: clashSecret),
            monitor,
            tunnelVerifier: TunnelVerification.CreateVerifier(
                prober,
                directExitIp,
                message => _logger.LogInformation("{Message}", message)));
        managerRef = manager;

        // The service is the recovery owner by default and while no GUI session
        // owns the active remote backend. The GUI can temporarily claim ownership
        // after a successful router handover; session close restores service recovery.
        var reconnectCoordinator = new VpnReconnectCoordinator(
            manager,
            nextServerProvider: () => null,
            _loggerFactory.CreateLogger<VpnReconnectCoordinator>());
        monitor.ConnectionLost += (_, _) =>
        {
            state.Force(VpnConnectionState.Error);
            reconnectCoordinator.OnLinkLost();
        };
        adapter.UnexpectedExit += (_, _) =>
        {
            state.Force(VpnConnectionState.Error);
            reconnectCoordinator.OnLinkLost();
        };

        var handler = new IpcVpnRequestHandler(manager, resolver, reconnectCoordinator, stoppingToken);

        // The pipe ACL is limited to SYSTEM and interactive users. In packaged mode,
        // the peer validator additionally requires the exact GUI executable and the
        // expected MSIX package family identity; development override disables PFN check.
        var peerValidator = ProcessImagePeerValidator.ForServiceDirectory(
            engineDirectory,
            Environment.GetEnvironmentVariable(ProcessImagePeerValidator.AllowedDirectoryVariable));
        _logger.LogInformation("IPC clients are accepted only from processes in: {Directory}", peerValidator.AllowedImagePath);
        await using var server = new VpnServiceIpcServer(
            "kimkim-vpn-service",
            handler,
            _loggerFactory.CreateLogger<VpnServiceIpcServer>(),
            peerValidator);

        state.StateChanged += async (_, newState) =>
            await server.PublishEventAsync(
                IpcEvents.State,
                new VpnConnectionStateDto(
                    newState.ToString(),
                    manager.CurrentServer ?? reconnectCoordinator.LastRecoveryServer),
                stoppingToken);
        monitor.Snapshot += async (_, snapshot) =>
            await server.PublishEventAsync(IpcEvents.Snapshot, snapshot, stoppingToken);

        _logger.LogInformation("KimKim VPN service started");
        try
        {
            await server.RunAsync(stoppingToken);
        }
        finally
        {
            _logger.LogInformation("KimKim VPN service stopping");
            await manager.DisconnectAsync(CancellationToken.None);
            resolver.Clear();
            reconnectCoordinator.Dispose();
            adapter.Dispose();
            monitor.Dispose();
        }
    }

    /// <summary>
    /// A service crash can leave the last generated configuration on disk. Remove
    /// both the active file and its atomic-write temporary file before accepting IPC.
    /// The runtime directory ACL is already restricted to SYSTEM and administrators.
    /// </summary>
    private void RemoveStaleEngineConfiguration(string runtimeDirectory)
    {
        foreach (var fileName in new[] { "config.json", "config.json.tmp" })
        {
            var path = Path.Combine(runtimeDirectory, fileName);
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    _logger.LogInformation("Removed stale VPN runtime file: {FileName}", fileName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogCritical(ex, "Unable to remove stale VPN runtime file {FileName}; refusing to start service", fileName);
                throw new InvalidOperationException("The VPN service cannot start while stale runtime credentials remain on disk.", ex);
            }
        }
    }
}
