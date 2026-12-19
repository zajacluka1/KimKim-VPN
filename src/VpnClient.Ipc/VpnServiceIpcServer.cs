using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using VpnClient.Core;
using VpnClient.Core.Errors;

namespace VpnClient.Ipc;

/// <summary>
/// IPC-сервер службы на named pipe. ACL разрешает SYSTEM и интерактивные пользовательские
/// процессы; после подключения peer validator дополнительно требует точный GUI image path.
/// Один клиент (GUI); после его отключения pipe пересоздаётся.
/// </summary>
public sealed class VpnServiceIpcServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly IIpcRequestHandler _handler;
    private readonly ILogger<VpnServiceIpcServer> _logger;
    private readonly IPipePeerValidator? _peerValidator;
    private const int MaxConcurrentRequests = 4;
    private const int MaxRequestIdLength = 64;
    private const int MaxCommandLength = 64;

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private NamedPipeServerStream? _current;
    private CancellationTokenSource? _sessionCts;

    public VpnServiceIpcServer(
        string pipeName,
        IIpcRequestHandler handler,
        ILogger<VpnServiceIpcServer> logger,
        IPipePeerValidator? peerValidator = null)
    {
        _pipeName = pipeName;
        _handler = handler;
        _logger = logger;
        _peerValidator = peerValidator;
    }

    /// <summary>Запускает цикл приёма подключений до отмены токена.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = CreatePipe();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create IPC pipe");
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                continue;
            }

            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                pipe.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "IPC wait failed, retrying");
                pipe.Dispose();
                continue;
            }

            _logger.LogInformation("IPC client connected");
            if (_peerValidator is not null && !_peerValidator.IsAllowed(pipe))
            {
                _logger.LogWarning("IPC peer rejected by validator, dropping connection");
                pipe.Dispose();
                continue;
            }

            try
            {
                await SessionAsync(pipe, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException)
            {
                // InvalidDataException derives from SystemException, not IOException.
                // Treat malformed frames/envelopes as a bad client session, not a
                // service-fatal exception: dispose this pipe and accept the next GUI.
                _logger.LogWarning(ex, "IPC client session rejected or disconnected");
            }
            finally
            {
                if (!cancellationToken.IsCancellationRequested
                    && _handler is IIpcClientSessionObserver observer)
                {
                    try
                    {
                        await observer.OnClientDisconnectedAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "IPC client-disconnected callback failed");
                    }
                }

                lock (this)
                {
                    if (ReferenceEquals(_current, pipe))
                    {
                        _current = null;
                    }
                }

                pipe.Dispose();
            }
        }
    }

    /// <summary>Пуш события подключённому GUI (если клиент есть).</summary>
    public async Task PublishEventAsync(string eventName, object? payload, CancellationToken cancellationToken = default)
    {
        NamedPipeServerStream? target;
        lock (this)
        {
            target = _current is { IsConnected: true } ? _current : null;
        }

        if (target is null)
        {
            return;
        }

        try
        {
            await _writeGate.WaitAsync(cancellationToken);
            try
            {
                await IpcProtocol.WriteAsync(target, IpcEnvelope.CreateEvent(eventName, payload), cancellationToken);
            }
            finally
            {
                _writeGate.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Клиент ушёл — следующее подключение переподнимет pipe.
        }
    }

    private async Task SessionAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        lock (this)
        {
            _current = pipe;
        }

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var inFlightLimit = new SemaphoreSlim(MaxConcurrentRequests, MaxConcurrentRequests);
        var inFlightCommands = new List<Task>();
        var activeRequestIds = new HashSet<string>(StringComparer.Ordinal);
        var activeRequestIdsGate = new object();
        _sessionCts = sessionCts;
        try
        {
            while (!cancellationToken.IsCancellationRequested && pipe.IsConnected)
            {
                var message = await IpcProtocol.ReadAsync(pipe, sessionCts.Token);
                if (message is null)
                {
                    return;
                }

                if (message.Type != "req"
                    || !IsValidProtocolToken(message.Id, MaxRequestIdLength)
                    || !IsValidProtocolToken(message.Command, MaxCommandLength))
                {
                    throw new InvalidDataException("Malformed IPC request envelope.");
                }

                var requestId = message.Id!;
                var command = message.Command!;
                if (!IsKnownCommand(command))
                {
                    throw new InvalidDataException("Unknown IPC command.");
                }

                lock (activeRequestIdsGate)
                {
                    if (!activeRequestIds.Add(requestId))
                    {
                        throw new InvalidDataException("Duplicate IPC request identifier.");
                    }
                }

                var sessionToken = sessionCts.Token;
                try
                {
                    await inFlightLimit.WaitAsync(sessionToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
                {
                    lock (activeRequestIdsGate)
                    {
                        activeRequestIds.Remove(requestId);
                    }

                    break;
                }

                // Keep the task list bounded for long-lived pipe sessions. Only active
                // operations need to be awaited during session teardown.
                inFlightCommands.RemoveAll(static task => task.IsCompleted);
                var payload = message.Payload;
                var commandTask = Task.Run(async () =>
                {
                    try
                    {
                        IpcEnvelope response;
                        try
                        {
                            var result = await _handler.HandleAsync(command, payload, sessionToken);
                            response = IpcEnvelope.Response(requestId, ok: true, payload: result);
                        }
                        catch (VpnException ex)
                        {
                            _logger.LogWarning("IPC {Command} failed [{Code}]: {Tech}",
                                command, ex.Error.Code, ex.Error.TechnicalDescription);
                            response = IpcEnvelope.Response(
                                requestId,
                                ok: false,
                                errorCode: ex.Error.Code.ToString(),
                                errorMessage: ex.Error.UserMessage);
                        }
                        catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "IPC command {Command} failed", command);
                            response = IpcEnvelope.Response(
                                requestId,
                                ok: false,
                                errorCode: VpnErrorCode.UnexpectedError.ToString(),
                                errorMessage: "Operation failed");
                        }

                        try
                        {
                            await _writeGate.WaitAsync(sessionToken);
                            try
                            {
                                await IpcProtocol.WriteAsync(pipe, response, sessionToken);
                            }
                            finally
                            {
                                _writeGate.Release();
                            }
                        }
                        catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
                        {
                            // The client left while its command was still running.
                        }
                        catch (Exception writeEx) when (writeEx is IOException or ObjectDisposedException)
                        {
                            try
                            {
                                sessionCts.Cancel();
                            }
                            catch (ObjectDisposedException)
                            {
                                // Session cleanup already disposed the source.
                            }
                        }
                    }
                    finally
                    {
                        lock (activeRequestIdsGate)
                        {
                            activeRequestIds.Remove(requestId);
                        }

                        inFlightLimit.Release();
                    }
                }, CancellationToken.None);
                inFlightCommands.Add(commandTask);
            }
        }
        finally
        {
            // Cancel commands that still belong to the departed GUI. Automatic
            // Reconnect deliberately uses the service lifetime token and continues.
            sessionCts.Cancel();

            // Complete accepted service operations before the outer session-close
            // observer restores autonomous recovery ownership. Reconnect commands
            // are bound to service lifetime and must not race a second coordinator.
            try
            {
                await Task.WhenAll(inFlightCommands).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "One or more IPC commands failed while closing the client session");
            }

            _sessionCts = null;
        }
    }

    private static bool IsValidProtocolToken(string? value, int maxLength)
        => !string.IsNullOrWhiteSpace(value)
            && value.Length <= maxLength
            && !value.Any(char.IsControl);

    private static bool IsKnownCommand(string command)
        => command is IpcCommands.Connect
            or IpcCommands.Reconnect
            or IpcCommands.Disconnect
            or IpcCommands.State
            or IpcCommands.Statistics
            or IpcCommands.SetRecoveryDelegated;

    private NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 64 * 1024,
            outBufferSize: 64 * 1024,
            security);
    }

    public ValueTask DisposeAsync()
    {
        _sessionCts?.Cancel();
        lock (this)
        {
            _current?.Dispose();
            _current = null;
        }

        _writeGate.Dispose();
        return ValueTask.CompletedTask;
    }
}
