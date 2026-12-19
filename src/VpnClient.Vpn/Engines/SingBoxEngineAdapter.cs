using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using VpnClient.Core;
using VpnClient.Core.Errors;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Vpn.Engines;

public sealed class SingBoxEngineOptions
{
    /// <summary>Путь к sing-box.exe. В рантайме MSIX — внутри пакета; в разработке — переменная окружения или каталог runtime.</summary>
    public required string ExecutablePath { get; init; }

    /// <summary>Каталог для config.json и журнала движка (ACL ограничивается приложением).</summary>
    public required string WorkingDirectory { get; init; }

    public TimeSpan CheckTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Пауза после запуска: если процесс умер в окне — значит конфиг/окружение не дали подняться.</summary>
    public TimeSpan StartupGrace { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public string ConfigFileName { get; init; } = "config.json";
}

/// <summary>
/// Адаптер движка sing-box: предпроверка `sing-box check`, запуск `sing-box run`,
/// контроль внезапного завершения, остановка с деградацией до принудительной.
/// </summary>
public sealed class SingBoxEngineAdapter : IVpnEngineAdapter, ISingBoxEngineController, IDisposable
{
    private const int RecentOutputLimit = 100;

    private readonly SingBoxEngineOptions _options;
    private readonly SingBoxConfigGenerator _generator;
    private readonly SingBoxRunSettings _defaultSettings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentQueue<string> _recentOutput = new();
    private Process? _process;
    private WindowsChildProcessJob? _engineJob;

    /// <summary>Движок завершился без команды Stop — сигнал для менеджера/монитора.</summary>
    public event EventHandler? UnexpectedExit;

    public SingBoxEngineAdapter(SingBoxEngineOptions options, SingBoxConfigGenerator generator, SingBoxRunSettings defaultSettings)
    {
        _options = options;
        _generator = generator;
        _defaultSettings = defaultSettings;
    }

    public IReadOnlyList<string> RecentOutput
    {
        get
        {
            var snapshot = _recentOutput.ToArray();
            return snapshot;
        }
    }

    /// <summary>Каталог конфига и журнала движка (диагностика/тесты).</summary>
    public string WorkingDirectory => _options.WorkingDirectory;

    public IReadOnlyList<string> RecentEngineOutput => RecentOutput;

    public async Task StartAsync(VpnServerConfiguration configuration, CancellationToken cancellationToken = default)
        => await StartAsync(configuration, _defaultSettings, cancellationToken);

