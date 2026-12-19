using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Services;
using VpnClient.Ipc;
using VpnClient.Vpn.Connection;
using VpnClient.Vpn.Engines;
using VpnClient.Vpn.Monitoring;

namespace VpnClient.Vpn.Tests;

/// <summary>
/// IPC-транспорт и клиент-менеджер: реальные named pipes в одном процессе
/// (серверная сторона с полноценным VpnConnectionManager на фейковом движке).
/// </summary>
public class IpcRoundtripTests : IAsyncDisposable
{
    private readonly string _pipeName = "kimkim-test-" + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _serverCts = new();

    [Fact]
    public async Task Protocol_roundtrips_envelope_through_stream()
    {
        using var stream = new MemoryStream();
        var envelope = IpcEnvelope.Request("id-1", "state", new { ping = "pong" });

        await IpcProtocol.WriteAsync(stream, envelope, CancellationToken.None);
        stream.Position = 0;
        var read = await IpcProtocol.ReadAsync(stream, CancellationToken.None);

        Assert.NotNull(read);
        Assert.Equal("req", read!.Type);
        Assert.Equal("id-1", read.Id);
        Assert.Equal("state", read.Command);
        Assert.Equal("pong", read.Payload!.Value.GetProperty("ping").GetString());
    }

    [Fact]
    public async Task Full_flow_connect_state_statistics_events_over_named_pipe()
    {
        var engine = new FakeEngineController();
        engine.OnStart = _ => Task.Run(() => engine.Running = true);
        var resolver = new MapResolver();
        resolver.Map["ref-1"] = MakeConfiguration();
        var state = new VpnStateMachine();
        VpnConnectionManager? managerRef = null;
        var monitor = new VpnConnectionMonitor(
            engine,
            () => managerRef?.ActiveSettings,
            new FakeClashApiClient { Alive = true, DownloadTotal = 111, UploadTotal = 222 },
            new FakeTunnelProber { InternetOk = true },
            TimeSpan.FromSeconds(30), // цикл не нужен: снимок придёт через CheckOnce вручную
            NullLogger<VpnConnectionMonitor>.Instance);
        var manager = new VpnConnectionManager(
            engine,
            resolver,
            state,
            () => new SingBoxRunSettings(SingBoxRunMode.Proxy, 1, 2, "s"),
            monitor);
        managerRef = manager;
        var connectIntentCount = 0;
        manager.ConnectRequested += (_, _) => Interlocked.Increment(ref connectIntentCount);

        var server = new VpnServiceIpcServer(_pipeName, new ServiceSideHandler(manager), NullLogger<VpnServiceIpcServer>.Instance);

        // Связка как в VpnEngineHostedService: события менеджера/монитора → GUI.
        state.StateChanged += async (_, newState) =>
            await server.PublishEventAsync(
                IpcEvents.State,
                new VpnConnectionStateDto(newState.ToString(), manager.CurrentServer),
                CancellationToken.None);
        monitor.Snapshot += async (_, snapshot) =>
            await server.PublishEventAsync(IpcEvents.Snapshot, snapshot, CancellationToken.None);

        var serverTask = Task.Run(() => server.RunAsync(_serverCts.Token));

        await using var client = new VpnServiceIpcClient(_pipeName, Environment.ProcessPath);
        await client.ConnectAsync(TimeSpan.FromSeconds(5));

        var guiState = new VpnStateMachine();
        var remote = new RemoteVpnConnectionManager(client, guiState, resolver);
        var serverRef = MakeServer("ref-1");

        // Событие состояния: подписка ДО connect.
        var stateEvents = new List<VpnConnectionState>();
        remote.StateChanged += (_, s) => stateEvents.Add(s);

        await remote.ConnectAsync(serverRef);
        await UntilAsync(() => guiState.Current == VpnConnectionState.Connected);
        Assert.Equal(1, connectIntentCount);

        // Snapshot-событие монитора службы → GUI, пока подключение активно.
        var snapshots = new List<MonitorSnapshot>();
        remote.SnapshotReceived += (_, s) => snapshots.Add(s);
        await monitor.CheckOnceAsync(CancellationToken.None);
        await UntilAsync(() => snapshots.Count > 0);
        Assert.Equal(VpnLinkState.Healthy, snapshots[0].State);
        Assert.Equal(222, snapshots[0].BytesUploaded);

        // Статистика через remote-менеджер (из снимка службы).
        var statistics = await remote.GetConnectionStatisticsAsync();
        Assert.NotNull(statistics);
        Assert.Equal(222, statistics!.BytesSent);

        // Automatic recovery uses the distinct reconnect command and must not
        // be treated as a fresh user Connect intent by the service.
        await remote.ReconnectAsync(serverRef);
        await UntilAsync(() => guiState.Current == VpnConnectionState.Connected);
        Assert.Equal(1, connectIntentCount);

        // Служба сама шлёт события при смене состояния GUI-стороны.
        await remote.DisconnectAsync();
        await UntilAsync(() => guiState.Current == VpnConnectionState.Disconnected);

        // state-команда напрямую.
        var stateResponse = await client.SendAsync(IpcCommands.State, null, TimeSpan.FromSeconds(5));
        Assert.True(stateResponse.Ok);
        var disconnectedState = stateResponse.Payload!.Value.Deserialize<VpnConnectionStateDto>();
        Assert.Equal(nameof(VpnConnectionState.Disconnected), disconnectedState!.State);
        Assert.Null(disconnectedState.CurrentServer);

        _serverCts.Cancel();
        await server.DisposeAsync();
        await serverTask.IgnoreCancellation();
        remote.Dispose();
    }

