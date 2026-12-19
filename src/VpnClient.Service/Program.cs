using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VpnClient.Infrastructure.Logging;
using VpnClient.Infrastructure.Storage;
using VpnClient.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "KimKimVpnService");

// Prevent default Console/Debug/EventSource/EventLog providers from writing
// unredacted exception and process output data outside the credential scrubber.
// Clear after Windows Service integration is registered, then install only the scrubbed file provider.
builder.Logging.ClearProviders();

// Файловый журнал службы: без него диагностика на стенде невозможна.
var serviceLogsDirectory = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "KimKimVPN", "logs");
WindowsDirectorySecurity.RestrictToSystemAndAdministrators(serviceLogsDirectory);
builder.Logging.AddProvider(new RollingFileLoggerProvider(
    Path.Combine(serviceLogsDirectory, "service.log"), maxBytes: 5_000_000, maxRolledFiles: 5));

builder.Services.AddHostedService<VpnEngineHostedService>();

var host = builder.Build();
host.Run();
