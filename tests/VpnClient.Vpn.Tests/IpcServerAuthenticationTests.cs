using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Ipc;

namespace VpnClient.Vpn.Tests;

public sealed class IpcServerAuthenticationTests
{
    [Fact]
    public async Task Client_rejects_a_pipe_owned_by_an_unexpected_process()
    {
        var pipeName = "kimkim-spoof-" + Guid.NewGuid().ToString("N");
        using var serverCts = new CancellationTokenSource();
        var server = new VpnServiceIpcServer(
            pipeName,
            new TestHandler(),
            NullLogger<VpnServiceIpcServer>.Instance);
        var serverTask = Task.Run(() => server.RunAsync(serverCts.Token));

        // The real server is this test process. Pinning a different executable
        // simulates a local process squatting on the well-known pipe name.
        var fakeServerImage = Path.Combine(Path.GetTempPath(), "attacker", "VpnClient.Service.exe");
        await using var client = new VpnServiceIpcClient(pipeName, fakeServerImage);

        try
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => client.ConnectAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            serverCts.Cancel();
            await server.DisposeAsync();
            await serverTask.IgnoreCancellation();
        }
    }

    private sealed class TestHandler : IIpcRequestHandler
    {
        public Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
            => Task.FromResult<object?>("unexpectedly accepted");
    }
}