    [Fact]
    public async Task Newer_service_error_event_is_not_overwritten_by_connect_command_response()
    {
        var handler = new CommandStateRaceHandler();
        var server = new VpnServiceIpcServer(
            _pipeName,
            handler,
            NullLogger<VpnServiceIpcServer>.Instance);
        handler.Server = server;
        var serverTask = Task.Run(() => server.RunAsync(_serverCts.Token));

        await using var client = new VpnServiceIpcClient(_pipeName, Environment.ProcessPath);
        await client.ConnectAsync(TimeSpan.FromSeconds(5));

        var resolver = new MapResolver();
        resolver.Map["ref-race"] = MakeConfiguration();
        var guiState = new VpnStateMachine();
        using var remote = new RemoteVpnConnectionManager(client, guiState, resolver);

        await remote.ConnectAsync(MakeServer("ref-race"));

        Assert.Equal(VpnConnectionState.Error, guiState.Current);
        Assert.Null(remote.CurrentServer);

        _serverCts.Cancel();
        await server.DisposeAsync();
        await serverTask.IgnoreCancellation();
    }

    [Fact]
    public async Task Client_session_close_notifies_service_recovery_observer()
    {
        var handler = new ObservingSessionHandler();
        var server = new VpnServiceIpcServer(
            _pipeName,
            handler,
            NullLogger<VpnServiceIpcServer>.Instance);
        var serverTask = Task.Run(() => server.RunAsync(_serverCts.Token));

        var client = new VpnServiceIpcClient(_pipeName, Environment.ProcessPath);
        await client.ConnectAsync(TimeSpan.FromSeconds(5));
        var response = await client.SendAsync(IpcCommands.State, null, TimeSpan.FromSeconds(5));
        Assert.True(response.Ok);

        await client.DisposeAsync();
        await handler.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _serverCts.Cancel();
        await server.DisposeAsync();
        await serverTask.IgnoreCancellation();
    }

    [Fact]
    public async Task Client_session_close_waits_for_accepted_reconnect_command_before_releasing_recovery_owner()
    {
        var handler = new SlowObservingSessionHandler();
        var server = new VpnServiceIpcServer(
            _pipeName,
            handler,
            NullLogger<VpnServiceIpcServer>.Instance);
        var serverTask = Task.Run(() => server.RunAsync(_serverCts.Token));

        var client = new VpnServiceIpcClient(_pipeName, Environment.ProcessPath);
        await client.ConnectAsync(TimeSpan.FromSeconds(5));
        var request = client.SendAsync(IpcCommands.Reconnect, null, TimeSpan.FromSeconds(10));
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await client.DisposeAsync();
        await Task.Delay(50);
        Assert.False(handler.Disconnected.Task.IsCompleted);

        // A service-lifetime reconnect deliberately ignores the dead session token.
        handler.Continue.TrySetResult();
        await handler.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            await request;
        }
        catch (Exception)
        {
            // The client has closed, so its outstanding response is expected to fail.
        }

