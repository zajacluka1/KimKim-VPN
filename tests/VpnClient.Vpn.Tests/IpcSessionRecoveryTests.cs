using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Ipc;

namespace VpnClient.Vpn.Tests;

public sealed class IpcSessionRecoveryTests
{
    [Fact]
    public async Task Server_accepts_a_new_client_after_an_invalid_frame()
    {
        var pipeName = "kimkim-invalid-frame-" + Guid.NewGuid().ToString("N");
        using var serverCts = new CancellationTokenSource();
        var server = new VpnServiceIpcServer(
            pipeName,
            new InlineHandler(command => Task.FromResult<object?>(command == IpcCommands.State ? "service-alive" : null)),
            NullLogger<VpnServiceIpcServer>.Instance);
        var serverTask = Task.Run(() => server.RunAsync(serverCts.Token));

        try
        {
            await using (var malformedClient = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous))
            {
                await malformedClient.ConnectAsync(5000);
                var oversizedHeader = new byte[sizeof(int)];
                BinaryPrimitives.WriteInt32LittleEndian(oversizedHeader, 256 * 1024 + 1);
                await malformedClient.WriteAsync(oversizedHeader);
                await malformedClient.FlushAsync();
            }

            // The server should discard only the malformed session and recreate
            // the pipe instead of terminating its background service.
            await using var validClient = new VpnServiceIpcClient(pipeName, Environment.ProcessPath);
            await validClient.ConnectAsync(TimeSpan.FromSeconds(5));
            var response = await validClient.SendAsync(
                IpcCommands.State,
                null,
                TimeSpan.FromSeconds(5));

            Assert.True(response.Ok);
            Assert.Equal("service-alive", response.Payload?.GetString());
            Assert.False(serverTask.IsFaulted);
        }
        finally
        {
            serverCts.Cancel();
            await server.DisposeAsync();
            await serverTask.IgnoreCancellation();
        }
    }

    private sealed class InlineHandler(Func<string, Task<object?>> handle) : IIpcRequestHandler
    {
        public Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
            => handle(command);
    }
}
