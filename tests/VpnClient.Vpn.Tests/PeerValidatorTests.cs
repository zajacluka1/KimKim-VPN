using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Ipc;

namespace VpnClient.Vpn.Tests;

/// <summary>
/// Служба выполняет команды под SYSTEM: клиентом pipe может быть только процесс из каталога пакета.
/// Эти тесты закрепляют правило каталога и то, как оно строится для службы.
/// </summary>
public sealed class PeerValidatorTests
{
    private const string PackageRoot = @"C:\Program Files\WindowsApps\KimKim.KimKim-VPN_1.0.0.0_x64__zhvq60q6py7sy";

    private readonly string _pipeName = "kimkim-peer-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Service_directory_resolves_to_the_package_root()
    {
        var validator = ProcessImagePeerValidator.ForServiceDirectory(Path.Combine(PackageRoot, "VpnClient.Service"));

        Assert.Equal(Path.Combine(PackageRoot, "VpnClient.App", "VpnClient.App.exe"), validator.AllowedImagePath);
        Assert.True(validator.IsAllowedImage(Path.Combine(PackageRoot, "VpnClient.App", "VpnClient.App.exe"))); // GUI
        Assert.False(validator.IsAllowedImage(Path.Combine(PackageRoot, "VpnClient.Service", "VpnClient.Service.exe")));
    }

    [Fact]
    public void Images_outside_the_package_root_are_rejected()
    {
        var validator = ProcessImagePeerValidator.ForServiceDirectory(Path.Combine(PackageRoot, "VpnClient.Service"));

        Assert.False(validator.IsAllowedImage(Path.Combine(PackageRoot + "-other-x64__abc", "VpnClient.App", "VpnClient.App.exe")));
        Assert.False(validator.IsAllowedImage(Path.Combine(PackageRoot, "VpnClient.App", "..", "..", "Other", "tool.exe"))); // «..» не обходится
        Assert.False(validator.IsAllowedImage(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe")));
        Assert.False(validator.IsAllowedImage(Path.Combine(Path.GetTempPath(), "VpnClient.App.exe")));
        Assert.False(validator.IsAllowedImage(string.Empty));
    }

    [Fact]
    public void Debug_override_replaces_the_package_root()
    {
        var debugRoot = Path.Combine(Path.GetTempPath(), "kimkim-debug-" + Guid.NewGuid().ToString("N"));

        var overridden = ProcessImagePeerValidator.ForServiceDirectory(Path.Combine(PackageRoot, "VpnClient.Service"), debugRoot);
        var blankOverride = ProcessImagePeerValidator.ForServiceDirectory(Path.Combine(PackageRoot, "VpnClient.Service"), "  ");

        Assert.True(overridden.IsAllowedImage(Path.Combine(debugRoot, "VpnClient.App", "VpnClient.App.exe")));
        Assert.False(overridden.IsAllowedImage(Path.Combine(PackageRoot, "VpnClient.App", "VpnClient.App.exe")));
        Assert.Equal(Path.Combine(PackageRoot, "VpnClient.App", "VpnClient.App.exe"), blankOverride.AllowedImagePath); // пустое переопределение игнорируется
    }

    [Fact]
    public void Drive_root_service_directory_falls_back_to_itself()
    {
        var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System))!;

        var validator = ProcessImagePeerValidator.ForServiceDirectory(root);

        Assert.Equal(Path.Combine(root, "VpnClient.App", "VpnClient.App.exe"), validator.AllowedImagePath); // у корня диска нет родителя
    }

    /// <summary>Реальный pipe: клиент из разрешённого каталога (сам тест-хост) проходит проверку и получает ответ.</summary>
    [Fact]
    public async Task Peer_validator_accepts_a_client_process_from_the_allowed_directory()
    {
        // Валидатор узнаёт образ процесса через QueryFullProcessImageName (всегда длинный путь) —
        // каталог для сравнения берём в той же форме.
        var image = ToLongPath(Environment.ProcessPath ?? throw new InvalidOperationException("Process path is unavailable"));
        var validator = new ProcessImagePeerValidator(image);
        Assert.Equal(image, validator.AllowedImagePath);
        Assert.True(validator.IsAllowedImage(image));
        var server = new VpnServiceIpcServer(
            _pipeName,
            new InlineHandler(_ => Task.FromResult<object?>("ok")),
            NullLogger<VpnServiceIpcServer>.Instance,
            validator);
        using var cts = new CancellationTokenSource();
        var serverTask = Task.Run(() => server.RunAsync(cts.Token));

        await using var client = new VpnServiceIpcClient(_pipeName, Environment.ProcessPath);
        await client.ConnectAsync(TimeSpan.FromSeconds(5));
        var response = await client.SendAsync(IpcCommands.State, null, TimeSpan.FromSeconds(5));

        Assert.True(response.Ok);
        Assert.Equal("ok", response.Payload?.GetString());

        cts.Cancel();
        await server.DisposeAsync();
        await serverTask.IgnoreCancellation();
    }

    private static string ToLongPath(string path)
    {
        var buffer = new StringBuilder(1024);
        var length = GetLongPathName(path, buffer, (uint)buffer.Capacity);
        return length > 0 && length < buffer.Capacity ? buffer.ToString() : path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathName(string shortPath, StringBuilder buffer, uint bufferLength);
}

file sealed class InlineHandler(Func<string, Task<object?>> handle) : IIpcRequestHandler
{
    public Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
        => handle(command);
}