        _serverCts.Cancel();
        await server.DisposeAsync();
        await serverTask.IgnoreCancellation();
    }

    [Fact]
    public async Task Client_reconnects_after_service_restart_and_sends_new_requests()
    {
        await using var client = new VpnServiceIpcClient(_pipeName, Environment.ProcessPath);
        using var firstCts = new CancellationTokenSource();
        var firstServer = new VpnServiceIpcServer(
            _pipeName,
            new InlineHandler(_ => Task.FromResult<object?>("first")),
            NullLogger<VpnServiceIpcServer>.Instance);
        var firstTask = Task.Run(() => firstServer.RunAsync(firstCts.Token));

        await client.ConnectAsync(TimeSpan.FromSeconds(5));
        var first = await client.SendAsync(IpcCommands.State, null, TimeSpan.FromSeconds(5));
        Assert.True(first.Ok);
        Assert.Equal("first", first.Payload?.GetString());

        firstCts.Cancel();
        await firstServer.DisposeAsync();
        await firstTask.IgnoreCancellation();
        await UntilAsync(() => !client.IsConnected);

        using var secondCts = new CancellationTokenSource();
        var secondServer = new VpnServiceIpcServer(
            _pipeName,
            new InlineHandler(_ => Task.FromResult<object?>("second")),
            NullLogger<VpnServiceIpcServer>.Instance);
        var secondTask = Task.Run(() => secondServer.RunAsync(secondCts.Token));

        await client.EnsureConnectedAsync(TimeSpan.FromSeconds(5));
        var second = await client.SendAsync(IpcCommands.State, null, TimeSpan.FromSeconds(5));
        Assert.True(second.Ok);
        Assert.Equal("second", second.Payload?.GetString());

        secondCts.Cancel();
        await secondServer.DisposeAsync();
        await secondTask.IgnoreCancellation();
    }

    [Fact]
    public async Task Peer_validator_rejects_foreign_processes()
    {
        // Валидатор ждёт процессы из несуществующего каталога — наш клиент будет отброшен.
        var server = new VpnServiceIpcServer(
            _pipeName,
            new InlineHandler(_ => Task.FromResult<object?>(null)),
            NullLogger<VpnServiceIpcServer>.Instance,
            new ProcessImagePeerValidator(Path.Combine(Path.GetTempPath(), "kimkim-foreign-" + Guid.NewGuid().ToString("N"))));
        using var cts = new CancellationTokenSource();
        var serverTask = Task.Run(() => server.RunAsync(cts.Token));

        await using var client = new VpnServiceIpcClient(_pipeName, Environment.ProcessPath);
        await client.ConnectAsync(TimeSpan.FromSeconds(5)); // pipe принимает соединение…

        // …но сервер рвёт его без ответа.
        await Assert.ThrowsAnyAsync<Exception>(() => client.SendAsync(IpcCommands.State, null, TimeSpan.FromSeconds(5)));

        cts.Cancel();
        await server.DisposeAsync();
        await serverTask.IgnoreCancellation();
    }

    [Fact]
    public async Task Error_response_maps_back_to_vpn_exception_with_code()
    {
        var handler = new InlineHandler(command => command switch
        {
            IpcCommands.Connect => throw new VpnException(new VpnError(
                VpnErrorCode.AuthenticationFailed, "Доступ запрещён", "scripted auth failure", isRetryable: false)),
            _ => Task.FromResult<object?>(null),
        });
        var server = new VpnServiceIpcServer(_pipeName, handler, NullLogger<VpnServiceIpcServer>.Instance);
        using var cts = new CancellationTokenSource();
        var serverTask = Task.Run(() => server.RunAsync(cts.Token));

        await using var client = new VpnServiceIpcClient(_pipeName, Environment.ProcessPath);
        await client.ConnectAsync(TimeSpan.FromSeconds(5));

        var response = await client.SendAsync(IpcCommands.Connect, null, TimeSpan.FromSeconds(5));
        Assert.False(response.Ok);
        Assert.Equal(nameof(VpnErrorCode.AuthenticationFailed), response.ErrorCode);

        var resolver = new MapResolver();
        resolver.Map["ref-any"] = MakeConfiguration();
        var remote = new RemoteVpnConnectionManager(client, new VpnStateMachine(), resolver);
        var ex = await Assert.ThrowsAsync<VpnException>(
            () => remote.ConnectAsync(MakeServer("ref-any")));
        Assert.Equal(VpnErrorCode.AuthenticationFailed, ex.Error.Code);
        Assert.Equal("Доступ запрещён", ex.Error.UserMessage);

        cts.Cancel();
        await server.DisposeAsync();
        await serverTask.IgnoreCancellation();
        remote.Dispose();
    }

    private static VpnServer MakeServer(string reference) => new()
    {
        Id = "srv-1",
        CountryCode = "de",
        DisplayName = "test",
        Host = "h.example.com",
        Port = 443,
        ConfigurationReference = reference,
    };

    private static VpnServerConfiguration MakeConfiguration() => new()
    {
        Protocol = VpnProtocolKind.Trojan,
        Transport = VpnTransportKind.Tcp,
        Security = VpnSecurityKind.Tls,
        Host = "h.example.com",
        Port = 443,
        Password = "pw",
    };

    private static async Task UntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail("Condition was not met within timeout");
    }

    public ValueTask DisposeAsync()
    {
        _serverCts.Cancel();
        _serverCts.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Серверный обработчик как в реальной службе, но с прямым резолвером.</summary>
file sealed class ServiceSideHandler(VpnClient.Vpn.Connection.VpnConnectionManager manager) : IIpcRequestHandler
{
    public async Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case IpcCommands.Connect:
            case IpcCommands.Reconnect:
            {
                var request = payload!.Value.Deserialize<ConnectRequestDto>()!;
                if (command == IpcCommands.Reconnect)
                {
                    await manager.ReconnectAsync(request.Server, cancellationToken);
                }
                else
                {
                    await manager.ConnectAsync(request.Server, cancellationToken);
                }

                return null;
            }

            case IpcCommands.Disconnect:
                await manager.DisconnectAsync(cancellationToken);
                return null;

            case IpcCommands.State:
                return new VpnConnectionStateDto(manager.State.Current.ToString(), manager.CurrentServer);

            case IpcCommands.SetRecoveryDelegated:
                return null;

            case IpcCommands.Statistics:
                var statistics = await manager.GetConnectionStatisticsAsync(cancellationToken);
                return statistics is null ? null : new StatisticsDto(statistics.BytesSent, statistics.BytesReceived, statistics.ConnectedAt);

            default:
                throw new ArgumentException($"Unknown command: {command}");
        }
    }
}

