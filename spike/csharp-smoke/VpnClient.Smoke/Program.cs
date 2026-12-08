using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Infrastructure.ConfigurationParsing;
using VpnClient.Infrastructure.HealthChecks;
using VpnClient.Infrastructure.ServerCatalog;
using VpnClient.Vpn.Connection;
using VpnClient.Vpn.Engines;
using VpnClient.Vpn.Monitoring;

// Живой E2E верификации туннеля: каталог → живой сервер → менеджер с верификатором
// (ActiveSettings до verify, IP-сравнение) → реальный sing-box в proxy-режиме.

var config = V2NodesSourceConfig.Default;
using var http = new HttpClient();
http.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);

var key = await new SubscriptionKeyProvider(http, config, Path.Combine(Path.GetTempPath(), "kimkim-smoke-key.txt"))
    .GetKeyAsync();
var body = await http.GetStringAsync(new SubscriptionUrlBuilder(config).Build("de", key));
SubscriptionDecoder.TryDecode(body, out var links);

var candidates = new List<(VpnServer Server, VpnServerConfiguration Cfg)>();
foreach (var link in links)
{
    if (ShareLinkParser.TryParse(link, out var cfg, out var name))
    {
        candidates.Add((ServerNormalizer.Create("de", cfg, name, DateTimeOffset.UtcNow), cfg));
    }
}

var checker = new TransportHealthChecker(TimeSpan.FromSeconds(2));
VpnServer? target = null;
foreach (var (server, _) in candidates)
{
    if ((await checker.CheckAvailabilityAsync(server)).Availability == ServerAvailability.Available)
    {
        target = server;
        break;
    }
}

if (target is null)
{
    Console.WriteLine("no available server in this snapshot");
    return 1;
}

Console.WriteLine($"target: {target.DisplayName} ({target.Host}:{target.Port})");

var map = candidates
    .DistinctBy(c => c.Server.ConfigurationReference, StringComparer.Ordinal)
    .ToDictionary(c => c.Server.ConfigurationReference, c => c.Cfg);
var settings = new SingBoxRunSettings(SingBoxRunMode.Proxy, FreePort(), FreePort(), "smoke-secret");
var engine = new SingBoxEngineAdapter(
    new SingBoxEngineOptions
    {
        ExecutablePath = @"C:\Users\John\works\KimKim-VPN\spike\singbox\sing-box.exe",
        WorkingDirectory = Path.Combine(Path.GetTempPath(), "kimkim-smoke-engine"),
    },
    new SingBoxConfigGenerator(),
    settings);

var state = new VpnStateMachine();
VpnConnectionManager? managerRef = null;
var prober = new TunnelProber(() => managerRef?.ActiveSettings);
var monitor = new VpnConnectionMonitor(
    engine,
    () => managerRef?.ActiveSettings,
    new HttpClashApiClient(),
    prober,
    TimeSpan.FromSeconds(7),
    NullLogger<VpnConnectionMonitor>.Instance);

var directIp = await TunnelVerification.CaptureDirectExitIpAsync();
Console.WriteLine($"direct exit ip: {directIp ?? "unknown"}");

var manager = new VpnConnectionManager(
    engine,
    new MapResolver(map),
    state,
    () => settings,
    monitor,
    tunnelVerifier: TunnelVerification.CreateVerifier(
        prober,
        directIp,
        message => Console.WriteLine(message)));
managerRef = manager;

try
{
    await manager.ConnectAsync(target);
}
catch (VpnException ex)
{
    Console.WriteLine($"CONNECT FAILED [{ex.Error.Code}]: {ex.Error.TechnicalDescription}");
    engine.Dispose();
    monitor.Dispose();
    return 1;
}

Console.WriteLine($"state after connect: {state.Current}");
var statistics = await manager.GetConnectionStatisticsAsync();
Console.WriteLine($"statistics: down={statistics?.BytesReceived ?? 0}B");
await manager.DisconnectAsync();
Console.WriteLine($"state after disconnect: {state.Current}");
engine.Dispose();
monitor.Dispose();
return 0;

static int FreePort()
{
    using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

internal sealed class MapResolver(Dictionary<string, VpnServerConfiguration> map) : VpnClient.Core.Interfaces.IConfigurationResolver
{
    public bool TryResolve(string reference, out VpnServerConfiguration configuration)
        => map.TryGetValue(reference, out configuration!);
}