    public async Task StartAsync(VpnServerConfiguration configuration, SingBoxRunSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (IsProcessAlive)
            {
                throw new VpnException(new VpnError(
                    VpnErrorCode.EngineUnavailable,
                    "VPN engine is already running",
                    "StartAsync called while engine process is alive",
                    isRetryable: false));
            }

            // Process.Exited may be queued while a caller is reconnecting. Retire
            // any already-exited process/job state before assigning a new job handle,
            // so a delayed callback from the previous process cannot close the new job.
            var staleProcess = _process;
            _process = null;
            _engineJob?.Dispose();
            _engineJob = null;
            staleProcess?.Dispose();

            Directory.CreateDirectory(_options.WorkingDirectory);
            var configPath = Path.Combine(_options.WorkingDirectory, _options.ConfigFileName);
            _generator.WriteFile(configuration, settings, configPath);

            try
            {
                var checkOutput = await RunCapturedAsync(["check", "-c", configPath], _options.CheckTimeout, cancellationToken);
                if (checkOutput.ExitCode != 0)
                {
                    throw new VpnException(new VpnError(
                        VpnErrorCode.InvalidConfiguration,
                        "Failed to establish VPN connection",
                        $"sing-box check failed ({checkOutput.ExitCode}): {Tail(checkOutput.Output)}",
                        isRetryable: false));
                }
            }
            catch
            {
                DeleteConfigQuietly(configPath);
                throw;
            }

            _recentOutput.Clear();
            var startInfo = new ProcessStartInfo
            {
                FileName = _options.ExecutablePath,
                Arguments = $"run -c \"{configPath}\"",
                WorkingDirectory = _options.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => PushOutput(e.Data);
            process.ErrorDataReceived += (_, e) => PushOutput(e.Data);
            process.Exited += (_, _) =>
            {
                if (ReferenceEquals(process, _process))
                {
                    // The engine exited without an explicit Stop. Release the job
                    // immediately so any surviving descendants are terminated, and
                    // remove the credential-bearing config before recovery starts.
                    _process = null;
                    _engineJob?.Dispose();
                    _engineJob = null;
                    DeleteConfigQuietly(configPath);
                    UnexpectedExit?.Invoke(this, EventArgs.Empty);
                }
            };

            if (!process.Start())
            {
                process.Dispose();
                throw new VpnException(new VpnError(
                    VpnErrorCode.EngineUnavailable,
                    "VPN engine is unavailable",
                    $"Failed to start process '{_options.ExecutablePath}'",
                    isRetryable: false));
            }

            try
            {
                // The OS owns this lifetime boundary. If this service crashes or is
                // forcibly terminated, Windows closes the job handle and terminates
                // sing-box (and any descendants) instead of leaving a privileged VPN
                // engine running without its controlling service.
                _engineJob = WindowsChildProcessJob.AssignToNewKillOnCloseJob(process);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
            {
                await KillProcessAsync(process);
                DeleteConfigQuietly(configPath);
                throw new VpnException(new VpnError(
                    VpnErrorCode.EngineUnavailable,
                    "VPN engine is unavailable",
                    "Failed to attach the VPN engine to its service-owned process lifetime job.",
                    isRetryable: false), ex);
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;

            try
            {
                await Task.Delay(_options.StartupGrace, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_process, process))
                {
                    _process = null;
                }

                await KillProcessAsync(process);
                throw;
            }

            if (process.HasExited)
            {
                if (ReferenceEquals(_process, process))
                {
                    _process = null;
                }

                process.Dispose();
                _engineJob?.Dispose();
                _engineJob = null;
                DeleteConfigQuietly(configPath);
                throw new VpnException(new VpnError(
                    VpnErrorCode.TunnelInitializationFailed,
                    "Failed to create the tunnel",
                    $"sing-box exited during startup: {Tail(RecentOutput)}",
                    isRetryable: true));
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var process = _process;
            _process = null;
            if (process is not null)
            {
                await KillProcessAsync(process);
            }
            else
            {
                _engineJob?.Dispose();
                _engineJob = null;
            }

            DeleteConfigQuietly(Path.Combine(_options.WorkingDirectory, _options.ConfigFileName));
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<bool> IsRunningAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(IsProcessAlive);

    private bool IsProcessAlive
    {
        get
        {
            var process = _process;
            return process is not null && !process.HasExited;
        }
    }

    /// <summary>
    /// Остановка процесса с деревом (движок может иметь дочерние процессы).
    /// Корректный SIGTERM на Windows для консольных процессов ненадёжен, поэтому
    /// kill-дерево: TUN-адаптер wintun привязан к процессу и снимается ОС.
    /// </summary>
    private async Task KillProcessAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var stopTimeoutCts = new CancellationTokenSource(_options.StopTimeout);
                await process.WaitForExitAsync(stopTimeoutCts.Token);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Win32Exception)
            {
                // Процесс уже умирает — ресурсов не осталось.
            }
        }
        finally
        {
            process.Dispose();
            _engineJob?.Dispose();
            _engineJob = null;
        }
    }

    private async Task<(int ExitCode, string Output)> RunCapturedAsync(string[] arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!File.Exists(_options.ExecutablePath))
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.EngineUnavailable,
                "VPN engine is unavailable",
                $"Engine executable not found: '{_options.ExecutablePath}'",
                isRetryable: false));
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _options.ExecutablePath,
                Arguments = string.Join(' ', arguments.Select(a => $"\"{a}\"")),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };

        if (!process.Start())
        {
            throw new VpnException(new VpnError(
                VpnErrorCode.EngineUnavailable,
                "VPN engine is unavailable",
                $"Failed to start check process '{_options.ExecutablePath}'",
                isRetryable: false));
        }

        WindowsChildProcessJob checkJob;
        try
        {
            checkJob = WindowsChildProcessJob.AssignToNewKillOnCloseJob(process);
        }
        catch
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // Preserve the original job-assignment failure.
            }

            throw;
        }

        using var checkJobLifetime = checkJob;

        // Drain both redirected streams concurrently; reading one to completion before
        // the other can deadlock if the child fills the second pipe buffer.
        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            var output = string.Concat(await Task.WhenAll(stdoutTask, stderrTask));
            return (process.ExitCode, output);
        }
        catch (OperationCanceledException)
        {
            // A timeout or service shutdown must not leave a validation process running
            // under the service account after its caller has already returned.
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // The process may have exited between the status check and Kill.
            }

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask);
            }
            catch (OperationCanceledException)
            {
                // Both redirected streams are closed when the child process exits.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new VpnException(new VpnError(
                VpnErrorCode.EngineUnavailable,
                "VPN engine is unavailable",
                "sing-box check timed out",
                isRetryable: true));
        }
    }

    private void PushOutput(string? line)
    {
        if (line is null)
        {
            return;
        }

        _recentOutput.Enqueue(line);
        while (_recentOutput.Count > RecentOutputLimit && _recentOutput.TryDequeue(out _))
        {
        }
    }

    private static string Tail(string text) => text.Length <= 400 ? text : "…" + text[^400..];

    private static string Tail(IReadOnlyList<string> lines)
    {
        var take = Math.Min(lines.Count, 5);
        return string.Join(" | ", lines.Skip(lines.Count - take));
    }

    /// <summary>Конфиг движка содержит секреты: стирается при любой остановке и аварии (ТЗ §13.2).</summary>
    private static void DeleteConfigQuietly(string configPath)
    {
        try
        {
            File.Delete(configPath);
        }
        catch (IOException)
        {
        }
    }

    public void Dispose()
    {
        var process = _process;
        _process = null;
        if (process is not null && !process.HasExited)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Win32Exception)
            {
            }
        }

        process?.Dispose();
        _engineJob?.Dispose();
        _engineJob = null;
        DeleteConfigQuietly(Path.Combine(_options.WorkingDirectory, _options.ConfigFileName));
        _gate.Dispose();
    }
}
