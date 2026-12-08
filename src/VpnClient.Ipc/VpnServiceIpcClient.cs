using System.Collections.Concurrent;
using System.IO.Pipes;

namespace VpnClient.Ipc;

/// <summary>
/// IPC-клиент GUI: запрос-ответ по correlation-id + фоновое чтение событий службы.
/// </summary>
public sealed class VpnServiceIpcClient : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IpcEnvelope>> _pending = new(StringComparer.Ordinal);
    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _readCts;
    private Task? _readLoop;

    public VpnServiceIpcClient(string pipeName) => _pipeName = pipeName;

    public bool IsConnected => _pipe?.IsConnected ?? false;

    /// <summary>Событие службы (evt-конверт): state, snapshot и т.д.</summary>
    public event EventHandler<IpcEnvelope>? EventReceived;

    /// <summary>Транспортный канал оборвался (служба остановлена/перезапущена).</summary>
    public event EventHandler? Disconnected;

    public async Task ConnectAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await pipe.ConnectAsync(timeoutCts.Token);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }

        _pipe = pipe;
        _readCts = new CancellationTokenSource();
        _readLoop = Task.Run(() => ReadLoopAsync(pipe, _readCts.Token));
    }

    public async Task<IpcEnvelope> SendAsync(string command, object? payload, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var pipe = _pipe ?? throw new InvalidOperationException("IPC client is not connected");
        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            await IpcProtocol.WriteAsync(pipe, IpcEnvelope.Request(id, command, payload), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _pending.TryRemove(id, out _);
            Disconnected?.Invoke(this, EventArgs.Empty);
            throw new IOException("IPC connection is broken", ex);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        var waitTask = await Task.WhenAny(tcs.Task, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token));
        if (waitTask != tcs.Task)
        {
            _pending.TryRemove(id, out _);
            throw new TimeoutException($"IPC command '{command}' timed out");
        }

        return await tcs.Task;
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && pipe.IsConnected)
            {
                var message = await IpcProtocol.ReadAsync(pipe, cancellationToken);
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
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            foreach (var (_, tcs) in _pending)
            {
                tcs.TrySetCanceled();
            }

            _pending.Clear();
            Disconnected?.Invoke(this, EventArgs.Empty);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _readCts?.Cancel();
        if (_readLoop is not null)
        {
            try
            {
                await _readLoop;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _readCts?.Dispose();
        _pipe?.Dispose();
    }
}
