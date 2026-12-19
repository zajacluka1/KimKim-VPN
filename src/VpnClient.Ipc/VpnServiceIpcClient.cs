using System.Collections.Concurrent;
using System.IO.Pipes;

namespace VpnClient.Ipc;

/// <summary>
/// IPC-клиент GUI: сериализованные записи, correlation-id и восстановление канала
/// после перезапуска службы.
/// </summary>
public sealed class VpnServiceIpcClient : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly IpcServerPeerValidator _serverPeerValidator;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IpcEnvelope>> _pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _readCts;
    private Task? _readLoop;
    private int _connectionGeneration;
    private int _disposed;

    public VpnServiceIpcClient(string pipeName, string? expectedServerImagePath = null)
    {
        _pipeName = pipeName;
        _serverPeerValidator = IpcServerPeerValidator.ForCurrentClientProcess(expectedServerImagePath);
    }

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && _pipe?.IsConnected == true;

    /// <summary>Меняется при каждом успешном создании нового pipe-соединения.</summary>
    public int ConnectionGeneration => Volatile.Read(ref _connectionGeneration);

    /// <summary>Событие службы (evt-конверт): state, snapshot и т.д.</summary>
    public event EventHandler<IpcEnvelope>? EventReceived;

    /// <summary>Транспортный канал оборвался (служба остановлена/перезапущена).</summary>
    public event EventHandler? Disconnected;

    public async Task EnsureConnectedAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (IsConnected)
        {
            return;
        }

        await ConnectAsync(timeout, cancellationToken).ConfigureAwait(false);
    }

    public async Task ConnectAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_pipe?.IsConnected == true)
            {
                return;
            }

            await CloseCurrentPipeAsync().ConfigureAwait(false);

            var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await pipe.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
                if (!_serverPeerValidator.IsAllowed(pipe))
                {
                    throw new UnauthorizedAccessException("The named-pipe endpoint is not the expected KimKim VPN service process.");
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                pipe.Dispose();
                throw new TimeoutException($"Timed out connecting to VPN service pipe '{_pipeName}'");
            }
            catch
            {
                pipe.Dispose();
                throw;
            }

            _pipe = pipe;
            _readCts = new CancellationTokenSource();
            var readToken = _readCts.Token;
            Interlocked.Increment(ref _connectionGeneration);
            _readLoop = Task.Run(() => ReadLoopAsync(pipe, readToken));
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public async Task<IpcEnvelope> SendAsync(
        string command,
        object? payload,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var pipe = _pipe;
        if (pipe is null || !pipe.IsConnected)
        {
            throw new IOException("IPC connection is not available; reconnect before sending a command");
        }

        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!ReferenceEquals(pipe, _pipe) || !pipe.IsConnected)
                {
                    throw new IOException("IPC connection changed before the request was sent");
                }

                await IpcProtocol.WriteAsync(pipe, IpcEnvelope.Request(id, command, payload), cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _pending.TryRemove(id, out _);
            pipe.Dispose();
            throw new IOException("IPC connection is broken", ex);
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        var waitTask = Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token);
        var completed = await Task.WhenAny(tcs.Task, waitTask).ConfigureAwait(false);
        if (completed != tcs.Task)
        {
            _pending.TryRemove(id, out _);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"IPC command '{command}' timed out");
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && pipe.IsConnected)
            {
                var message = await IpcProtocol.ReadAsync(pipe, cancellationToken).ConfigureAwait(false);
                if (message is null)
                {
                    break;
                }

                if (message.Type == "res" && message.Id is { } responseId)
                {
                    if (_pending.TryRemove(responseId, out var tcs))
                    {
                        tcs.TrySetResult(message);
                    }
                }
                else if (message.Type == "evt")
                {
                    EventReceived?.Invoke(this, message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or System.Text.Json.JsonException)
        {
            // Отказ канала обрабатывается в finally: все ожидающие запросы должны завершиться.
        }
        finally
        {
            FailPending(new IOException("VPN service IPC connection was closed"));

            if (ReferenceEquals(_pipe, pipe))
            {
                _pipe = null;
                if (Volatile.Read(ref _disposed) == 0)
                {
                    Disconnected?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    private void FailPending(Exception exception)
    {
        foreach (var (id, tcs) in _pending)
        {
            if (_pending.TryRemove(id, out _))
            {
                tcs.TrySetException(exception);
            }
        }
    }

    private async Task CloseCurrentPipeAsync()
    {
        var pipe = _pipe;
        var readCts = _readCts;
        var readLoop = _readLoop;

        _pipe = null;
        _readCts = null;
        _readLoop = null;

        readCts?.Cancel();
        pipe?.Dispose();

        if (readLoop is not null)
        {
            try
            {
                await readLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        readCts?.Dispose();
        FailPending(new IOException("VPN service IPC connection was replaced"));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _connectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseCurrentPipeAsync().ConfigureAwait(false);
        }
        finally
        {
            _connectGate.Release();
        }

        _connectGate.Dispose();
        _writeGate.Dispose();
    }
}