internal static class TaskExtensions
{
    public static async Task IgnoreCancellation(this Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>Обработчик с лямбдой для простых сценариев.</summary>
file sealed class InlineHandler(Func<string, Task<object?>> handle) : IIpcRequestHandler
{
    public Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
        => handle(command);
}


file sealed class CommandStateRaceHandler : IIpcRequestHandler
{
    public VpnServiceIpcServer Server { get; set; } = null!;

    public async Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case IpcCommands.SetRecoveryDelegated:
                return null;
            case IpcCommands.State:
                return new VpnConnectionStateDto(VpnConnectionState.Disconnected.ToString(), null);
            case IpcCommands.Connect:
                await Server.PublishEventAsync(
                    IpcEvents.State,
                    new VpnConnectionStateDto(VpnConnectionState.Error.ToString(), null),
                    cancellationToken);
                return null;
            default:
                throw new ArgumentException($"Unexpected command: {command}");
        }
    }
}

file sealed class ObservingSessionHandler : IIpcRequestHandler, IIpcClientSessionObserver
{
    public TaskCompletionSource Disconnected { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
        => Task.FromResult<object?>("ready");

    public Task OnClientDisconnectedAsync()
    {
        Disconnected.TrySetResult();
        return Task.CompletedTask;
    }
}


file sealed class SlowObservingSessionHandler : IIpcRequestHandler, IIpcClientSessionObserver
{
    public TaskCompletionSource Started { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Continue { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Disconnected { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<object?> HandleAsync(string command, JsonElement? payload, CancellationToken cancellationToken)
    {
        Started.TrySetResult();
        await Continue.Task;
        return null;
    }

    public Task OnClientDisconnectedAsync()
    {
        Disconnected.TrySetResult();
        return Task.CompletedTask;
    }
}
