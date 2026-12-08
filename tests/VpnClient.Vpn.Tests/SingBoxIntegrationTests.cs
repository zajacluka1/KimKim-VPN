using System.Diagnostics;
using System.Net.Sockets;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Models;
using VpnClient.Vpn.Engines;

namespace VpnClient.Vpn.Tests;

/// <summary>
/// Интеграция с реальным sing-box. Активируется переменной окружения
/// KIMKIM_SINGBOX=&lt;путь к sing-box.exe&gt;; без неё тесты молча проходят.
/// Схему TUN-конфигурации `sing-box check` валидирует без создания адаптера.
/// </summary>
public class SingBoxIntegrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-engine-" + Guid.NewGuid().ToString("N"));

    private static string? EnginePath => Environment.GetEnvironmentVariable("KIMKIM_SINGBOX");

    [Fact]
    public async Task Check_then_run_proxy_mode_and_stop()
    {
        if (EnginePath is null)
        {
            return;
        }

        var (adapter, proxyPort) = CreateAdapter();
        using (adapter)
        {
            await adapter.StartAsync(MakeConfiguration(), MakeSettings(proxyPort));

            Assert.True(await adapter.IsRunningAsync());

            // mixed-inbound слушает локальный порт — движок реально поднялся.
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", proxyPort);
            Assert.True(tcp.Connected);

            await adapter.StopAsync();
            Assert.False(await adapter.IsRunningAsync());
        }
    }

    [Fact]
    public async Task Tun_mode_config_passes_engine_check()
    {
        if (EnginePath is null)
        {
            return;
        }

        var generator = new SingBoxConfigGenerator();
        var configPath = Path.Combine(_tempDir, "tun.json");
        generator.WriteFile(
            MakeConfiguration(),
            new SingBoxRunSettings(SingBoxRunMode.Tun, LocalProxyPort: 0, ClashApiPort: 23335, ClashApiSecret: "s"),
            configPath);

        var exit = await RunCheckAsync(configPath);

        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task Missing_engine_binary_fails_with_engine_unavailable()
    {
        var (adapter, proxyPort) = CreateAdapter(executable: Path.Combine(_tempDir, "missing.exe"));
        using (adapter)
        {
            var ex = await Assert.ThrowsAsync<VpnException>(
                () => adapter.StartAsync(MakeConfiguration(), MakeSettings(proxyPort)));
            Assert.Equal(VpnErrorCode.EngineUnavailable, ex.Error.Code);
        }
    }

    [Fact]
    public async Task Secret_config_is_deleted_after_failure_and_stop()
    {
        // 1) Ошибка до запуска движка: конфиг с секретами не должен остаться на диске.
        var (adapter, proxyPort) = CreateAdapter(executable: Path.Combine(_tempDir, "missing.exe"));
        using (adapter)
        {
            await Assert.ThrowsAsync<VpnException>(
                () => adapter.StartAsync(MakeConfiguration(), MakeSettings(proxyPort)));
            var configPath = Path.Combine(adapter.WorkingDirectory, "config.json");
            Assert.False(File.Exists(configPath));
        }

        if (EnginePath is null)
        {
            return; // вторая часть требует реального движка
        }

        // 2) Успешный запуск → Stop: конфиг стирается (ТЗ §13.2).
        var (live, livePort) = CreateAdapter();
        using (live)
        {
            await live.StartAsync(MakeConfiguration(), MakeSettings(livePort));
            Assert.True(File.Exists(Path.Combine(live.WorkingDirectory, "config.json")));
            await live.StopAsync();
            Assert.False(File.Exists(Path.Combine(live.WorkingDirectory, "config.json")));
        }
    }

    private (SingBoxEngineAdapter Adapter, int ProxyPort) CreateAdapter(string? executable = null)
    {
        var proxyPort = FindFreePort();
        var adapter = new SingBoxEngineAdapter(
            new SingBoxEngineOptions
            {
                ExecutablePath = executable ?? EnginePath ?? "sing-box.exe",
                WorkingDirectory = Path.Combine(_tempDir, "engine-" + proxyPort),
                StartupGrace = TimeSpan.FromSeconds(3),
            },
            new SingBoxConfigGenerator(),
            MakeSettings(proxyPort));
        return (adapter, proxyPort);
    }

    private static SingBoxRunSettings MakeSettings(int proxyPort) =>
        new(SingBoxRunMode.Proxy, proxyPort, ClashApiPort: FindFreePort(), ClashApiSecret: "it-secret");

    private static VpnServerConfiguration MakeConfiguration() => new()
    {
        // Адрес недоступен — движок всё равно поднимает inbound; сети не требуется.
        Protocol = VpnProtocolKind.Trojan,
        Transport = VpnTransportKind.Tcp,
        Security = VpnSecurityKind.Tls,
        Host = "203.0.113.1",
        Port = 443,
        Password = "pw",
        ServerName = "test.invalid",
    };

    private async Task<int> RunCheckAsync(string configPath)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = EnginePath!,
            Arguments = $"check -c \"{configPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("failed to start sing-box");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static int FindFreePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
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
